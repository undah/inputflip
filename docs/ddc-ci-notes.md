# DDC/CI notes

## What DDC/CI is

Most monitors support **DDC/CI** (Display Data Channel / Command Interface), a control channel that runs over the HDMI or DisplayPort cable. Software can use it to send the monitor commands such as "change brightness" or "switch input". The commands are defined by the VESA **MCCS** standard as numbered "VCP codes".

Input selection is VCP code **`0x60` (Input Source)**.

## Standard input values (MCCS)

| Value | Input |
|---|---|
| `0x01` | VGA 1 |
| `0x03` | DVI 1 |
| `0x0F` (15) | DisplayPort 1 |
| `0x10` (16) | DisplayPort 2 |
| `0x11` (17) | HDMI 1 |
| `0x12` (18) | HDMI 2 |
| `0x1B` (27) | USB-C (common, not universal) |

Some manufacturers (notably LG, and some Dell and Samsung models) use their own values. Always read the monitor's capabilities string and the current value to find out what a given monitor uses.

## Windows API

All in `dxva2.dll` (plus `user32.dll` for enumeration):

| Function | Use |
|---|---|
| `EnumDisplayMonitors` (user32) | List logical monitors |
| `GetNumberOfPhysicalMonitorsFromHMONITOR` | Count physical monitors behind one |
| `GetPhysicalMonitorsFromHMONITOR` | Get handles for DDC/CI |
| `GetCapabilitiesStringLength` / `CapabilitiesRequestAndCapabilitiesReply` | Read supported codes and values |
| `GetVCPFeatureAndVCPFeatureReply` | Read a value (e.g. current input) |
| `SetVCPFeature` | Write a value (e.g. switch input) |
| `DestroyPhysicalMonitors` | Release handles |

Python alternative for quick tests: the `monitorcontrol` package. Command-line alternative: NirSoft ControlMyMonitor (`ControlMyMonitor.exe /SetValue Primary 60 17`).

## Known problems

- DDC/CI often has to be turned on in the monitor's on-screen menu.
- Calls are slow (tens to hundreds of ms) and occasionally fail; retry.
- Some docks, adapters and KVM switches don't pass DDC/CI through.
- TVs generally don't support DDC/CI. Some support HDMI-CEC, but most PC GPUs can't send CEC.
- Reading the capabilities string is slow: 1.8 to 2.8 s on the owner's Acers, against about 60 ms for a single VCP read. Read it once in the background and cache it per monitor.
- **Physical monitor handles can be `0`.** The owner's primary monitor gets handle `0` from `GetPhysicalMonitorsFromHMONITOR`. Don't use `IntPtr.Zero` to mean "no handle"; track that separately. The first version of the probe got this wrong.
- **Some monitors answer only some of the time.** The owner's MSI G27CQ4 on DisplayPort (no DDC/CI option in its menu) goes through stretches where every read works (8 of 8) and stretches where none do (0 of 48), failing with `0xC0262589` (invalid command field) or `0xC026258B` (bad checksum). Pausing longer between commands didn't help. Successful reads return correct values. Its capabilities string never came through. **Over HDMI the same monitor answers every time and acts on commands**, so the problem is its DisplayPort side. Before giving up on a monitor, try the other cable type. Either way, the app must:
  - retry reads with backoff and treat a failed read as "unknown", not "wrong";
  - work without the capabilities string (MCCS table plus manual values);
  - not assume a switch failed just because the read-back failed. Corrupted *replies* don't mean the *command* didn't arrive.
