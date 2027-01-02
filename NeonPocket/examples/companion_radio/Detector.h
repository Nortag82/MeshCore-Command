#pragma once
#ifdef MCC_DETECTOR
#include <stdint.h>

class MyMesh;
namespace detector {
constexpr uint8_t ble = 1, motion = 2, direct = 4;
void loop(MyMesh& mesh);
void setClockReady();
void testScan();
bool clockReady();
uint32_t observedCount();
uint32_t alertCount();
}
#endif
