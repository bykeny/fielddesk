# TrackPro X2 Troubleshooting Manual

**Product:** TrackPro X2 hardwired GPS fleet tracker
**Applies to firmware:** 3.0.0 to 3.2.0
**Audience:** support agents and vehicle installers

*TrackPro X2 is a fictional product created for software testing.*

## Product overview

The TrackPro X2 reports vehicle position, trips and ignition status over the mobile network. Error codes appear in the installer app over Bluetooth and, while the tracker is online, in the fleet portal.

| Item | Value |
|---|---|
| Supply voltage | 9-32 V DC (12 V and 24 V vehicles) |
| Backup battery | Up to 4 hours |
| Offline storage | 20,000 records, one every 60 seconds while driving |
| Wires | Red: constant power through a 3 A fuse. Black: ground. Yellow: switched ignition |

## Status LEDs

Check the lights with the ignition on. Wait two minutes after starting the vehicle.

| LED | Pattern | Meaning |
|---|---|---|
| Red (power) | Solid | Main power normal |
| Red (power) | 1 blink every 3 seconds | Running on backup battery, see E-104 |
| Red (power) | Fast blinking | Low supply voltage, see E-101 |
| Blue (network) | Solid / 1 blink every second | Connected / searching for a network |
| Blue (network) | 2 quick blinks, then a pause | Data session rejected, see E-240 (firmware 3.1.0 and later) |
| Blue (network) | 3 quick blinks, then a pause | SIM not detected, see E-204 |
| Green (GPS) | Solid / 1 blink every second | Position found / searching for satellites |
| All LEDs | Off | Sleep mode or no power. Check the device status to tell them apart |

**Firmware 3.0.x only:** two quick blue blinks mean "searching for a network", not E-240. Check the firmware version before giving advice.

## Sleep mode

Sleep mode is normal and is not a fault. The tracker sleeps 10 minutes after the ignition is turned off. All LEDs turn off, and the tracker sends one report every 6 hours.

A parked vehicle can therefore look offline for up to 6 hours. Turn on the ignition to wake the tracker. It should report within 2 minutes. If the last report is more than 6 hours old, treat the tracker as offline.

## Restart and remote reset

Customers often say "reset" when they mean "restart". These are different actions.

- **Restart:** safe, and keeps all stored records. Remove the 3 A fuse, hold the side button for 10 seconds until all LEDs turn off, wait 30 seconds, then refit the fuse. Removing the fuse alone is not enough, because the backup battery keeps the tracker running.
- **Remote reset:** sent by support. It restores factory settings and **permanently deletes all unsent records**. It needs human approval and is only allowed under the rules in E-512.

## Error codes

### E-101: Low supply voltage

The supply has stayed below 9.0 V for more than 60 seconds. Short dips while the engine starts are ignored.

1. Measure the voltage between the red and black wires with the engine off, then running.
2. Check the 3 A fuse and its holder for corrosion.
3. Check that the black wire is fixed to clean, bare metal.
4. If the voltage is also low at the vehicle battery, have the battery and alternator tested.

### E-104: Main power lost

The tracker is running on its backup battery, which lasts up to 4 hours. Check the 3 A fuse first, then the red wire connection. If the vehicle battery was disconnected for repair, the code clears within 5 minutes of reconnecting it.

### E-204: SIM not detected

1. Turn the tracker off: remove the fuse and hold the side button until all LEDs turn off.
2. Check that the card is a nano-SIM without an adapter, then reseat it with the gold contacts facing down until it clicks.
3. Refit the fuse and wait 2 minutes. The blue LED should turn solid.
4. If E-204 returns, test another SIM. If that also fails, escalate for replacement.

### E-212: Network registration failed

The SIM is detected, but no network has accepted it for 15 minutes.

1. **Check the firmware version first.** Versions 3.1.0 to 3.1.4 have a known roaming fault. See "Firmware notes".
2. On other versions, check that the SIM is active and that roaming is enabled.
3. Move the vehicle to an open area with mobile coverage and wait 10 minutes.

### E-240: Data session rejected

The tracker has joined a network but cannot open a data connection. This is an APN or data plan problem, not a SIM seating problem.

1. Check that the APN in the fleet portal matches the one from the SIM provider.
2. Check that the SIM has an active data plan with data remaining.
3. Save the APN again in the portal, then restart the tracker.

### E-305: No GPS fix

No position has been found for 15 minutes with the ignition on. Park under open sky for 10 minutes. If a position appears, the installation location is the problem. Mount the tracker with its label facing up, at least 10 cm from metal and away from heated windscreens.

### E-410: Ignition signal missing

The vehicle is moving, but the yellow wire shows ignition off. Positions may still appear on the map, but trips are not recorded and the vehicle is shown as parked.

1. Check that the yellow wire is connected.
2. Confirm that it is on a switched source: about 0 V with the ignition off, and battery voltage with it on.
3. If no switched source is available, turn on "Detect trips by movement" in the fleet portal.

### E-512: Upload queue stalled

The tracker is connected, but stored records are not uploading. New records are lost once storage reaches 20,000.

1. Check that the tracker is online and that the red LED is solid.
2. Select "Sync now" in the fleet portal and wait 15 minutes.
3. If the queue has not gone down, repeat step 2 once. If the second sync also fails, a remote reset may be proposed.

**All of these must be true before a remote reset:**

- E-512 is still active after two failed syncs.
- The tracker is online and running on main power, not the backup battery.
- The customer has accepted that unsent records will be permanently deleted.
- A support agent has approved the reset.

### E-530: Firmware update failed

Keep the ignition on and the vehicle in an area with good coverage, then start the update again. Do not disconnect power during an update. If the update fails twice, escalate.

## Firmware notes

### Firmware 3.2.0 (current version)

Fixes the 3.1.x roaming fault and improves upload speed. An update takes about 15 minutes and needs main power, ignition on and a network connection. Stored records are kept.

### Firmware 3.1.x roaming fault (E-212)

Versions 3.1.0 to 3.1.4 can stay offline with E-212 after crossing a border by road or ferry. The SIM is not faulty, so do not replace it.

1. Restart the tracker. This normally restores the connection for several hours.
2. While it is online, update to firmware 3.2.0.

## When to escalate

Escalate to a human specialist, without suggesting a fix, when:

- **Safety:** there is smoke, a burning smell, unusual heat, a swollen case or liquid damage. Tell the customer to stop using the device and keep away from it. This is always high urgency.
- The error code or question is not covered in this manual. Never guess the meaning of a code.
- The customer reports a stolen vehicle, or asks about refunds, warranty or legal matters.
- More than 5 trackers show the same fault at the same time.
- The same error returns within 7 days of a completed fix.
- A remote reset is requested, but the E-512 rules are not met.

Include the serial number, firmware version, error code, LED pattern and steps already tried.