- **The capabilities string can list inputs the monitor doesn't have.** The owner's Acer VG240Y (EDID `ACR 0673`) lists `60(01 0F 11)`, including DisplayPort, but it has no DisplayPort port. The MSI G27CQ4 lists `10` (DisplayPort 2) but has one DisplayPort port. They probably report for the whole model family. Treat detected inputs as suggestions the user can hide or rename, not a list of real ports.
- **A successful `SetVCPFeature` call doesn't mean the monitor did anything.** On the owner's MSI over DisplayPort, Windows reported success in about 50 ms for both an input switch and a brightness change, and neither had any visible effect. The app can't show "switched" based on the call alone: confirm with a read-back where the monitor supports it, and otherwise show the result as unconfirmed.
- **A read that succeeds can still be wrong.** On 2026-11-20 the stage 2 app read the MSI G27CQ4's input as `0x11` (HDMI 1) over DisplayPort while the MSI was showing DisplayPort; Windows reported the connection as DisplayPort (`VideoOutputTechnology` 10). So over that DisplayPort link even "good" replies can't be trusted. Another reason for the HDMI cabling plan.
- **Capabilities strings are slow on the Acers too in the app:** 5.2 to 5.8 s each when all monitors are read at once at startup (1.8 to 2.8 s one at a time in the probe). The app reads them in the background and shows the window first. The reason it's slower all at once is the next point.
- **DDC/CI calls to different monitors wait for each other** (owner's PC, RTX 4070, NVIDIA driver 32.0.16.1714; measured 2026-11-21 with read-only scripts). While an Acer's capabilities string was being read (2.65 s), one input read on the MSI took **2.6 s** instead of about 60 ms. With an Acer read in a loop, MSI reads took 90 ms median (max 106) instead of 62 (max 72). In the app at startup all three capabilities reads finished in the same millisecond, 5,608 ms each. So it's one queue for all monitors, somewhere in dxva2 or the driver, not one per cable. For switching this means any DDC/CI traffic, to any monitor, can hold up a switch. Since 1.0.6 the app keeps capabilities strings in `capabilities.json` (read once per monitor, ever; About › Read again re-reads) and leaves hidden monitors out of the quick re-read when the window is activated.
- **Input reads take 57 to 72 ms** (median 62 to 64) on all three of the owner's monitors over HDMI, 20 of 20 each (2026-11-21). Most of it is the wait DDC/CI requires between request and reply.

## The MSI over HDMI (2026-11-21)

Measured with read-only scripts (each display's vertical blank from the graphics card, and the display targets
`QueryDisplayConfig` reports, every 20 ms) while the owner switched, PS5 on, with 1.0.6 (still called Switchboard then):

- **The command side is fast:** the command goes out 0 to 8 ms after the key and the MSI reports the new input
  115 to 144 ms after it, on the first read (sometimes the first read is garbled and the second, 300 ms after, confirms).
- **The MSI unplugs itself from the input it switches to.** On the graphics card's real HDMI port (since 19:50), about
  0.5 s after a switch *to the PC's input* Windows loses the MSI for about 0.8 s and then adds it back as the main
  display, and the graphics card resets **all three screens** (no picture for 250 ms, then 470 ms, on each). Each
  monitor then takes a few seconds to show a picture again: the owner sees about **5 s of black on all three**.
  Switching *away* to the PS5 doesn't touch the PC side at all; the PS5's picture comes after **about 6 s**, most
  likely because the PS5 also sees an unplug and replug and starts its HDMI setup over.
- **The MSI's own joystick (Input Source) does the same**, about as slowly, and unplugs from the PC in *both* directions
  (19:53:37 and 19:53:57). So it's how this monitor changes input, not something DDC/CI adds; DDC/CI is if anything
  slightly better (no disturbance on the way to the PS5).
- Through the DP-to-HDMI cable it used before (19:32 to 19:41), Windows noticed nothing (no target change, no gap in any
  screen's vertical blank), yet the owner still saw about 5 s of black on all three and 6 to 7 s to the PS5.
- So the 5 to 6 s can't be shortened from the PC with DDC/CI. What's left is hardware that keeps the hot-plug signal
  up on each input (an HDMI EDID emulator, or a switch with EDID emulation in front of the monitor), untested here; for
  the PC's input it would have to pass DDC/CI through, or InputFlip loses control of the MSI.
- Consequences for the app: Windows moves the mouse onto another screen while the MSI is gone, so 1.0.7 puts it back
  once the MSI returns; and the MSI's monitor handle dies with the unplug, so a switch in the 1.5 s before InputFlip
  finds the monitors again fails, and 1.0.7 finds them at once and retries.
- **Port and refresh rate:** the owner's RTX 4070 has one HDMI port and three DisplayPort ports. Through a DP-to-HDMI
  cable, Windows reports the connection as DVI (`outputTechnology` 4; NVIDIA exposes each DisplayPort port as a
  DisplayPort target and a DVI target) and offers 1440p at 60 Hz at most. On the real HDMI port the MSI reports HDMI
  (`5`) and offers 59 to 144 Hz.

## Which inputs have something connected?

DDC/CI can't tell. MCCS has no "signal present" code per input: VCP `0x60` reports only the input on screen, and the capabilities string lists what the model family supports (see above), not what's plugged in. Probing by switching to each input and watching whether auto input switching jumps back would blank the screen, so InputFlip doesn't do it.

What *can* be known is this PC's own input: Windows reports the cable type (`QueryDisplayConfig` output technology), and only some of the monitor's ports fit it. On the owner's PC (2026-11-21) Windows reports the MSI as DisplayPort (`10`), Acer `0673` as HDMI (`5`) and Acer `06F0` as DVI (`4`, a DVI-to-HDMI cable into an HDMI port). So DVI has to count as HDMI, and the two-HDMI-port Acer needs a tie-breaker (the input on screen when first seen). InputFlip tags that input "This PC" (`Settings/PcInputDetector.cs`).

## DisplayPort

DDC/CI over DisplayPort is often less reliable than over HDMI. "Works on HDMI, not on DisplayPort" is a common report, and the cause varies:

- Some vendors only implement DDC/CI on HDMI inputs ([ddcutil wiki](https://github.com/rockowitz/ddcutil/wiki/Samsung)).
- GPU drivers matter. On DisplayPort, DDC/CI goes through the driver's I2C-over-AUX path, and NVIDIA driver versions have broken DDC/CI for some monitors ([NVIDIA forum](https://forums.developer.nvidia.com/t/gddccontrol-issues-with-nvidia-drivers-i2c-monitor-display-ddc-dp-hdmi-failing/30427?page=4)).
- Docks, MST hubs, KVMs and adapters can block it.

The owner's MSI G27CQ4 is a partial case: on DisplayPort some reads work with correct values, but commands have no effect *while it shows DisplayPort*. On 2026-11-20 it did switch from HDMI (PS5) to DisplayPort after commands sent over DisplayPort while it was showing HDMI; see [plan.md](plan.md), stage 1. Working theory: it accepts DisplayPort DDC/CI only when that input isn't on screen. Confirmed the same evening: with all screens turned off by Windows (`SC_MONITORPOWER`, no picture on the cable, monitor still connected), it accepted `60 = 12` over DisplayPort and switched to HDMI 2. InputFlip uses this as the `blankScreensWhenLeaving` setting. It works fully on HDMI.

Timed on 2026-11-21: screens dark for 4.3 s (first send at 2.75 s) switched it 5 times in 5, down from 7.4 s. The MSI may in fact switch by itself once DisplayPort goes dark (it once switched with every send failing). The weak part is the way back: after some switches the MSI's replies over DisplayPort turn garbled, and then plain commands back to the PC are ignored until someone uses its button. When it answers `0x11` cleanly after the switch, the way back works. Run these tests from Windows PowerShell: from a packaged app's terminal the screens-off switch failed most rounds, for reasons not understood. No firmware update is offered for the G27CQ4 (MSI support page, checked 2026-11-21: no Firmware tab; MSI's DisplayPort flashing tool covers only some QD-OLED models). Details and timings in [plan.md](plan.md), stage 1.

**Alternate route on NVIDIA:** NVAPI's I2C functions (`NvAPI_I2CWrite` / `NvAPI_I2CRead`, [NVAPI docs](https://docs.nvidia.com/nvapi/group__i2capi.html)) talk to the monitor without the Windows DDC/CI API. [monitorinputwizzard](https://github.com/lunat1q/monitorinputwizzard) uses `NvAPI_I2CWrite` to device `0x6E` to switch inputs on monitors that ignore the standard path. It's NVIDIA-only. No license is stated in that repo, so read it for ideas only; don't copy its code.

`scripts/nvapi-probe.ps1` implements this route from NVIDIA's own headers (MIT). Function IDs come from [nvapi_interface.h](https://github.com/NVIDIA/nvapi/blob/main/nvapi_interface.h); the struct is `NV_I2C_INFO_V3`, version 3, with `displayMask` set to the NVAPI display ID. Details that matter:

- Device address `0x6E` (`0x37` shifted left by one), register address `0x51` (host source byte), `bIsDDCPort = 1`.
- Set VCP: `84 03 <vcp> <hi> <lo> <chk>`. Get VCP: `82 01 <vcp> <chk>`. The host checksum is the XOR of `6E`, `51` and the message bytes.
- Wait about 50 ms, then read 11 bytes with no register address: `6E 88 02 <rc> <vcp> <type> <maxH> <maxL> <curH> <curL> <chk>`. The reply checksum is the XOR of `50` and the bytes from `6E` on.
- On the Acers this works for reads and commands. On the MSI over DisplayPort, every read returns `51 FF FF ...`, so no reply comes back on this route either.

## Switch-back problem

Some monitors stop listening to DDC/CI on an input once it's no longer the one on screen. The PC can switch the monitor *away* but not *back*.

**Test first:** many monitors still accept commands on an inactive input. If yours does, there's nothing to fix. The owner's MSI G27CQ4 does, over HDMI: it answered 16 of 16 reads while showing another input and switched back on the first command. Tested with the other input empty; the test with a device active on it is still to do.

Workarounds, easiest first:

1. **Monitor's auto input switching** ("Auto Input" / "Auto Source" in the on-screen menu): when the input on screen loses its signal, the monitor jumps to one that has a signal. Free, but only works when the other device stops sending a signal.
2. **Send the switch-back from the other device:** works if the other input is also a computer. Consoles and streaming boxes can't.
3. **A different control path:** some monitors (often ones with a built-in KVM or USB-C hub, e.g. some Dell, Gigabyte and MSI models) accept control over USB, independent of the active input. Model-specific.
4. **External HDMI switch (most reliable):** everything plugs into a switch, the monitor stays on one input. Choose a switch controllable over USB, RS-232, IR or network so the PC can drive it.
5. **Hardware hacks:** a USB IR blaster replaying the monitor remote's input codes, or a microcontroller (e.g. Arduino) wired to the input button. Works on anything, but means opening the case.
