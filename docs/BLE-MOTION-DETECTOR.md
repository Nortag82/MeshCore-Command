# BLE and motion detector

These experimental firmware variants use a Heltec V3 or Mesh Node T114 as a USB-configured MeshCore node. Once configured, the node can run away from the PC and send alerts as ordinary MeshCore direct messages to a selected chat contact.

1. In Command, open **Flash firmware** and select the V3 or T114 detector. The V3 flashes over its USB serial port. For T114, save the UF2, double-press RESET, and copy the image to the `HT-n5262` bootloader drive.
2. Add the flashed node as a USB board in Command. Match its LoRa settings to your mesh. Add the receiving companion’s contact to the detector and the detector’s contact to the receiving companion.
3. Open **Radio → BLE & motion detector**, choose the recipient and enable BLE reporting, wired motion reporting or both. Leave motion off until the sensor is connected.
4. Choose **Direct** for a zero-hop alert or **Mesh** to allow repeaters. Mesh uses a saved repeater path when available and otherwise floods according to the network configuration. A mesh alert can also be received directly.
5. Use **Sync UTC clock** when provisioning and after an unsynced restart. Alerts include the time the detector observed the event. An unset clock produces `Time unavailable`.

Use **Test BLE scan**, wait 15 seconds and refresh the status to see the count of advertisements heard over USB. During the test, BLE messages are suppressed. The scanner listens passively to Bluetooth LE advertisements. Alert details include the observed address, public or random address type, RSSI, and available manufacturer ID, service UUID and advertised name that fit within the message. Rotating addresses can appear as new sightings. Reports use a short global spacing, per-type spacing and temporary address deduplication to limit airtime.

The V3 motion input is GPIO4. The T114 motion input is P0.28 on hardware that exposes it. Use a compatible active-high 3.3 V digital PIR output and shared ground. Check the sensor’s power requirements and the exact board pinout before wiring. The firmware allows 30 seconds for stabilization and triggers on a rising edge.

## Building the flash images

From `NeonPocket` with the project’s PlatformIO toolchain, build `meshcommand_v3_detector` with the normal build target and `meshcommand_t114_detector` with the `create_uf2` target. Use [Stage-DetectorFirmware.ps1](../MeshCore%20Windows/Stage-DetectorFirmware.ps1) to add both targets and their hashes to a fresh copy of the existing Windows firmware bundle, then set `MCC_FIRMWARE_DIR` to that copy for the Windows installer build.
