#ifdef MCC_DETECTOR
#include "Detector.h"
#include "MyMesh.h"
#include <Arduino.h>
#include <atomic>
#include <time.h>
#ifdef ESP32
#include <BLEDevice.h>
#else
#include <bluefruit.h>
#endif

namespace detector {
namespace {
struct Observation {
  uint32_t at;
  uint8_t address[6], length;
  bool random;
  int8_t rssi;
  uint8_t bytes[31];
};

struct Seen {
  uint8_t address[6];
  bool random, used;
  uint32_t at;
};

constexpr unsigned queueSize = 8;
Observation queue[queueSize];
std::atomic<unsigned> head{0}, tail{0};
std::atomic<uint32_t> observed{0};
std::atomic<uint32_t> pirEdgeAt{0};
std::atomic<bool> pirEdge{false};
Seen seen[32] = {};
uint32_t sent = 0, lastSent = 0, lastMotion = 0, lastMotionTry = 0, pirReady = 0, motionAt = 0;
uint32_t testStarted = 0;
bool testing = false;
bool synchronized = false, scannerInitialized = false, scanning = false, pirActive = false, pendingMotion = false, motionSent = false;

void onMotionEdge() {
  pirEdgeAt.store(millis(),std::memory_order_relaxed);
  pirEdge.store(true,std::memory_order_release);
}

void receive(const uint8_t* address, bool reverse, bool random, int8_t rssi, const uint8_t* bytes, size_t length) {
  const auto write = head.load(std::memory_order_relaxed);
  const auto next = (write + 1) % queueSize;
  ++observed;
  if (next == tail.load(std::memory_order_acquire)) return;
  auto& item = queue[write];
  item.at = millis();
  for (unsigned i = 0; i < 6; ++i) item.address[i] = address[reverse ? 5 - i : i];
  item.random = random;
  item.rssi = rssi;
  item.length = min(length,sizeof(item.bytes));
  if (item.length) memcpy(item.bytes,bytes,item.length);
  head.store(next,std::memory_order_release);
}

#ifdef ESP32
BLEScan* scanner;
class Callbacks : public BLEAdvertisedDeviceCallbacks {
  void onResult(BLEAdvertisedDevice device) override {
    auto address = device.getAddress();
    receive(*address.getNative(),false,device.getAddressType()!=BLE_ADDR_TYPE_PUBLIC,device.getRSSI(),device.getPayload(),device.getPayloadLength());
  }
} callbacks;
bool startScanner() {
  if (!scannerInitialized) {
    BLEDevice::init("");
    scanner = BLEDevice::getScan();
    if (!scanner) return false;
    scanner->setActiveScan(false);
    scanner->setInterval(160);
    scanner->setWindow(60);
    scanner->setAdvertisedDeviceCallbacks(&callbacks,true,false);
    scannerInitialized = true;
  }
  return scanner->start(0,[](BLEScanResults) {});
}
void stopScanner() { scanner->stop(); scanner->clearResults(); }
#else
void onReport(ble_gap_evt_adv_report_t* report) {
  const auto& address = report->peer_addr;
  if (address.addr_type != BLE_GAP_ADDR_TYPE_ANONYMOUS)
    receive(address.addr,true,address.addr_type != BLE_GAP_ADDR_TYPE_PUBLIC,report->rssi,report->data.p_data,report->data.len);
  Bluefruit.Scanner.resume();
}
bool startScanner() {
  if (!scannerInitialized) {
    if (!Bluefruit.begin(0,1)) return false;
    Bluefruit.autoConnLed(false);
    Bluefruit.Scanner.useActiveScan(false);
    Bluefruit.Scanner.setIntervalMS(160,60);
    Bluefruit.Scanner.setRxCallback(onReport);
    scannerInitialized = true;
  }
  return Bluefruit.Scanner.start(0);
}
void stopScanner() { Bluefruit.Scanner.stop(); }
#endif

void addField(char* text, size_t size, const char* label, const char* value) {
  const size_t used = strlen(text);
  if (value[0] && used + strlen(label) + strlen(value) + 1 < size)
    snprintf(text+used,size-used," %s%s",label,value);
}

void formatTime(char* text, size_t size, uint32_t millisAgo, uint32_t rtc) {
  strcpy(text,"Time unavailable");
  if (!synchronized || rtc <= millisAgo/1000) return;
  const time_t at = rtc - millisAgo/1000;
  struct tm utc;
  if (gmtime_r(&at,&utc)) strftime(text,size,"%Y-%m-%d %H:%M:%S UTC",&utc);
}

void formatBle(char* text, size_t size, const Observation& item, const char* timestamp) {
  const auto* a = item.address;
  snprintf(text,size,"BLE detected | %s | %02X:%02X:%02X:%02X:%02X:%02X %s %d dBm",timestamp,
           a[0],a[1],a[2],a[3],a[4],a[5],item.random?"random":"public",item.rssi);
  char name[19] = {}, company[16] = {}, service[33] = {};
  for (size_t i = 0; i < item.length;) {
    const uint8_t length = item.bytes[i++];
    if (!length || i + length > item.length) break;
    const uint8_t type = item.bytes[i];
    const uint8_t* data = item.bytes + i + 1;
    const size_t count = length - 1;
    if ((type == 9 || (type == 8 && !name[0])) && count) {
      const size_t n = min(count,sizeof(name)-1);
      for (size_t j = 0; j < n; ++j) name[j] = data[j] >= 32 && data[j] <= 126 ? data[j] : '?';
      name[n] = 0;
    } else if (type == 0xff && count >= 2 && !company[0]) {
      snprintf(company,sizeof(company),"%02X%02X",data[1],data[0]);
    } else if (!service[0]) {
      const size_t width = type == 2 || type == 3 || type == 0x16 ? 2 :
        type == 4 || type == 5 || type == 0x20 ? 4 : type == 6 || type == 7 || type == 0x21 ? 16 : 0;
      if (width && count >= width)
        for (size_t j = 0; j < width; ++j) snprintf(service+j*2,3,"%02X",data[width-1-j]);
    }
    i += length;
  }
  addField(text,size,"mfr=",company);
  addField(text,size,"svc=",service);
  addField(text,size,"name=",name);
}

Seen* previouslySeen(const Observation& item, uint32_t now) {
  Seen* oldest = &seen[0];
  for (auto& entry : seen) {
    if (entry.used && entry.random == item.random && memcmp(entry.address,item.address,6)==0) return &entry;
    if (!entry.used || (oldest->used && now-entry.at > now-oldest->at)) oldest = &entry;
  }
  return oldest;
}
}

void setClockReady() { synchronized = true; }
void testScan() { testStarted = millis(); testing = true; }
bool clockReady() { return synchronized; }
uint32_t observedCount() { return observed.load(); }
uint32_t alertCount() { return sent; }

void loop(MyMesh& mesh) {
  const auto& settings = *mesh.getNodePrefs();
  const uint32_t now = millis();
  static uint32_t lastScanTry = 0;
  static bool attempted = false;
  if (testing && now-testStarted >= 15000) testing = false;
  const bool reportBle = settings.detector_flags & ble;
  const bool wantsBle = reportBle || testing;
  if (wantsBle && !scanning && (!attempted || now-lastScanTry >= 10000)) {
    attempted = true;
    lastScanTry = now;
    scanning = startScanner();
  } else if (!wantsBle && scanning) {
    stopScanner();
    scanning = false;
    attempted = false;
  }

  const bool wantsPir = settings.detector_flags & motion;
  if (wantsPir && !pirActive) {
    pinMode(MCC_PIR_PIN,INPUT_PULLDOWN);
    pirReady = now;
    pirEdge.store(false);
    attachInterrupt(digitalPinToInterrupt(MCC_PIR_PIN),onMotionEdge,RISING);
  } else if (!wantsPir && pirActive) {
    detachInterrupt(digitalPinToInterrupt(MCC_PIR_PIN));
    pendingMotion = false;
  }
  if (wantsPir && pirEdge.exchange(false,std::memory_order_acq_rel)) {
    const uint32_t at = pirEdgeAt.load(std::memory_order_relaxed);
    if (at-pirReady >= 30000) {
      motionAt = at;
      pendingMotion = true;
    }
  }
  pirActive = wantsPir;

  const uint32_t gap = constrain(settings.detector_interval,30u,3600u) * 1000;
  if (sent && now-lastSent < 10000) return;
  char timestamp[32], message[141];
  if (pendingMotion && now-lastMotionTry >= 1000 && (!motionSent || now-lastMotion >= gap)) {
    lastMotionTry = now;
    formatTime(timestamp,sizeof(timestamp),millis()-motionAt,mesh.getRTCClock()->getCurrentTime());
    snprintf(message,sizeof(message),"Motion detected | %s",timestamp);
    if (mesh.sendDetectorAlert(message)) {
      pendingMotion = false;
      motionSent = true;
      lastMotion = lastSent = now;
      ++sent;
    }
    return;
  }
  static uint32_t lastBle = 0;
  static bool bleSent = false;
  const auto read = tail.load(std::memory_order_relaxed);
  if (read == head.load(std::memory_order_acquire)) return;
  const auto item = queue[read];
  tail.store((read+1)%queueSize,std::memory_order_release);
  if (!reportBle || testing || (bleSent && now-lastBle < gap) || millis()-item.at > 10000) return;
  auto* entry = previouslySeen(item,now);
  if (entry->used && entry->random == item.random && !memcmp(entry->address,item.address,6) &&
      now-entry->at < 600000) return;
  formatTime(timestamp,sizeof(timestamp),millis()-item.at,mesh.getRTCClock()->getCurrentTime());
  formatBle(message,sizeof(message),item,timestamp);
  if (mesh.sendDetectorAlert(message)) {
    memcpy(entry->address,item.address,6);
    entry->random = item.random;
    entry->used = true;
    entry->at = lastBle = lastSent = now;
    bleSent = true;
    ++sent;
  }
}
}
#endif
