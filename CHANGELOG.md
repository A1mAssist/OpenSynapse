# Changelog

English · [Chinese](CHANGELOG.zh-CN.md)

All notable user-visible changes to OpenSynapse are documented here.

## [Unreleased]

## [1.8.4] - 2027-01-02

### Added

- **Interface font**: choose an installed font under Settings → General or import TTF, OTF or TTC files into your Windows user font library. Changes apply immediately and persist across restarts.
- **Caps Lock indicator**: on supported Huntsman V3 keyboards, the Caps Lock key can go dark, show a solid color or follow the current effect while Caps Lock is on. This works with per-key lighting from Lighting Studio, software effects and Chroma. Holding Fn gives the keyboard's own shortcut lighting priority.
- **Onboard keyboard presets**: switch between FPS Rapid Trigger, Analog WASD, Racing and other presets on the Huntsman V3 Pro Tenkeyless 8KHz. Key mappings and actuation settings follow the selected preset. Factory default is read-only.
- **Tray menu**: hide performance mode shortcuts under Settings → Display & notifications.
- **HyperBoost availability**: the HyperBoost entry in the performance-mode cycle now follows the Razer cooling pad and a new “Keep HyperBoost when the Razer cooling pad is unavailable” policy, which defaults off. Turning the policy on first shows the existing pad-less cooling warning. While the pad is unavailable and the policy is off, HyperBoost is hidden from the performance page, the effective cycle skips it, and the cycle checkbox is disabled without changing its saved selection. An active HyperBoost falls back to Custom. With the pad connected or the policy on, HyperBoost stays available and the cycle checkbox remains editable.

### Changed

- **Blade CPU power limits**: manual Intel XTU tuning no longer has a flat 100 W cap. OpenSynapse shows separate PL1 and PL2 ranges for your device and driver and rechecks supported values when applying a profile. Manual Intel RAPL and AMD limits are unchanged.
- **Installation and removal**: beta and release builds share a setup wizard with options for a desktop shortcut, startup at sign-in and silent startup. Upgrades remember the desktop shortcut preference. The uninstaller keeps personal settings by default.
- **Macro editor**: enter delays, waits and hold times in seconds or type a value such as `5 ms`. The editor uses milliseconds for nonzero durations under 10 ms.

### Improved

- **Navigation**: device and settings pages load sections on demand. Switching devices cancels obsolete reads, rescans reuse existing device rows, and hidden pages pause unnecessary polling.
- **Lighting Studio**: adjusting a layer no longer rebuilds the entire editor. Hiding Studio pauses the preview without stopping device output. If writes fall behind, the newest frame takes priority.
- **Controls and notifications**: key mappings, profiles, themes and lighting now use segmented controls. Blade keyboard and logo lighting power selectors switch to dropdowns when space is tight. On-screen notifications animate once per appearance and respect Windows animation settings.
- **Keyboard actuation**: choose Responsive, Medium or Stable under Buttons → Bottom dead zone on supported keyboards. The editor now shows the correct keyboard diagram even when only actuation controls are available.
- **Overview**: available CPU readings such as voltage and hottest core temperature appear alongside temperature, power and clock speed. Local readings remain visible when XTU sensors are unavailable.

### Fixed

- **DPI and keyboard recovery**: temporary read failures no longer permanently remove supported controls. Uncertain DPI, polling-rate or gaming-mode writes suspend only the affected setting until a confirmed read restores it. Bluetooth recovery discards stale write acknowledgements without disabling unrelated settings. Matching HID replies with an unsettled checksum are read again within the existing retry budget, without repeating writes.
- **Multi-zone mouse lighting**: Naga V3 Pro uses its three physical lighting zones and Basilisk V4 Pro uses all seven. Studio preserves linked output identities when sending frames and restoring effects.
- **Headset EQ and THX**: physical EQ banks retain their onboard-slot ownership. Failed multi-bank replay restores previous curves and selections. THX writes are checked against readback; installing components is kept separate from initialization and profile replay. Supported microphone controls remain available without THX.
- **OLED and lighting edits**: display operations return to the UI thread. Chroma edits save to the captured device profile and power source rather than whichever profile is selected after a write completes.
- **Lighting profile recovery**: a temporarily rejected effect, brightness or power command no longer permanently hides that control. A later attempt can retry; genuinely unsupported commands still stay disabled.
- **Basilisk V3 Pro lighting**: restore hardware brightness controls for the original, 35K and Phantom Green editions, including Spectrum and Wave. Brightness changes no longer depend on software color scaling.
- **Older device brightness**: restore omitted inherited brightness capabilities for Mamba Chroma (wired and wireless), Tartarus V2, Firefly (2013), Razer Core and Chroma Mug Holder, without granting undeclared controls to other devices.
- **Cooling pad power state**: the pad's physical power key now switches its controls to a powered-off state even though its controller still answers HID reads. Power-state reports are decoded from the device mapping, and the driver-mode input reader stays active while the USB interface remains present, so a quick power-off and power-on is recognized instead of leaving the pad stuck as powered off.
- **Blade Max Fan**: returning to Custom after switching through another performance mode now restores the saved Max Fan setting instead of leaving the EC Max Fan bit cleared. Manual fan curves and fixed speeds still keep Max Fan off. Replay requires a verified Max Fan reading; a replay failure is reported without skipping Custom levels, mode saving or CPU power recovery.
- **Headset microphones**: adjusting volume no longer resends an unchanged or unavailable mute setting. Failed saves restore only the changed settings and preserve unset profile values. Known THX microphone enhancements stay visible but disabled after a failed read, with a refresh prompt.
- **Headset wake recovery**: restoring display lighting no longer replays EQ or audio processing. Profile replay on load or reconnection uses the current power source and device profile selection.
- **Macro import and export**: use a desktop file picker that also supports elevated windows. File dialog errors now appear on the macro page, and repeated clicks cannot open overlapping dialogs.
- **Font import**: select only a family contained in a successfully imported file, and report when it is not yet available instead of claiming success. Re-importing reloads a registered font when needed. Startup fallback no longer overwrites your saved font preference; resetting to the bundled font still clears it.
- **Shutdown lighting**: stop Lighting Studio and Chroma frames before turning peripherals off, without restoring a lit effect afterward. A stalled stop no longer consumes the entire shutdown lighting timeout.
- **Blade GPU tuning**: restoring an already-unlocked GPU clock ceiling no longer runs an unnecessary NVIDIA reset command. Resetting an existing ceiling still works, and tuning failures retain the driver's error details.
- **Blade 18 (2025)**: restored the supported Max CPU level in Custom mode, including profile saving and replay. Other models keep their existing CPU levels.
- **Blade Intel XTU**: fixed disappearing XTU controls on Blade 18 (2025) and premature write failures while the firmware was still applying changes. If Windows repeatedly denies access, OpenSynapse uses its installed service to reach XTU. Auto returns power-limit control to the EC instead of replaying saved watt readings. Leaving manual tuning also restores saved XTU controls without overwriting the EC's limits. Profile replay sets fan control before applying CPU limits. Reapplying an already-active automatic fan mode no longer rewrites the EC and resets those limits. XTU writes, verification and rollback also run serially with background fan recovery. Real readback mismatches still report an error, with the request source and before/after limits recorded in diagnostics. Queued operations are rejected if the device or mode has changed.
- **Blade power and charging**: models that report adapter power recheck it before enabling HyperBoost after an adapter swap. A device refresh no longer prevents you from turning off one-time full charge.
- **Blade display**: the current ICC profile remains visible when no factory color modes are available.
- **Keyboards**: custom assignments now reflect the active onboard slot and the selected standard or HyperShift layer. Mod Tap retries after a temporary read failure. Improved Joro detection through a paired wireless receiver.
- **Mouse side-button macros**: mapped side buttons still trigger macros while Shift, Ctrl or another modifier is held. An explicit binding for that combination takes priority.
- **Mouse DPI**: the Viper V4 Pro firmware handles short presses to cycle DPI and long presses to power off. Bluetooth mice retain confirmed readings after partial DPI reads and attempt to restore previous values if verification is canceled after a write.
- **Ambient lighting and idle timeout**: fixed a possible crash when screen color capture starts. Silent background audio sessions no longer prevent lights from turning off when idle. Muted video still counts as playback.
- **Cooling pad custom curve**: editing temperature or RPM spin buttons no longer leaves a button repeating while the pointer stays over it. The numeric editors remain enabled during auto-apply, and edits made while a save is running are queued rather than dropped or replayed as extra clicks.
- **Lighting Studio canvas**: selecting an overlapping device brings it to the front and keeps dragging and rotation tied to that device. Fixed a possible crash when closing Studio with a preview update pending.

## [1.8.3] - 2026-12-27

### Changed

- **Razer Laptop Cooling Pad**: the Alpha switch is gone. When both buttons are available, the fan key cycles through Low → Medium → High → Quiet → Balanced → Performance, and the lighting key cycles through six effects, including Fire. HyperBoost locks only the fan key. When OpenSynapse pauses device input or exits, it returns the buttons it took over to the firmware.

### Improved

- **Keyboards**: Huntsman V2 Analog supports software Rapid Trigger and dual-stage actions while OpenSynapse is running. Joro Fn shortcuts can cycle onboard profiles. Dedicated M keys on Pro Type Ergo and supported low-profile BlackWidow keyboards can be mapped over USB and HyperSpeed.
- **Blade power controls**: repeated power reads share a single request. If Intel XTU stalls, OpenSynapse retries less often and uses Intel RAPL for supported readings.
- **Blade shortcuts**: performance mode, touchpad, refresh rate, gaming mode and one-time full charge shortcuts now show the change in progress immediately. The same notification shows the confirmed result or tells you if the change failed. Touchpad feedback no longer waits for the indicator light.

### Fixed

- **Mouse DPI**: mice that report DPI through the active stage no longer need a separate DPI read to display or switch supported stages. Improved physical button updates and prevented stale DPI settings from overriding the active stage on reconnect or profile replay.
- **Blade fans**: selecting manual curve mode applies the saved curve without reopening the editor.
- **THX**: restore headset spatial audio routing after display wake, sleep or reconnection.
- **Lighting Studio**: preserve global keyboard playback and restore peripheral effects when Studio releases control.
- **Taskbar**: improved battery text rendering on compact transparent taskbars.
- **Lighting Studio and Razer Laptop Cooling Pad**: the pad's light strip is now selectable in Lighting Studio as a single-colour device. Studio applies the current frame colour without changing the pad's brightness and restores the original effect when playback stops or the pad is deselected.
- **System UI freeze after rapid OSD shortcuts**: the OSD no longer resets its window z-order or visibility on every notification or reacts to layout size changes by resizing the window again, breaking the DWM repaint feedback loop during rapid switching. Burst updates are also coalesced into bounded repaints.

## [1.8.2] - 2026-12-26

### Fixed

- **Blade performance**: switching to HyperBoost on Blade 16 (2023) could leave the GPU at 145 W (225 W total) until the NVIDIA platform controller was restarted. OpenSynapse now refreshes that controller after the EC accepts HyperBoost so Dynamic Boost re-reads the GPU ceiling.
- **Cooling pad**: the Low, Medium and High fixed presets now each keep their own target speed. Low accepts 500-2000 RPM, Medium 1500-2500 RPM and High 1900-3200 RPM, shown by a selected-preset slider with matching limits.
- **Cooling pad gears**: fixed fan control now exposes only the three mutually exclusive Low, Medium and High gears; the Off and Manual buttons are removed. Choosing a gear or moving its speed slider now applies immediately without an Apply button. The UI follows the physical fan-speed button, and the gear speeds stay in the pad's shared preset table, so the physical button keeps working after OpenSynapse exits.
- **Cooling pad curves**: smart-curve writes now confirm the 0D:01 command echo instead of requiring the slowly ramping 0D:81 target to match within 2.4 seconds. Slow speed changes no longer produce false readback-mismatch errors or repeated writes.
- **Cooling pad button cycle (Alpha)**: add a ToggleSwitch in the fan card (off by default). When off, the physical button keeps the firmware's Low/Mid/High-only cycle and the UI follows it. When on, OpenSynapse mirrors Razer's six-position Low → Mid → High → Quiet → Balanced → Performance cycle by writing the next gear to the firmware owner. Smart-gear handoff needs `0D:81` polling and is noticeably slower than native code.
- **Cooling pad lighting**: corrected the reversed Wave left/right directions and removed the unsupported Up and Down choices; the cooling pad is a single light strip, so Wave now offers only Left and Right.

## [1.8.1] - 2026-12-23

### Added

- **CPU monitoring and power limits**: supported laptops can report live sensor data through Intel XTU or AMD SMU. The dashboard, Blade controls and overlay show available readings such as voltage, clock speed and limit reasons. On compatible Intel Blades, Advanced features also offers Razer XTU installation and firmware-dependent power limits, turbo time window and core voltage offset. Undervolting can cause instability.
- **Keyboard controls**: on supported Huntsman Mini models, Mod Tap turns a tap on a right-side modifier into an arrow key while a hold keeps its original function. Supported keyboards also gain onboard macro recording and additional Snap Tap options.
- **Profiles**: choose which devices follow automatic profile switches. The mouse dynamic sensitivity editor now lets you adjust and save individual curve anchors.

### Improved

- **Lighting Studio**: selecting an onboard slot switches the keyboard to that slot. If the current Studio profile is already bound elsewhere, Studio copies it so edits stay separate. Bindings and effects are stored on the PC. Unbound slots use the keyboard's own lighting. The editor shows slot names and keeps layer actions accessible on smaller screens.
- **Chroma**: the frame rate selector sits beside the lighting switches. Choose 10, 15, 20, 25, 30, 40, 50 or 60 FPS, or enter any whole number from 10 to 60. Disabling Chroma override keeps the saved rate.
- **Blade performance**: rapid changes now prioritize the last selection. Older readings no longer immediately overwrite pending CPU, GPU or fan settings.

### Fixed

- **Startup and GPU switching**: WinUI checks its resource index at startup. Blade and Studio ambient capture start in the background and reopen after display changes or GPU mode rollback. If the app exited during capture initialization, the next launch skips automatic capture without clearing effects. Reapply the effect to resume. GPU mode changes check the active displays before writing and report the failed step if a switch rolls back.
- **Lighting and input**: media playback and physical key presses now prevent premature lighting pauses. Improved mouse lighting recovery after a failed frame, Blade Fn key recovery after an idle pause, and synchronization of Game Mode, Rapid Trigger and Snap Tap with the active keyboard slot.
- **Audio**: Leviathan V2 X supports lighting and audio profile replay, with automatic sleep off unless explicitly enabled. Invalid EQ readings no longer block other controls on affected headsets. Unresponsive wireless headsets are polled less often. Fixed a crash when releasing a shared Windows audio device enumerator.
- **Firmware display**: devices such as Viper V2 Pro now report their installed firmware version when they support the standard read command.

## [1.8.0] - 2026-12-19

### Added

- **Lighting Studio follows keyboard onboard profiles**: bind a Studio profile to a keyboard onboard profile slot; while Studio output is active, switching the keyboard's onboard profile switches Studio to the bound profile.
- **Separate Rapid Trigger press and release sensitivity**: the analog-key editor now shows both thresholds independently, and both values round-trip through profiles and the device.

### Fixed

- **BlackShark V2 HyperSpeed (0565/056E) equalizer and presets**: Game, Music, Movie and Custom firmware banks now edit independently instead of all writing Custom; the firmware EQ switch follows THX spatial routing so both processors are not active together; THX preset and curve edits synchronize the matching firmware bank (other THX presets use Custom) with rollback on failure; profiles replay every saved bank.
- **Dynamic sensitivity curve reselection**: a device whose previous custom curve was disabled can be selected again; choosing Custom starts from the neutral 1.0 curve instead of snapping back to the old preset.
- **THX and microphone controls**: the signed helper's protocol output is isolated from native library stdout, and helper calls share one serialized session per headset endpoint; microphone EQ enablement is now verified. This fixes THX and microphone edits that failed after startup or on repeated changes.
- **Tartarus Pro keymaps**: keymaps survive wake and profile switches, with rollback on failure.
- **Single-slot mouse profiles**: the remaining single-slot mice always use onboard profile 1, so mapping and DPI reads and writes no longer land in a nonexistent slot.
- **Ambient lighting capture**: when Desktop Duplication is unavailable, capture now uses a per-monitor GDI desktop copy before falling back to Windows Graphics Capture, avoiding compositor stalls that caused video stutter.
- **Keyboard mapping replay**: replay is invalidated only on real device re-enumeration, wake or device changes, not on every physical input, and a profile without mapping entries no longer enters mapping mode. This removes the periodic wheel and key-mode dropouts.
- **Fullscreen games**: a running fullscreen game (such as Delta Force) no longer triggers the idle device-I/O pause, so keyboard lighting stays active; the normal idle policy returns after the game exits or is windowed.

## [1.7.10] - 2026-12-19

### Added

- **Custom dynamic sensitivity curve**: the mouse editor now uses editable anchors instead of painting over 250 points. Click to add anchors, drag them, and right-click or press Delete to remove internal anchors. Sub-1.0 ratios down to 0.2 are supported, neutral Custom starts at 1.0, old curves load with their shape preserved, and edits round-trip through profiles and the device.
- **Gamepad battery and profile persistence**: bundle-declared battery percentage is shown for supported gamepads; Wolverine V3 Pro audio haptics can be saved to profiles and replayed; independent wired and wireless polling rates are stored separately where the hardware declares them.

### Fixed

- **Wolverine V4 Pro (0A74) and gamepad discovery**: choose the feature interface that advertises the required report id (10 for 0A57/0A74/0A7C, 4 for the others), roll transaction ids through 0..30 for single queries and persistent sessions, and canonicalize aliases. This restores controller controls that previously could leave only calibration visible.
- **Wolverine V3 Pro (0A4C) onboard profiles**: switching profiles now reloads every hardware-backed row and rolls back on failure, preventing values from the previous profile from being written into the new one. Wired and wireless polling rates stay separate for 0A4C, 1025 and 1030; PlayStation models including 1025 use the correct button labels.
- **Odessa / THX headset equalizer**: edits on 0565/056E stay in the custom firmware bank, synchronize the audible THX render EQ, survive startup and refresh, and roll back on failure.
- **Mouse and keyboard mapping writes**: reads, writes and restores stay on the active onboard profile/slot, including driver-mode transitions and rollback.
- **Profile device bindings**: profiles no longer duplicate bare-product and per-device entries in the details list; duplicate rows are identified as connected or disconnected and can be removed from device and power layers.
- **Elevated macro input and profile imports**: mouse and keypad host mappings recover the elevated input agent, named-pipe replies drain before disconnect to avoid intermittent broken-pipe failures, and invalid profile imports show an error instead of crashing.

## [1.7.9] - 2026-12-18

### Added

- **System-aware theme**: Settings now offers System, Light and Dark; System follows live Windows theme changes and secondary windows refresh with the main window.
- **Quick profile switching from a key**: button mappings can now switch to the next, previous, next (cycle) or previous (cycle) software profile in the profile-list order while OpenSynapse is running, without binding a fixed target. Navigation bindings survive profile renames and deletions. “Specific onboard profile” now chooses from the device’s real onboard slot list and names, falling back to a numeric ID only when the device cannot report its slots.

### Fixed

- **Idle and lock power handling**: when the system pauses for idle or lock, OpenSynapse temporarily releases mouse driver modes, cancels pending private-HID reads and closes their handles, and releases lighting modes. The idle pause now stays active until fresh user input instead of being reset by device heartbeat traffic, and device modes are restored when input returns.
- **Cooling pad fan control**: fixed speeds and custom curve targets now wait for bounded readback confirmation and throttle retries. Custom curves remain active after saving, restoring or reconnecting; invalid temperature readings are skipped and unsupported live-speed queries are remembered for the connection.
- **Blade HyperBoost fan ownership**: HyperBoost now leaves fan control to the EC preset, hides fixed-speed and manual-curve controls while active, and restores the previously saved fixed speed or curve after leaving; failed mode or shortcut switches roll back.
- **Blade fan telemetry**: missing tachometer channels are shown as unavailable with an explanation instead of appearing as zero or a failed hardware read.
- **Ambient lighting smoothness**: desktop capture now uses DXGI Desktop Duplication with GPU downscale and falls back to Windows Graphics Capture only when needed, avoiding capture backpressure that caused stutter during video playback.
- **Profiles and device state**: device settings, software triggers and macros now follow the device's effective profile, including active per-application rules. Mouse driver mode, lighting, keypad/keyboard mappings and macro resolution switch with that profile instead of mixing in the manual profile's state.
- **HyperShift profile switching and lists**: HyperShift assignments using the Profile action now switch the intended onboard profile, and software/onboard profile choices show the complete available list instead of only the current profile.
- **Macro playback**: held keyboard actions repeat at the Windows keyboard delay and rate. Inputs without stored scan codes use mapped scan codes with extended-key flags (excluding Pause's multi-byte sequence), and filter-driver repeat handling no longer double-repeats.
- **Huntsman V3 Pro onboard presets**: the last-used profile pointer in slot 1 is separated from real presets in slots 2..n. Reading, selecting and creating presets now persists the active preset instead of overwriting the pointer slot.
- **Mouse Dock Pro lighting**: the lighting mode is written only when it differs from the current mode, avoiding repeated driver/normal mode switches that briefly blanked the ring.
- **Glitter-family mouse brightness**: brightness is now applied by dimming RGB data in software, matching official behavior across direct edits, saved profiles, readback verification and Lighting Studio output.
- **BlackShark / Odessa headset EQ**: compensate the firmware readback offset and -9 dB floor on 0565/056E, and align the signed equalizer range with the device.
- **Mako X equalizer**: 05AD no longer calls the unsupported EQ-band read command; custom curves are written with the preset, restoring custom EQ without a failed-query banner.
- **Razer BLE discovery on Windows**: correlate GATT services, BLE advertisements and Bluetooth HID identities by Bluetooth address to recover Razer BLE mice, keyboards and Control Pods that Windows exposes without the protocol-30 service selector; confirm protocol access before showing a device.
- **Chroma-only accessories**: docks such as 00F1 remain visible when they expose no native RazerHid controls.
- **Shutdown lighting**: run the main RazerHid peripheral blackout first, then isolate headset and Chroma sweeps with per-zone timeouts so a slow accessory cannot prevent dock and mouse lighting from turning off.

## [1.7.8] - 2026-12-17

### Added

- **Lighting Studio in profiles** lets you save the current effect with its layers, device positions and output selection. Select “Apply this profile's lighting” in an app rule to switch effects automatically. Turning Studio off in a profile keeps the saved effect and uses device lighting.
- **Special editions and colors** now have matching names and artwork on supported mice, keyboards, headsets and accessories. OpenSynapse recognizes the Viper Ultimate Cyberpunk 2077 Edition over both USB and wireless. Button maps and Lighting Studio use edition-specific artwork when available.
- **Wolverine V3 Pro haptics**: the controller page now exposes Interhaptics intensity and audio-to-haptics on the gamepad's report 4, with readback and rollback.
- **Marci / Soma Pro haptics**: 0F66 now reads and writes Sensa HD mode, intensity and gain through report 16 with the Marci checksum.
- **Kraken V4 X Sensa HD**: the dedicated Sensa endpoint (interface 4, report 2) now provides mode, gain and stream control in addition to the existing audio page.
- **Wireless Control Pod OLED**: the Layla BLE class-17 page now exposes brightness, roller direction, low-battery threshold, language, home timeout and screensaver.
- **Hanbo AIO lighting**: the 0F35 accessory page now reads and writes the Elsa LED brightness with readback and rollback.
- **Hanbo AIO temperature feed**: the 0F35 accessory page now shows CPU/GPU temperatures and sends them to the AIO through the Elsa `0xC0/0x01` command, so its fan/pump curve has the same temperature input as Synapse.
- **Blade 18 (2025) vapor chamber LED**: the Blade page now reads and switches brightness region 38, matching the 03:83/03:03 reports in the official bundle.
- **Lighting hardware control switch**: Settings → Lighting can now stop all OpenSynapse lighting hardware output, including Razer lighting HID writes, Blade keyboard effects, Chroma and peripheral lighting. Fans, performance modes, DPI, button mapping and battery features stay available, so Razer Synapse or another lighting application can own lighting. A restart is required.
- **Blade fixed fan speed**: 14 Blade models now expose fixed fan control (0233, 023B, 0240, 0246, 024A, 024B, 024D, 0253, 0256, 0268, 026D, 026E, 026F, 0279). Slider bounds follow each official bundle's per-mode range; writes verify both fan zones and the mode and roll back on mismatch. Models without a live tachometer show only the target speed.
- **Cooling pad custom fan curve**: the Razer Laptop Cooling Pad's smart-curve card now offers a Custom mode with 2–5 editable temperature/RPM breakpoints (500–2700 RPM), using CPU, GPU or either temperature. The breakpoints are saved to the profile and restored when the page reopens.
- **Light theme**: Settings now has a Light theme switch that applies immediately; the performance overlay follows the theme and supports a custom text color.
- **Horizontal performance bar**: the performance overlay adds a long-bar layout that arranges metrics horizontally to reduce obstruction, while keeping the compact card layout and its metric, battery and scale choices.
- **Keyboard and headset OLED content**: supported OLED displays can edit home content and layout, image and animation slots, scrolling banners, media and audio layouts, system-information rotation, time/temperature formats and display timeouts, with settings saved to profiles.
- **Audio device expansion**: Seiren V3 Pro adds an 8-band parametric EQ, presets and a high-pass filter; BlackShark adds microphone EQ, HyperSpeed connection priority and touch controls; supported headsets add output source, sidetone monitoring, do-not-disturb and equalizer profile sync.
- **Advanced mouse controls**: cross-mouse DPI sensitivity matching, a Hapticore browsing mode that follows the foreground app, in-game polling overrides and custom Command Dial modes on supported models.
- **Advanced analog keyboard mapping**: four-stage dynamic keystrokes (down/up shallow and deep actuation, single or continuous output and an optional interrupt key), virtual controller axes with configurable curves and dead zones (requires ViGEmBus), and add/rename/remove keyboard mapping sets.
- **Mouse wheel and lighting power**: supported models add three-way wheel modes with an allowed-cycle mask, acceleration and Smart Reel levels, smart dimming and per-slot writes with rollback. The mouse page can turn lighting off when the display goes off or after 1–15 minutes idle, cooperating with Lighting Studio and game Chroma and restoring the original brightness on wake or exit.
- **Accessory and display expansion**: real-time controller stick/trigger calibration, Kiyo camera image/white-balance/focus settings, Raptor 27 panel tuning, Chroma Monitor Stand physical-button actions, per-LED strip/fan layouts for wireless ARGB, nine-point temperature curves for the PWM fan controller, and Razer IoT / ASRock Chroma discovery and lighting profiles. Entries appear only when hardware and native components support them.
- **Restore-default mapping confirmation**: Restore defaults on the mapping page now shows a confirmation explaining that the current layer will be reset and local macros kept; hardware is written only after confirmation.

### Fixed

- **Lighting Studio** now restores the last applied effect as devices become ready after startup or a power-state change, even when the window is hidden. You no longer need to open a device page to start playback.
- **Blade Stealth 13 (2019 and 2020)** now uses the keyboard's single lighting row. This fixes errors when applying effects on models 0239, 0252 and 0259.
- **Display refresh rate** now follows the AC or battery setting when you plug in or unplug the laptop, even while peripheral polling is paused during idle or screen lock.
- **Device discovery** keeps standard and special editions of the same model separate when both are connected. Pairing a different device with a receiver also refreshes the edition information.
- **Viper V3 HyperSpeed** now reports its firmware version and shows the correct battery type prompt. Onboard profiles appear above firmware information on the device page. We removed inapplicable upgrade steps.
- **Device queries** now retry reads interrupted by lighting traffic. If another lighting app keeps blocking communication, OpenSynapse explains how to pause its output and retry.
- **Blade fan speeds** now update independently for the CPU and GPU. A failed read no longer leaves a stale speed on screen. Blade 18 (2025) also reads back manual curve targets of 1,600–1,900 RPM correctly.
- **Cooling accessories** now show measured and target speeds separately for all eight PWM Fan Controller channels. Hanbo shows fan and pump readings separately. Core X V2 refreshes the fan target and curve after reconnecting.
- **Lighting Studio after an automatic lighting rule**: stop sampling the previous project's ambient effect while a game rule owns lighting, preventing the old capture from causing stutter.
- **Blade rule lighting profiles and panel mode**: enabled state, takeover setting, effects and brightness now save to the device's effective rule profile and selected power state. Manual UHD/FHD switching is available again instead of being read-only; Blade 18 (2025, 02C7) still never switches its panel from a software profile or saved-profile replay.
- **DeathAdder V3 HyperSpeed firmware version**: query the full four-part firmware version for 00C4/00C5; when only the shorter fallback responds, do not infer an upgrade result without the missing patch number.
- **Idle device polling**: raw physical keyboard and mouse input now resets the idle timer even when low-level macro hooks are inactive. Synthetic input and generic HID status reports do not count as user activity.
- **Software shortcut playback**: queue system-level copy/paste shortcuts so overlapping shortcut mappings do not cancel one another or replay after a newer macro replaces them.
- **Kraken V4 Pro lighting detection**: discover the receiver's bundle-declared 64-byte HID channel even when it uses FF00 instead of FF14, and report lighting controls unavailable until the channel is ready.
- **Periodic keyboard mapping-mode replay**: rebinding the mapping card after a device refresh no longer forces a retry of the session's "mapping unavailable" cache; only the explicit Read button retries. This fixes the 2–3 second key loss on keyboards such as the Huntsman V3 Pro Mini, whose key table answers but button table does not, where refresh used to enter `0x03` every few tens of seconds.
- **Tray icon disappearing after sign-in or Explorer restart**: when Windows temporarily refuses a tray icon, OpenSynapse keeps the background lifecycle and retries instead of disabling tray mode and showing the window.
- **Blade 15 (2018) keyboard lighting**: 0233 was still behind an obsolete read-only gate, so applying or turning off lighting changed the profile without writing the keyboard. The effect now reaches the device; if Razer Synapse or another app still owns the lighting channel, the UI reports the contention instead of failing silently.
- **Blade 15 (2018) fan speed query**: the model does not answer the live tachometer report, so OpenSynapse no longer sends it and no longer reports a query failure on device refresh.
- **Blade lid close**: after the display turns off, a keyboard effect that was intentionally turned off no longer reads as "not read"; the device row and the top query notice stay clear and recover when the lid opens. Keyboard brightness polling also stops while the display is off.
- **Barracuda X Chroma lighting** now uses the headset's own control command each time an effect is applied. Turning the lights off sets brightness to zero.
- **Lighting hardware control off**: switching it off now also stops the Chroma broker left by the previous session; contended Blade rows show "Paused" and the top banner no longer reports a query failure.
- **Naga V2 HyperSpeed horizontal tilt**: once host mapping owned the mouse, the filter driver forwarded the tilt as report 4 private keys, but the mouse session had no RazerKey path and dropped them. Both the 52/53 input codes and the 104/105 repeat codes now resolve to the scroll-left/right buttons and run their assigned action; the low-level wheel fallback stays for filter revisions that still emit the standard horizontal wheel.
- **Naga V2 HyperSpeed profile apply**: single-profile mice no longer query the active-profile command they reject (`05:84`), so applying DPI stages no longer leaves a hardware query failure banner.
- **Viper V4 Pro DPI button**: host mapping no longer takes the Viper V4 Pro (wired 00E5, wireless 00E6) into driver mode. The firmware keeps the native DPI-stage switch and the DPI button's long-press power-off; previously the host owned that key, so the mouse could neither switch stages nor power off.
- **Barracuda X Chroma battery and EQ** queries could time out at startup. Lighting updates now leave the shared receiver's replies available to the audio page.
- **THX component install (Nari Ultimate)**: when the THX service is already running and only the app's native client is missing, OpenSynapse now installs that file and stops instead of running the official MSI repair, whose `pnputil` custom action can block indefinitely on a busy audio device. A timed-out installer now has its whole process tree terminated, so the next attempt no longer fails immediately with Windows Installer error 1618. The card shows a separate "installing" phase and the timeout message now tells the user to restart and retry.
- **Nari Ultimate haptics strength**: Synapse's intensity is already 0–100 (default 50) and is written straight into the firmware's 16-bit field. The previous code converted through 0–65535, so a device value of 50 read back as 0% and a 50% write sent 32768, which looked broken. Reads, writes and profile saves now use 0–100; wireless queries resend in the bundle's retry cadence, and a failed first read no longer hides the haptics card.
- **Nari Ultimate microphone equalizer**: the audio page now exposes a 10-band microphone EQ backed by the THX V3 capture EQ (`GetCaptureEQGains` / `SetCaptureEQGains`), matching Synapse's 31 Hz–16 kHz curve. Readback, write verification and rollback reuse the existing EQ flow.
- **Installer failing with 1723 on a fresh install**: the VBScript action that closes an older build also ran on a fresh install, where it depends on the script engine and WMI; on some Windows 10 machines those are unavailable and the install failed with 1723 before copying any files. The action now runs only for upgrades, repairs and uninstalls, while a running older build is still closed first.
- **Laptop Cooling Pad** now reads back the target speed correctly for fixed speeds, curves and profile changes. The page shows the target in 50 RPM steps from 500 to 2,700 RPM. Manual refresh logs the raw fan sample because its conversion to RPM is still unconfirmed.
- **Naga V2 HyperSpeed horizontal tilt (follow-up)**: with host mapping active, the filter driver consumes the 0x0800 tilt flag before it reaches the OS. Removing that hook made both the physical tilt and the low-level fallback go silent. When the profile assigns scroll-left/right (0x34/0x35), the filter now hooks 0x0800 again and routes the tilt to the mapping runtime; the low-level fallback remains for driver revisions that still pass the standard horizontal wheel through.
- **Blade fan status codes**: an unknown but readable firmware fan status (such as `0x06` on 02E0, 02E1 and 02C6) is kept and shown as its raw code instead of failing thermal control. Those models can still switch performance modes and fixed fan speeds; hardware writes send only confirmed commands and verify the readback.
- **Nari Ultimate and BlackWidow lighting**: Nari Ultimate brightness and effect writes now verify their result and roll back on failure, restoring lighting after wireless reconnects, display wake and profile replay. BlackWidow V4 75% (02A5) now uses the correct all-region effect and brightness protocol.
- **BlackShark V2 Pro microphone and THX switches**: microphone mute uses the declared system-mute path through the Windows recording endpoint with readback and rollback. When THX V4 reports spatial/EQ switches without a complete curve, toggling those switches alone no longer fails; changing the curve still requires a complete read. Several CoreAudio interface declarations were also corrected, restoring headset audio state, sidetone and system mute monitoring.
- **Audio Mixer 053E**: mixer controls stay hidden until their state has been read, then bind correctly to mute, brightness, input routing and microphone EQ.
- **Protocol-25 keyboards**: incompatible generic HID probing is skipped and firmware queries fall back to the standard protocol, restoring discovery and firmware reads on affected keyboards.
- **Mouse and keyboard polling limits / receiver routing**: polling ladders now follow the physical connection and Razer product declarations. Stock receivers no longer expose accelerated-receiver rates, explicit 4 kHz ceilings are retained, and devices behind 8 kHz or dual-link receivers are discovered and addressed correctly.
- **Shared lighting controls and device routing**: shared Chroma devices, including mice, mouse pads and docks, now keep their lighting controls and route to the right device. Previously some showed a device page but could not apply wave, cycle and other effects, or sent commands to the wrong endpoint. Real endpoints now separate wired and wireless identities and multiple devices so Lighting Studio and profile saves work again.
- **Blade fan profile saves**: fixed speeds and curves save to the device's effective rule profile and power state, survive profile switches and roll back only the control actually changed when a save fails or is cancelled.
- **Windows session lock and I/O pause**: real lock/unlock events are separated from console connect/disconnect so the app no longer pauses on the wrong event; retained state and cleanup failures are reported accurately and devices reconnect on resume.
- **Lighting brightness saves and wake restore**: a brightness-only edit saves the effective or rule profile first and no longer overwrites Lighting Studio; failed saves do not touch hardware. Native, shared and Studio output restore the original brightness after display-off, idle or wake, including an original brightness of zero.
- **Blade session handshake and Fn recovery**: session initialization now waits for and validates the firmware's handshake reply, so a stale reply can no longer make later Fn software-mode recovery, fan writes or normal-mode restore read the previous packet. Startup and wake restore Fn keyboard input before Lighting Studio, so a slow Studio replay no longer blocks mute and other Fn combinations.
- **Keyboard mapping slots, macros and replay**: switching keyboard profiles verifies and selects the target onboard slot first and restores the original slot and mappings on failure. Restore defaults no longer removes local software macro triggers, and disabling or rebinding a macro refreshes the mapping page immediately. Unsupported optional mappings or missing legacy keys no longer discard a successful replay cache, and matching Snap Tap, dial and analog joystick modes are not rewritten. An `Off` readback accepts firmware zero padding but still rejects nonzero data.
- **Mouse host mapping and HyperShift**: legacy `RazerKey/HyperShift` actions are normalized to their layer ownership, with unmappable buttons logged individually. HyperShift software triggers are isolated by device product ID and instance so another mouse with the same button cannot fire them. Failing parallel HID reads surface immediately instead of stalling Fn or macro input.

## [1.7.8-beta5] - 2026-12-11

### Fixed

- **Display sleep after lock or idle**: while the session is locked, and after two minutes without real user input, OpenSynapse now pauses Razer HID reads, driver mode and battery polling, then resumes mappings, DPI stages and macros when input returns. The device link previously kept the display awake through the lock-screen timeout and the 10-minute idle timeout.

## [1.7.8-beta4] - 2026-12-11

### Fixed

- **Device switching**: clicking a device in the sidebar now always opens that device; the group fallback no longer snaps the selection back to the first device, and the device name remains clickable.
- **Tray menu**: clicking the tray icon while its window is not initialized no longer crashes the app.

## [1.7.8-beta3] - 2026-12-10

### Added

- **Disable keyboard virtual controller**: a new Settings switch turns off the HID game-controller device that Razer analog keyboards expose to Windows. Older games no longer mistake the keyboard for a gamepad, and keyboard input is unaffected; turning it off restores the device.

### Fixed

- **Traditional Chinese button labels**: a button whose resource only defines a `Text` key no longer renders as `OpenSynapse.App.ViewModels.MainViewModel`; the PawnIO download button reads 下載 PawnIO again.
- **Mouse button mapping**: a key mapped to the left mouse button now stays pressed while the key is held, so dragging works; previously it injected a single click. Existing mappings migrate automatically when loaded.
- **Device order**: right-clicking a device reliably opens the Move up / Move down menu; the whole row can be dragged to reorder, a click still selects the device, and the drag starts only after the pointer moves past a small threshold.
- **Automatic profile switching**: a sleeping or otherwise not-ready wireless device no longer turns an automatic switch into a "profile not fully applied" notification; the rule stays pending and applies when the device reconnects.
- **Accessory mapping**: accessory devices such as the Laptop Stand Chroma no longer expose or probe button mapping.
- **Blade lid close**: closing the lid no longer makes the keyboard lighting rows look like failed reads; the device stays fully available, the hardware query banner stays clear, and the lights still turn off as designed.

## [1.7.8-beta2] - 2026-12-10

### Added and improved

- **Device order**: the sidebar device list can be reordered by dragging, or with Move up / Move down from the context menu. The order is saved per device model and survives restarts and reconnects; the Blade stays pinned first.

### Fixed

- **Software lighting**: re-arm the custom-frame effect while streaming. Firmware can leave that mode on its own after idling, a display power change or re-enumeration, after which matrix rows are accepted but ignored and the device falls back to a static colour; streaming now recovers without reopening the device page.
- **Blade fans and status reads**: normalize the live fan range before it reaches the curve editor, fixing the `minimumRpm` crash when a performance mode is applied on 5700 RPM models such as the Blade 15 (2018). A reply crossed from another program polling the same EC now falls back to the model contract instead of reaching the editor. When the Blade HID channel stays busy, fail fast, keep the last confirmed telemetry, and tell the user to close the other app instead of marking every capability as unreadable.
- **Peripheral firmware**: devices that declare no firmware-version transaction, such as the Viper V3 HyperSpeed, no longer crash the app when firmware detection is started; the version is reported as unavailable instead.
- **Device messages**: when another Razer app holds the HID channel, the overview now shows one actionable sentence instead of a protocol dump with transaction bytes. Raw details stay in the log and on the Diagnostics page, and the duplicate channel-busy line is shown once.

## [1.7.8-beta1] - 2026-12-10

### Fixed

- **Mouse shortcut presets**: Copy, Paste, Cut, Task Manager, Close app and Switch apps now write the ordinary Ctrl/Alt chord to the mouse firmware instead of a software macro that needed the host to observe the button and replay it. Win-based shortcuts stay in software, and re-saving a mapped chord no longer turns it back into a macro.
- **Dynamic sensitivity**: choosing Custom from a built-in curve now opens the 250-point editor with a neutral 1.0 curve; the mode was previously unreachable until a custom curve already existed on the device. An active custom curve whose read failed stays locked so its stored table is not overwritten.

## [1.7.6] - 2026-12-07

### Added and improved

- **OSD and performance overlay**: use a branded bottom-right OSD for mode changes, profile results, low-battery alerts and continuous-macro notices, with compact cards and adjustable duration. Choose performance metrics, device batteries, load graphs and scale.
- **Mapping editor**: use device artwork and selectable hotspots for Naga top/side plates, supported controllers and Wireless Control Pod. Preview unsaved assignments and use Win with Ctrl/Shift/Alt combinations or F13–F24 outputs.
- **Analog keyboards and onboard profiles**: edit per-key actuation, apply to all analog keys, restore mappings once per Windows sign-in, and write saved assignments to a selected onboard slot.
- **Mouse software mappings**: support 25 legacy mouse and dock product IDs through shared RzUdd transport, and device-scoped side-button macros and software shortcuts for the Naga V2 HyperSpeed USB receiver.
- **Blade display color and recovery**: select supported factory SDR color modes and installed ICC profiles, recover calibration from this computer's own data, and use manual NVIDIA recovery or an optional global recovery shortcut that is off by default.
- **Surface calibration library**: delete saved custom surfaces while keeping the mouse's active calibration.

### Fixed

- **Macros and input**: recover elevated input for administrator windows and complete final key releases when a macro changes foreground. Prevent remapped clicks from invoking the physical target button's macro, repeated wheel shortcuts and incorrect dedicated-key triggers.
- **Profile switching**: preserve independent saved mappings. Select and read back the target Naga onboard slot before applying assignments, roll back in reverse order on failure, and report actual profile-application results.
- **Lighting and background overhead**: improve short HID frame waits and mismatched-reply recovery, install input hooks only when needed, reuse Raw Input buffers and bound capture and pending output frames.
- **Snap Tap and indicators**: select the model's single-pair or multi-pair protocol, use the active onboard slot and roll back failed writes. Use the BlackWidow speaker-mute indicator overlay.
- **Blade GPU and older models**: enable and verify the discrete GPU before switching the MUX, persist pending-restart state across process restarts, and keep the GPU enabled when the route is unknown after wake. Correct 2018 Advanced fan targets, lighting dialect and Fn driver extraction.
- **BlackShark audio**: use the correct V2 HyperSpeed EQ group and enabled state, serialize reads and writes, retry transient failures and roll back failed transactions. Repair the matching V2 Pro THX component and refresh its endpoint, service and native state.
- **Headsets and cameras**: recover Barracuda X Chroma lighting endpoints, correct Noa and MXIC audio discovery and split replies, and improve Kiyo native-component discovery and load errors.
- **Device recovery and capability display**: retry startup and dock reconnection discovery, clear recovered query warnings, isolate optional wheel/wireless query failures, and hide dynamic sensitivity on products that do not declare support.
- **Installation and public policies**: increase file versions for upgrades from 1.7.6 betas, and publish code-signing, privacy and uninstall information.

### Usage requirements

- Software macros and host mappings require OpenSynapse to remain running. Legacy mouse mappings also require the matching Synapse 2 rzudd driver; that path does not support HyperShift or onboard macros.
- This release includes code fixes for reported device issues. Reporter confirmation is still pending for 2026 Blade black-screen/wake behavior, factory color, Naga profile switching, EQ/THX and sustained input smoothness. The production signing certificate is awaiting issuance; these downloads are unsigned.

## [1.7.6-beta5] - 2026-12-07

### Added

- **Blade display color**: select supported factory SDR color modes and installed ICC profiles, and recover factory calibration using this computer's own calibration data. Show component installation and recovery errors, and respect HDR restrictions.

### Fixed

- **Macro playback**: recover the elevated input agent for administrator windows, retain the current playback session's final key releases when its own action changes foreground, and report the actual stop or input failure. Hold-to-play still stops when its target loses focus.
- **Input and lighting overhead**: install low-level hooks only while needed, reuse Raw Input buffers and subscriber snapshots, avoid blocking pointer recovery, and bound capture draining and pending lighting frames.
- **Naga profile switching**: select and read back the incoming profile's saved onboard slot before replaying its mappings. Roll back slot changes and assignments in reverse order after a failure.
- **Wheel shortcuts**: apply one input pulse per wheel action, remove stale firmware turbo assignments from saved software bindings, and avoid playing a device wheel binding again on release.
- **Blade GPU transitions**: enable and verify the discrete GPU before changing the display MUX, retain restart-required state until a new Windows boot, and avoid disabling the GPU when the display route is temporarily unknown after wake.
- **Blade 15 Advanced (2018)**: correct the supported fan target range and lighting dialect, probe live fan RPM only when firmware supports it, and preserve the matching Universal driver files during Fn driver repair.
- **BlackShark V2 HyperSpeed EQ**: select and verify the correct EQ group and enabled state before writing, serialize device transactions, retry transient read failures and restore the previous settings on failure. Keep edited curves visible through background refreshes.
- **BlackShark V2 Pro THX**: repair the matching installed component, refresh its audio endpoint and service, and require a fresh native read before reporting THX as ready.
- **Mapping editor**: preview unsaved assignments on the selected key, support F13–F24 outputs, and keep the full keyboard input list available when saved mappings are incomplete.
- **Device query warnings**: refresh query failures independently from profile-application errors and retry failed full reads in the background, so recovered devices no longer retain stale warnings.
- **Keyboard indicators and device reads**: use the BlackWidow speaker-mute overlay and isolate optional haptic-scroll and wireless reads so a failed optional query does not hide otherwise usable controls.

## [1.7.6-beta3] - 2026-12-04

### Added

- **Per-key analog actuation**: edit the selected analog key's actuation point from the mapping diagram or input list, using the range supported by that model. Apply to one key or all analog keys, with readback, profile persistence and rollback on failure.
- **Keyboard startup mapping policy**: optionally restore mappings once per Windows sign-in, when the keyboard first becomes ready. Refreshing, reopening OpenSynapse and automatic profile switches then preserve the live mappings; manual Apply remains available.
- **Keyboard onboard mapping saves**: write the current profile's saved mappings to a selected onboard slot and activate it, with readback and rollback on failure. Software macros and shortcuts still require OpenSynapse to remain running.

### Fixed

- **Snap Tap compatibility**: select the device's single-pair or multi-pair protocol, show the actual group limit and use the active onboard profile when applying settings. Try the other read protocol only after an explicit unsupported response, and restore the previous settings if write verification fails.
- **Software lighting stutter**: use high-resolution waits for short HID frame delays while retaining required hardware pacing, reducing avoidable pauses in effects such as Fire. Add output timing and failure diagnostics, and report runtime errors on the UI thread.
- **Nested mouse assignments**: prevent a button remapped to an ordinary mouse click from triggering the macro assigned to that physical target button, including when both assignments are saved together.

## [1.7.6-beta2] - 2026-12-04

### Fixed

- **Profile mapping preservation**: keep each profile's saved button assignments independent while switching profiles, and restore the editor from the selected profile instead of replacing it with another profile's live hardware state.
- **Mouse Dock Pro reconnection**: retry incomplete dock-child discovery so paired mice can recover after the dock reconnects.
- **Basilisk dynamic sensitivity**: hide dynamic sensitivity on Basilisk V3 35K and V3 Pro 35K variants whose product configuration does not declare support, even though shared protocol handlers are present.

## [1.7.6-beta1] - 2026-12-04

### Added

- **Legacy mouse mappings**: add device-scoped button mappings for 25 legacy mouse and dock product IDs, including Ouroboros, Naga, DeathAdder and Orochi, through the shared Synapse 2 RzUdd channel. Only saved inputs are taken over. Exit and recovery restore owned mappings, including Orochi P2 hardware-profile fields, only while they still match OpenSynapse's installed values.
- **Naga V2 HyperSpeed software actions**: enable side-button macros and software shortcuts over the USB receiver with device-scoped input, keeping physical keyboard input independent. Check the filter driver, mapping runtime and recovery host before applying, with actionable messages when they are unavailable.
- **NVIDIA emergency recovery**: add a manual GPU restart and an optional global recovery shortcut, disabled by default. Recovery keeps the graphics mode unchanged; a saved shortcut attempts recovery immediately while OpenSynapse runs. Restarting the GPU may briefly blank displays and interrupt graphics applications.
- **Performance overlay customization**: select individual performance metrics and device batteries, show or hide the CPU/GPU load graph, and adjust card scale. Compact and detailed presets and a live preview are available; choices persist after saving.
- **Notification OSD**: replace Windows toasts for mode changes, profile results, low-battery alerts and continuous-macro notices with a card bearing the OpenSynapse logo and brand in the primary display's bottom-right corner. Add compact cards, automatic or 1–10-second display duration, and a preview; notifications do not take focus.

### Changed

- **Mapping diagrams**: use model artwork and selectable hotspots for Naga top/side-plate views and supported controller views, with current assignments and an expandable input list. Wireless Control Pod gains a control diagram and gesture editor that retain unsaved selections through refresh.
- **Analog controller assignments**: selecting a key on the analog keyboard diagram or in the mapping list now selects and highlights the same controller-assignment row. Edit the selected key directly or expand all mappings, and apply changes explicitly.
- **Keyboard combinations**: add all Ctrl/Shift/Alt combinations with Win while preserving existing saved modifier selections.
- **Surface calibration library**: delete saved custom surfaces without changing the mouse's active calibration. Clarify when the displayed sampled lift-off distance comes from the saved value because firmware does not report it.
- **Device names**: omit connection suffixes such as Receiver, Wired, Wireless and Bluetooth from peripheral display names while retaining their connection identities.

### Fixed

- **Profile switch feedback**: report manual and application-rule profile switches after application finishes, including partial device or lighting failures, interruptions and offline saves. Suppress repeated automatic-switch notices during startup or unchanged retries.
- **Startup and wireless reconnection**: retry missing or unresolved devices with bounded startup backoff, and rediscover paired mice after dock/receiver reconnection or wireless connection notifications. Treat paired but disconnected mice as offline instead of reporting a control-channel error.
- **Blade lighting and mouse reads**: recover Blade lighting output after mismatched HID replies by retrying the affected lighting write or complete frame. Retry mouse read queries when stale replies prevent matching the request.
- **Barracuda X Chroma lighting**: attach the discovered lighting endpoint before creating the headset session, and rebuild the session when that endpoint changes, so lighting controls appear and recover after discovery.
- **Noa and MXIC audio controls**: validate Noa headsets through their audio firmware channel, including 91-byte HID collections carrying the 65-byte report, instead of treating them as generic HID devices. Correct MXIC Mabel T1 initialization and split-reply parsing, and retry transient replies or timeouts.
- **Kiyo camera detection**: find native camera DLLs in application and installed Synapse module directories, including versioned filenames, resolve adjacent dependencies and report actual load failures. Show the camera's model name instead of a generic USB parent name.
- **Keyboard software triggers**: correct trigger resolution for firmware key tables, dedicated keys, extended Print Screen and numpad +/−.

### Current limitations

- **Legacy mouse hardware verification**: code integration and simulated validation are complete; validation on physical mice is still pending. The matching Synapse 2 rzudd driver is required, and software mappings require OpenSynapse to remain running. HyperShift and onboard macros are unavailable on this legacy path.

## [1.7.5] - 2026-12-03

### Added

- **Keyboard mute indicators**: synchronize the Windows default speaker mute state with the mute indicator on supported Razer keyboards, including reconnects.
- **BlackShark V3 Pro EQ**: add ten-band hardware EQ to supported PC and PlayStation models, with onboard slot and preset selection. Save curves by hardware slot and restore them with profiles, with write readback and rollback on failure.
- **Blade and Windows power-mode linking**: optionally synchronize Blade performance modes with Windows power modes in both directions. Configure each Blade mode's Windows target, including leaving Windows unchanged, and choose the Blade target for each Windows mode. Linking is off by default and requires a controllable Blade.
- **Blade global hotkeys**: assign shortcuts to cycle performance modes or enter a specific mode from an external keyboard, while retaining Fn+P. Shortcut conflicts are reported without discarding the previous bindings; settings are independent of macro profiles.
- **Software profile shortcuts**: bind supported device buttons to a named software profile, including switching between macro and everyday profiles.
- **Macro preview**: show compact, spaced input blocks with separate press, release and delay indicators.
- **Taskbar battery appearance**: customize the font, display size, text color and icon/charging color in Settings, with a live preview, automatic saving and a reset to defaults.
- **Peripheral mapping defaults**: restore native button assignments for the current page, layer and device profile. Corresponding software triggers are removed while macro definitions and other layers remain intact; failures restore the previous assignments.
- **Profile library**: browse device-setting summaries before activating a profile, create from the current profile or a blank one, and manage application-switching rules in a dedicated tab. Export one profile or back up the whole library; ordinary imports append profiles, while whole-library restore creates a recovery backup first.
- **Xbox headset controls**: per-model main and microphone EQ, microphone boost and noise reduction, volume normalization, monitoring, auto power-off and sleep, lighting timeouts, low-latency mode, incoming-call action, dongle indicator, mute prompt, auto pause and touch gestures. Settings save into profiles and restore on reconnect.
- **Bluetooth headset controls (AP BLE)**: model-specific main and microphone EQ, ANC, Chroma and device controls, with saved settings restored after reconnecting.
- **Per-application rule lighting**: a matching rule now applies its profile's lighting when the app is in front, suspends Studio and Chroma output while it owns the LEDs, and hands them back when the app leaves. Every rule has an "apply lighting" toggle, rules can target Blade laptops, and the rule editor lists recently seen apps first.

### Changed

- **Macro assignment indicators**: highlight macro-bound keys on the keyboard diagram and update the highlights when assignments change.
- **Chroma lighting labels**: clarify that the permission allows Chroma integrations to take over device lighting, across all eight interface languages.
- **About and updates**: add Star and Gitee links, use Gitee's vector logo, and move automatic-update controls into the About tab, so Settings no longer has a separate Updates tab.
- **Device settings**: group controls into capability-based tabs, with mouse DPI in its own tab, profile shortcuts under buttons, and Blade power controls under Power. Profile context stays visible when multiple profiles exist; a single-profile setup does not show the extra card.
- **Audio and settings**: keep device audio and microphone controls separate from THX. Blade THX controls and About now open inside the main window. Settings are grouped into tabs, and Diagnostics prioritizes log export.
- **Lighting Studio**: bring device scope next to Apply, distinguish preview playback from device output, and give the editing canvas more room with compact property and color controls.
- **Navigation and macros**: prioritize devices and profiles on the default overview, add direct navigation from macro bindings to device assignments, and retain the macro editor's side-by-side properties/recording options and expanded keyboard/mouse controls.

### Fixed

- **MSI upgrade shutdown**: wait for background app and service processes even when Windows denies access to their wait handles, and recognize an already stopped service correctly. This addresses the false process-running error that could make the first installation attempt fail and the second succeed; a genuine shutdown timeout still blocks the upgrade.
- **Keyboard number-row mappings**: correct the shifted 1–0 key identifiers in standard HID, firmware-key and analog-key editors. Existing saved assignments retain their key IDs and should be checked again if they were created with the shifted labels.
- **HyperSpeed shared receivers**: continue discovering a paired keyboard when the receiver-side mouse is offline or its control probe fails. Preserve known paired devices through unreadable receiver status, and clear stale children when a valid response reports none.
- **Input overhead without devices**: register the fallback Razer-key handler only while a mouse, keyboard or Blade is connected, reducing unnecessary input-hook work when no compatible device is present. Reconnects enable input handling before restoring mouse driver mode.
- **Startup lighting restoration**: handle and log expected display-driver query failures, including COM errors, so a display refresh failure does not interrupt keyboard-lighting restoration. Retry incomplete Blade and peripheral lighting restores in the background without opening a page; cancelled attempts remain retryable, while active Studio, Chroma and application-rule lighting retain control.
- **Extended brightness readback**: when a device rejects the all-region brightness query and has no known readable zone, retry with its first firmware-reported lighting region. Disconnected wireless devices keep their original error instead of triggering unrelated fallback queries.
- **Taskbar battery placement**: account for Windows 11 notification icons and the input indicator when only the clock has native window bounds, avoiding placement over the system tray.
- **Dynamic sensitivity availability**: hide the editor on Pro Click Vertical variants that expose shared protocol commands without declaring product-level support.
- **Basilisk V3 Pro button mappings**: validate native DPI, profile and wheel actions by the selected assignment instead of the physical button's factory function, so a supported reassignment no longer prevents host mapping from starting for the whole mouse.
- **Mapping mode coordination**: serialize device-mode transactions, preserve the previous mode and restore native input for keyboard and keypad software triggers. Parse composite mouse assignments correctly when firmware reports a payload length of one byte.
- **Device diagnostics**: attribute profile-application errors to the actual device instance instead of showing an unrelated device's failure on the Blade or another device card. Include process memory, handle count and startup-time snapshots to help investigate resource growth.
- **Diagnostic logging**: move file writes off input callbacks into a bounded background queue, share writers for the same path and coordinate rotation across processes. Retain queued messages during lock contention, back off after write failures and suppress repeated identical rule-failure logs.
- **Log export**: compress diagnostic bundles in the background with file-count and size limits. Skip individual unreadable optional logs without losing the bundle, and publish the archive only after compression succeeds.
- **Diagnostic file retention**: limit the age, count and total size of generated crash reports and exported bundles while leaving unrelated files untouched.
- **Bluetooth operation lifecycle**: drain in-flight Protocol30 operations before disposal, close connections that finish after cancellation and prevent stale operations from replacing the currently selected device or mapping session.
- **Background resource use**: stop Studio capture when neither a visible preview nor hardware output needs it, and pause unused background reads when the window is minimized. Preserve active lighting and floating-window consumers, resume visible preview sampling after hardware output stops, and avoid full rediscovery on window restore. Mako X and Jolie audio-reactive effects no longer start screen capture.
- **Lighting Studio toolbar**: wrap zoom, rotation and device controls on narrow windows instead of clipping buttons.
- **Accessory music lighting**: restore audio-reactive output on single-row, single-column and single-LED accessories instead of leaving them dark or unresponsive.
- **Mouse Dock Pro lighting**: select the device mode required for custom-frame output and return to normal mode for firmware effects.
- **Saving lighting while off**: allow saving the disabled state without starting a software effect or reapplying the selected effect.
- **Mouse turbo mappings**: support keyboard and mouse-button turbo assignments during host mapping, stop repetition on release and clean up held outputs when the session ends or output fails. Wheel input fires a single pulse to avoid endless repetition.
- **Mouse private-key macros**: correct DPI-key trigger resolution and ambiguous private-key mappings, and fall back to the product's button list when firmware returns an empty or duplicate list. Host mapping now requires a running private-key input reader and shuts down if that reader stops.
- **Tartarus Pro numbered-key mappings**: connect keys 1–20 through device-scoped analog report 6, with driver-mode readback, duplicate-input suppression and recovery. Hardware confirmation is pending.
- **Surface calibration**: restore the required sampling input and device-mode lifecycle, including cancellation, selection changes and cleanup. Apply and verify calibration after leaving the temporary sampling mode, distinguish firmware that does not echo sampled lift-off values from an actual mismatch, restore the previous calibration when aborting sampling, and prevent private-key mode changes from interrupting calibration.
- **Headset readback**: preserve available settings through transient failures and repair shared HID transport cancellation and recovery. Serialize BlackShark reads, writes and THX refreshes so concurrent operations do not overwrite device state or hide failures. Move blocking MXIC state/EQ reads, headset and wireless-accessory battery queries, and THX service checks off the UI thread to keep the interface responsive.
- **Device navigation**: avoid switching to the wrong device settings page and keep empty-device navigation responsive.
- **Pairing action placement**: "Pair new device" now appears only when the wireless receiver itself is selected, instead of on the Blade and every other device page.
- **Fan curve persistence**: save the curve before the hardware write, so a transient EC failure cannot discard it; load the stored curve as soon as the Blade model is detected instead of waiting for telemetry.
- **Rule editor crash**: opening Add Rule or selecting a device no longer crashes on systems where `user32.dll` has no unsuffixed `GetWindowTextLength` export.
- **Refresh-rate notice**: an unsupported saved rate now appears as a one-time warning and clears on the next readout instead of staying on the overview until a manual re-detect.
- **Profile recovery**: a single out-of-range value now resets only its own section instead of quarantining every profile. Unreadable files are still preserved, and save or import validation errors are reported instead of crashing.
- **Macro playback safety**: playback stops when the foreground window changes, imported command macros start disabled, and the elevated input agent verifies both pipe ends before accepting input.
- **Lighting performance**: HID, ARGB, headset and Chroma output now run on independent cadences with cached HID sessions and identical-frame keepalive, so a slow endpoint no longer drags every effect down with it.
- **Accessibility and recovery**: Bluetooth headset controls have visible labels, keyboard focus returns after switching devices, tray battery retries back off and stop after five attempts, and the window paints from cached rows before discovery.
- **Taskbar battery strip recovery**: rebuild the strip after a failed attach, such as a shell restart or an install over a running app, and keep rescanning with backoff while a device that already reported a level is missing, instead of waiting for an unrelated device event.
- **Taskbar visibility**: each battery strip follows its own taskbar, including when the taskbar is revealed over a fullscreen game or after Alt+Tab. A game on one monitor no longer hides strips on other monitors. Battery display also initializes after a silent startup without requiring the main window to be opened.
- **Ambient capture performance**: downscale captured frames on the GPU before CPU readback, reuse frame buffers, and limit capture updates to reduce screen-sampling overhead during games.
- **Imported Studio palettes**: honor a single color stop in ripple, wave and other shared-palette effects, including recoloring during playback and transparent overlays, without switching effects to refresh the palette.
- **Numeric setting saves**: apply edits made with number-box increment/decrement buttons or keyboard shortcuts. Coalesce repeated clicks and preserve completed edits when switching tabs or leaving a page, while cancelling edits that belong to a different device or profile.
- **Xbox headset discovery**: implement the native controller aggregation contract required by Windows and resolve controller add/remove callbacks correctly, addressing devices such as Kaira for Xbox whose USB identity was found but whose control interface remained unavailable.
- **Wireless battery after sleep**: retain the last reading and verified read endpoint while a mouse sleeps; a successful wake read refreshes discovery so device and tray state can recover.
- **Profile switching**: re-read the selected device after saved settings are applied, including receiver-connected devices, so switching A → B → A does not leave controls showing the previous profile's values. The profile page reports hardware-application failures separately from file saves.
- **Headset EQ presets**: preserve editable onboard curves by preset, restore their saved selection, and roll back unsuccessful writes or profile saves.
- **Blade function-row lighting**: restore the confirmed Fn mode and its lighting after software-mode takeover, profile switching and display wake, without interrupting keyboard input if the indicator write fails.
- **Startup navigation**: load the first device page on the initial click and complete startup-overlay cleanup when its exit animation cannot run.
- **Huntsman V3 Pro Snap Tap**: keep the editor visible after a failed read, retry independently of per-key actuation and Rapid Trigger, and add a refresh button. Switching onboard profiles reloads the settings; failed or mismatched write readbacks no longer report success.
- **Peripheral settings**: retain existing HID/Bluetooth controls, DPI stages and profile selection after transient read failures; lighting-zone reads can retry too. Explicitly unsupported settings remain hidden.
- **AW speaker EQ**: write the preset and its bands as one transaction, so a failed write cannot leave the preset applied without its curve.
- **Taskbar charging color**: use a darker green in the light theme so the charging state stays readable.

## [1.7.4] - 2026-11-28

### Added

- **Help center**: offline Chinese and English guides with interactive control examples.
- **Preset editor**: create, open and fine-tune `.oschroma` presets, preview changes, and save or export them. The app includes 12 free starter presets.
- **Lighting Studio scenes**: a default browse view with six layered scenes—Aurora Breathing, Heartbeat, Neon Chase, Deep Echo, Lava Pulse and Prism Sweep—on a shared timeline and 96×96 canvas. Apply a scene to supported devices or expand it into an editable profile.
- **Lighting output scope**: take over only selected devices. Ambient layers can map the whole canvas, selected devices together, or each device independently, keeping adjacent devices from shifting the keyboard's screen sampling area.
- **Keyboard animations**: import `.chroma` animations on RazerHid keyboard pages for software playback; the animation stays with the lighting profile.
- **Mouse surface calibration**: capability-based presets, manual sampling, lift-off and tracking settings, with cancellation, timeout recovery and saved custom surfaces.
- **DPI stage shortcuts**: switch with the 1–5 buttons, without a duplicate stage input. The highlighted stage follows the mouse's physical DPI button within a few seconds.
- **Naga V2 Pro haptic wheel**: edit stages and custom curves over USB or the receiver, verify writes and restore previous settings on failure. Bluetooth exposes supported stage settings.
- **Naga V3 Pro scroll wheel**: tactile, free-spin and micro-tactile modes, including profile apply and Smart Reel.
- **HyperBoost CPU power limits**: adjust CPU power presets in Custom and HyperBoost modes. HyperBoost retains its own firmware baseline, and a failed save restores the previous hardware values.
- **Kraken V3 Pro**: connect the 052C receiver and 052D wired identity through the NXP serial channel, with battery, sidetone, silence-detection sleep, haptics and profile restore. Detection also handles ports whose IDs omit VID/PID.
- **Ripsaw HD audio**: speaker, PC, HDMI and microphone monitoring volume/mute controls, with saved settings restored on connection.
- **Clio audio**: dedicated Clio and Clio X EQ and power controls.
- **Nommo audio**: native Nommo Chroma and Nommo Pro volume, mute and EQ presets; Pro also supports eight-band EQ, bass, Dolby, input selection and profile restore.
- **Dock volume**: Thunderbolt 5 Dock, Monitor Stand, Laptop Monitor Stand and Handheld Dock can control the current Windows default playback device's volume and mute state.
- **Wireless Control Pod**: eight button/rotation gestures can use media actions or saved macros over its dedicated Bluetooth connection; device mode is restored when the session ends.
- **Taskbar status strip**: an optional, persistent “Click to open the app” setting opens the existing main window. It is off by default.
- **Download progress**: driver and THX downloads share a panel showing progress, bytes, speed and remaining time. Packages of 4 MB or more use four parallel requests when the server supports ranges.
- **Update source**: choose Automatic, Gitee or GitHub. Automatic prefers Gitee and falls back when it is unreachable or behind.

### Changed

- **Apply on edit completion**: headset audio, mouse and keyboard settings apply when editing finishes. Clicking outside the input group, including blank page space, commits numeric edits; Enter finishes editing without activating another button. Related inputs remain one edit, continuous changes are coalesced, and failures remain visible.
- **Device navigation**: click the whole Devices row to expand it and open the first device; click again to collapse it. The pane initially fits the longest product name within available space and retains a manually dragged width. The resize tooltip and green hover line are removed.
- **Macro held steps**: with auto-release off, a key stays pressed until the trigger is released or playback stops. Held steps support single playback; loops and repeats reject them. Macros that relied on the old forced release at completion now hold the key.
- **Macro trigger bindings**: the library and editor show read-only summaries; the device assignment page is the editing entry point. Clearing one key preserves the macro's other bindings.
- **Shared macro library**: recordings are shared across profiles, while triggers, assignments and enabled state remain per profile. New profiles have the existing macros available but unbound. Migration keeps differing recordings that shared an ID; deleting a macro requires removing its remaining profile bindings first.

### Fixed

#### Input, mapping and profiles

- **Keypad mapping families**: Nostromo, Orbweaver, Tartarus and their Chroma variants use the legacy driver input path; Tartarus V2 and Tartarus Pro use per-device driver interception and host mapping. Correct ordinary keys, D-pad and wheel actions, keep normal and HyperShift layers separate, and retain the layer used at key-down until release.
- **Tartarus V2 Pro**: use its own 27-key onboard mapping table and active keymap, restore the previous target after reads/writes, and verify saved assignments. Reserved controls and joystick axes are excluded from ordinary key rows.
- **Naga side plates**: separate firmware button IDs from private input IDs, name 2/6/7/12-key plate entries by model, and use product tables when firmware omits its list; complete Naga Epic, Pro and V2 Pro identities and connection aliases. Unreadable slots cannot be edited, and input state is scoped to the physical mouse. Preserve old software bindings when saving other keys, clearing a shared trigger only after its last reference is removed.
- **Keyboard media and extra keys**: restore clickable media-key entries and independent keyboard-service mapping reads/writes. Huntsman V3 Pro and 8KHz models retain their own Play/Pause, Xbox Game Bar and Cycle Apps assignments; incomplete device lists no longer hide supported controls. Reads recover from an interrupted save that left the keyboard in driver mode.
- **Input order and release**: process driver events in submission order so press/release events cannot overtake one another. Retry failed macro key releases before another playback and preserve recovery on shutdown.
- **Nested mappings**: a source mapped to an occupied target calls that target's native action once, leaving its macro to the physical target key. Unsupported host-injection combinations, including mouse buttons 6–10 and self-native private keys, report an error instead of nesting again.
- **Background and hot-plug mappings**: maintain mouse driver mode while hidden and create private-key readers for newly connected devices. Macro trigger/playback choices persist even before assigning a trigger.
- **Profile actions and selection**: New, Clone and Rename prompt for a valid, unique name; cancellation preserves the profile. Refreshing the catalog no longer switches a newly selected profile back to the first entry.
- **Profile references and rules**: rename application-rule references with the profile, block deletion while references remain, roll back a failed rule save, and warn about missing imported targets. Blade performance/fan edits no longer mark unrelated devices as manually overridden.
- **Onboard and Bluetooth profiles**: background reads preserve an unapplied slot selection. Bluetooth mapping and scroll changes target the active profile; Mouse Dock Pro accepts short linked-device profile replies.
- **Polling-rate controls**: retain controls after transient readback failures and preserve the selected fullscreen rate instead of showing an empty value after switching, including 8000 Hz. Device changes and initialization no longer save a control's temporary default; failed saves restore the selection.
- **DPI and calibration**: applying the stage table also applies the active DPI. Viper calibration no longer dismisses its start panel on a valid short reply; Enter, Space or any mouse's left button can finish sampling while the pointer is suspended. Cancellation restores sensor state, and firmware-recalculated Manual/Mini values remain applied but unconfirmed instead of being discarded.
- **Calibration display**: retry an interrupted initial read when reopening the device page, so the current mode and parameters appear without reopening the selector. Preserve edits after a completed read.
- **Receiver indicators and mouse power**: use each receiver's command channel and the correct three status modes, with readback checks. Indicator colors follow connection/battery state rather than a custom RGB value. Correct the low-battery threshold command for the affected mouse family.
- **Mapping layout**: align mouse key lists at the top and place hotspots using the product image's actual offsets, including Basilisk V3 Pro Phantom Green.

#### Lighting

- **Keyboard frame output**: initialize extended custom mode once per output session, retain the latch required by older keyboards, and use model-specific payload lengths, pacing and transaction channels. Failed writes and reconnects reset the session for reinitialization.
- **Key-triggered effects**: associate input and lighting HID interfaces by physical device. Reactive fade and ripple effects use individual key presses, preserve other keys' effects, and keep unlit overlay pixels transparent rather than blacking out lower layers. Fresh presses survive the first frame or a long rendering gap.
- **Studio regions and timing**: keep each layer's region when switching layers; applying a new selection replaces that region. Maintain shared scene timing across device renderers and remove stale layer/device state when the canvas changes.
- **Dock and mouse output**: preserve separate logical devices on a shared HID path and send the full Basilisk V3 Pro 35K frame to the mouse channel instead of only changing Mouse Dock Pro.
- **Ambient capture**: recreate buffers after resolution changes, retain the last valid frame during transient capture failures and reopen capture automatically, covering fullscreen transitions that previously left screen-sampled lighting black.
- **Chroma takeover and restore**: show per-device takeover controls even when the global service is off, honor device permissions and keep Studio running when only preferences change. Restore devices after game sessions, including sessions whose writes timed out; one failed target no longer blocks the rest.
- **Stop and display-off recovery**: stopping Studio restores device-card lighting, as does removing a device from its scope. Display-off handling pauses frame output before switching peripherals off and restores saved lighting on wake, avoiding competing profile writes.
- **ARGB effects**: expose supported Wave and Starlight modes on wireless ARGB controllers, with color inputs appropriate to the selected effect.
- **Studio layout**: fit the canvas after viewport changes while preserving manual zoom, place styled output-scope controls at the bottom, and display cached device images while refreshing them in the background.

#### Audio

- **THX presets**: list native V3/V4 presets and filter V3 choices by device and spatial mode. Shared names and immersive/competitive labels use the Synapse translations in all eight supported languages while native IDs stay unchanged. Visible THX cards follow native preset/curve changes every two seconds without writing them back.
- **THX state and feedback**: retain usable controls after a rejected write or partial read, preserve half-decibel EQ values and parse service paths containing spaces correctly. “Saved” appears beside Refresh without moving the page; the device-header identity tooltip is removed.
- **Hardware EQ and Leviathan V2 Pro**: use each protocol's value scale and readback semantics, attempt rollback after partial combined writes, and keep unavailable curves uneditable. Correct Leviathan V2 Pro's EQ scale that made bands appear at maximum and restore its spatial/head-tracking mode selector.
- **Audio discovery and Bluetooth**: keep multiple receivers visible independently, preserve the six supported Kitty Bluetooth models' identities, accept their documented responses and release failed connections before retrying.
- **Nommo V2 and Soma Pro**: use their own report IDs and capabilities, restore Nommo's seven bass levels and retain Soma's 0.1 dB EQ precision.

#### Blade, interface and performance

- **Blade performance and fans**: accept the Blade 18 (2026) GPU Extreme readback without adding an unverified write option. Re-declare manual mode before the first fan-curve write, and retry the touchpad indicator after software takeover until the EC confirms it.
- **Blade lighting**: reapply saved effects on startup and window restore even if another thermal setting fails; correct the right-Ctrl/left-arrow LED overlap. Diagnostics use localized labels.
- **Scrolling and device refresh**: restore the 1.7.3 wheel step on the six main pages and remove the whole-page fade. Display queries and refresh-rate changes run off the UI thread; unsupported or unresponsive probes are cached for 30 seconds, busy write queues skip readout ticks, and slow cards no longer hold one shared lock for all reads.
- **Preset preview resources**: stop rendering when playback is paused or the editor is hidden/minimized, and resume with the window.
- **Battery displays**: refresh while the app is hidden and share device readings with the tray. The taskbar strip redraws live state every second with a ten-second HID read interval, recovers from transient taskbar errors and avoids secondary-monitor clock and task-button areas. Devices without battery support are excluded.
- **Device application rules**: use the page's card style below key mapping, show the card only when applicable and restore its separator.
- **Small UI fixes**: exporting logs opens the folder with the file selected; About keeps the brand credit untranslated.

#### Installation and device communication

- **MSI shutdown**: fix helper startup failing with WMI error 21 and falsely reporting that input recovery is still running. Report actual launch/query failures and preserve recovery/updater waits.
- **Service installation and requests**: register the service during elevated MSI installation; optional registration can retry on first launch. Protect service-directory ownership, verify driver packages in the protected service cache, and keep invalid-path requests from terminating the service worker.
- **Download failures**: validate returned byte ranges, cancel remaining segments after a failure, bound stalled reads and replace cached packages only after a complete download. THX manifest requests use the current proxy with a 15-second timeout and one retry.
- **Device communication**: correct affected peripheral report lengths, product aliases and profile/port response checks, and improve timeout cancellation and native resource cleanup.

### Current limitations

- **Naga side-button software bindings**: new software macros, Windows shortcuts and implicit host forwarding remain unavailable until an independent, suppressible input path is implemented. Supported firmware mappings and onboard macros remain available; old software bindings are retained for removal and restoration, not advertised as working.
- **Host-mapped keypads**: require the matching Razer filter driver, `OpenSynapse.RecoveryHost.exe` and a running app. Legacy capture requires Synapse to be closed and one device of the same model; older driver output also follows Windows input-injection privilege rules.

## [1.7.3] - 2026-11-22

### Added

- **Fullscreen polling**: mice and keyboards can switch to a separate polling rate while a borderless or fullscreen app runs; the write is verified and the normal rate returns when the app exits fullscreen.
- **Synapse EQ import**: load a Synapse EQ curve into the headset equalizer and apply it to the device.
- **Keypad mapping**: Tartarus V2 and V2 Pro use the official key tables, artwork and hotspots; Synapse 2 keypads map through the P2 profile.
- **Macros and shortcuts**: macro wait steps are edited in seconds, and the mapping catalog includes a minimize-all-windows preset.
- **Seiren V2 Pro / V2 X**: microphone volume, mute, high-pass filter and limiter over the 8-byte HID report.
- **Mapping coverage**: keyboard extra keys (macro, media and side keys) and private keys now use their real names; Huntsman V3 Pro 8KHz media keys, Viper V4 Pro artwork, keypad D-pad/thumb rows, and the Tartarus Pro and Tartarus wheel layouts are drawn from the official assets.
- **Combined shortcuts**: mappings can send modifier combinations and Windows shortcut presets; Win+Tab uses the native shortcut, and shortcut sequences play as software input instead of leaving a modifier stuck.
- **Lighting Studio**: class-0x10 Chroma devices (mice, stands and docks) can be driven from the canvas; every lit RazerHid device exposes brightness; added Kraken V4 Pro and Kitty V3 Pro lighting, Kraken V4 Chroma brightness, and the remaining Kraken and Hammerhead gaps.
- **Display-off lighting**: the optional “turn off peripheral lighting while the display is off” setting covers RazerHid, Chroma and headset paths, and restores the saved lighting when the display returns.
- **Device cards**: accessory body pages, active onboard-profile reset, serial copy, and a firmware updater check and launch entry.
- **App profiles**: per-device application binding and a customizable overview; the home-layout entry moved into Settings.
- **Macros**: record actions inside OpenSynapse, bind private device keys from the macro page, and let one macro own multiple device triggers.
- **Taskbar and tray**: vertical and secondary taskbar support, a performance panel in the tray, and a continuous-macro notification toggle.
- **THX and firmware**: THX APO and V3 preset packages resolve from the product manifest; Blade 18 2025, BlackShark V3 console headsets and per-model repair packages are admitted.
- **Languages**: Japanese, Korean, German, French, Russian and Traditional Chinese were added.
- **Headset**: spatial audio switches immediately instead of waiting for the page to reload.

### Improvements

- Inactive pages, Studio resources and card art are released or decoded at display size; the THX helper idles out, lowering background memory and CPU.
- HID writes are serialized per device, retry busy replies, and bound feature-report calls on wedged endpoints; one optional card can no longer fail a whole device read.
- Mapping and macro triggers survive rescans, sleep, page teardown and re-saving; turbo stops on the physical release and no longer sticks.
- Driver installation verifies the filter INF, handles DPInst 259 and reboot-pending states, and distinguishes a dead package from a network failure.
- The taskbar strip holds through device rescans, Explorer and display changes and fullscreen transitions; Lite mode follows its own toggle.
- The autostart choice survives MSI upgrades, and the launch overlay no longer exposes scanning text to accessibility.

### Fixed

- **Command dial**: reads and writes the active onboard profile instead of a fixed profile 1; rotation is no longer emitted as a mapping key, so the dial no longer claims the F/G rows.
- **OBM keyboards**: mappings are addressed by the firmware key id, so edits land on the row the device reports.
- **Mapping and shortcuts**: BlackWidow V4 75% reads all 81 keys through the 0x9E table and writes through the key table; hotspots and names follow the firmware key id; Basilisk V3 X boss key; Razer's 10-byte single-assignment payload; Win modifier and keyboard shortcut combinations; Win+Tab and per-key macros no longer interfere.
- **Macros and turbo**: explicit down steps no longer re-enable auto release; turbo repeats on an absolute clock; driver mode is armed before the first key; each side key keeps its own trigger and a shared private key keeps its macro trigger.
- **Blade state and brightness**: game mode reads across middleware models; the touchpad indicator is verified against the EC and reasserted; keyboard brightness uses the live readout, and the 597/710-chroma families no longer scale the raw 0–255 value twice, which made 39% the maximum; the lighting path is held through boot; selecting the same CPU/GPU Boost level re-applies it so the EC budget changes; 029F, 0233, 023A, 0240, 0245, 0255, 02E0 and 02E1 declare their Logo power/mode/effect reports.
- **Dual-dongle receivers**: keyboards paired to a 00AB receiver are discovered, each device gets its own transaction bank, and the receiver no longer lists itself as a paired device.
- **Lighting writes**: Kraken V4 writes through the headset's hid.write path; class-0x10 devices write the selected profile and region; devices that cannot read back still receive lighting; the authored LED map survives a same-product import in Lighting Studio.
- **Cold boot**: saved lighting is restored per endpoint, including a dock-linked mouse that enumerates later, and a failed write is retried on the next device refresh.
- **Device refresh**: an invalid device-mode reply no longer aborts the whole Razer HID refresh, so the device list and Blade telemetry still load; the Devices and Diagnostics refresh buttons no longer crash on a failed probe.
- **DPI**: the mouse page shows the device's current DPI on first open instead of stale defaults.
- **THX manual EQ**: applies through the custom preset; leftover service registrations are repaired; service health is read from the image path.
- **Taskbar layout**: the status strip stays clear of a left-aligned Start button.
- Lighting Studio replays the last applied effect on startup and keeps it through automatic profile applies, page eviction and device takeovers; it hands the devices back when another Chroma source takes over.
- Blade: matrix frames are paced and drained so fan replies are not consumed; 60 fps matrix output is restored; fan floors follow the model; custom power levels survive mode and fan writes; HyperBoost requires verified power and pad readiness; GPU mode appears on 028C and hasGPUmode models; the Fn marker and touchpad indicator recover; Blade 18 2025 exposes the native display switch.
- Mapping: Basilisk V3 Pro writes through protocol-25 driver mode; Mouse Dock Pro paired mice expose their full command set; Viper side buttons, DPI stages and OBM data, Tartarus Pro key tables, Huntsman V3 Pro extra keys and 0098 anchors are read correctly; firmware rejecting device mode no longer blanks the page.
- Headsets: Barracuda X Chroma EQ, lighting, presets and dongle direction; Barracuda V2 X battery; Hammerhead V3 Chroma protocol40 and feature collection; Kraken V3 HyperSense 62-byte channel; Kitty V3 Pro wireless direction; Leviathan effect writes retry while busy.
- THX: no installer loop when native init fails; stopped services wake before install; newer presets are not downgraded; exit 3 means installed; reboot-pending and per-model packages are handled; the panel stays when a write is refused.
- Onboard profiles: the active profile is followed and verified, short id replies are accepted, names are read from the device, id 0 is never cached, and the selector stays on the active slot.
- Taskbar: the strip returns after Show Desktop, stays above the taskbar content bridge, hides only for real fullscreen, accepts a top taskbar, and draws its battery text with the real semibold face.
- App: stopped the .NET 10 COM wrapper registry from growing, guarded device handlers during page teardown, kept a page alive while its cache entry is created, and stopped foreground changes from rescanning every device.
- CPU and sensors: the AMD wall reads through SMU when the Razer path has no PPT; Intel temperatures fall back to the core therm status.
- Devices: the mouse low-power threshold covers the full range; Orochi V2 battery chemistry is exposed; THX installer failures are described; the onboard profile selector follows the active profile.

## [1.7.2] - 2026-11-15

### Added

- **Lite mode** keeps only the peripheral pages, skips Blade, performance and Lighting Studio features, and marks the title bar with a Lite badge.
- **Smart tracking and sensor rotation for mice**: adaptive or adjustable lift-off, independent lift-off/landing distances and rotation calibration; a failed probe no longer hides the card for known models.
- **Mapping and macros**: special keys, Viper private keys and keyboard keys can all bind software macros; HyperShift gates their triggers; the key page owns execution settings and the macro trigger card moved into the left inspector; changing a key action clears its old macro trigger.
- **Blade**: Fn row primary switch and live Fn profile (including 023A and 02C6), logo effects decoded from the Synapse bundle (including 02B6 and 029D), a redrawn fixed-fan slider with Synapse fan icons, and batched matrix frame writes for lower lighting latency.
- **Kraken V4 lighting**: completed the Billie T2 Starlight, Fire, AudioMeter and Wheel effects; the V4 static frame now follows the device ring size.
- **Mako X lighting** (Synapse parity): the strip now behaves like Synapse 4 on the same unit - effects crossfade over 1.5 s, Static/Breathing/Spectrum/Starlight/Fire/Audio Meter are rendered as per-LED frames with the same palettes and durations, rotation replays the measured 25-frame cycle, and the audio meter colours the whole strip green-yellow-red by level and goes dark in silence. The quick-effect list and its wording now follow Synapse (no Wave, no screen-sampled Ambient on the device page; Static/Breathing/Starlight/Fire read as "... effect", Audio Meter as "audio meter", Wheel as "rotation").
- **Mako X firmware and controls**: EQ presets and the 10-band curve, the six firmware lighting effects (Off, Static, Breathing, Spectrum, Wave and the per-LED CustomFrame channel), Chroma SDK frames and auto-sleep; the 65-byte Jolie frame and 64-byte feature report are handled separately.
- **Protocol-25 headsets**: EQ, microphone, input source and ANC now follow the Synapse bundles; MXIC headsets use Synapse's HID write and input-report path.
- **Lighting Studio**: gradient, ripple, tidal and radiate effects, native 25 fps device output, and faster zoom, canvas rebuild and mask caching.
- **Diagnostics**: crash reports, a log bundle export, and reports stamped with date and app version.
- **Install and update**: startup updates ask first; MSI installs update through the machine service without UAC; per-device driver installs also run through the service.
- **Onboard profiles** read the device's real id list and create the first free id; delete and reset ask for confirmation, and the active profile cannot be deleted.
- **Huntsman V3 Pro TKL / Mini / 8KHz**: analog keys are back, with TKL, Mini and full-size layouts, drawn on the same SVG as the mapping page.
- **Pair a new device**: the devices page can scan and bind a new device to a multi-device receiver, backed by the official dual-dongle compatibility table that filters candidates for the current receiver.
- **Blade software matrix lighting**: 15 Blades from 2019-2023 gain software matrix effects (Static, Spectrum, Wave and others); a rejected matrix write falls back to the existing firmware effects.
- **Headset wireless state and powered-off hiding**: the BlackShark V2 Pro (0555) reads its wireless link and hides its card when powered off; the Barracuda 2.4 GHz card hides when the link drops. Added the Barracuda V2 X and Kraken Kitty V2.
- **More battery sources in the tray**: headset, standalone keyboard and BLE peripheral battery now feed the tray menu and taskbar strip; the menu lists all of them and the strip still shows only the lowest.
- **Analog-key tooltips**: hovering any analog key shows that key's own actuation and Rapid Trigger sensitivity without selecting it first.
- **MXIC headsets**: added a do-not-disturb switch.
- **Game mode**: RazerHid devices that support the command gain a game-mode switch on their device card.
- **Macro playback**: the editor now chooses how a macro runs, once per press or repeat while the trigger is held; the choice applies to software macros on keys and on the primary mouse buttons.
- **Blade fan curve**: the curve window draws live fan RPM and CPU/GPU temperature, and point limits follow the model and the current performance mode; every fixed-fan Blade now offers the curve.
- **HyperPolling receivers**: the mouse paired to a HyperPolling dongle is discovered as its own device.
- **Performance overlay**: added an always-on-top switch, on by default; turn it off for borderless games that lose DirectFlip.
- **Shutdown lighting**: optional “Turn off peripheral lighting on shutdown” sends Off to RazerHid lighting devices and the Mako X audio-card lighting path before Windows shuts down or signs out, and restores the saved lighting after the next launch.

### Improvements

- Pages are built on first navigation, shortening startup.
- The first device scan now shows “Scanning devices...” instead of appearing stuck.
- Device cards are one compact line; four stay open before the list collapses, and a wired/wireless pair shares one card.
- NVIDIA telemetry reads through NVML instead of launching `nvidia-smi`, and GPU memory matches what `nvidia-smi` reports.
- Chroma SDK client discovery now follows the official SDK registration instead of scanning every process, removing the broker's idle CPU load.

### Fixed

- Ambient Awareness now works on desktops and clamshell laptops: when Windows reports no internal panel the capture follows the primary monitor, and when Graphics Capture is denied (`E_ACCESSDENIED`) it falls back to a 25 fps desktop copy. The copy leaves out layered windows so the screen cursor no longer flickers while the effect runs.
- Mako X Starlight, Fire and Audio Meter no longer blank the light strip: the Joliet firmware answers status `0x05` for every effect id outside `0`/`1`/`2`/`3`/`4`/`8` and leaves the LEDs dark, so those effects are now streamed as per-LED frames instead of unsupported ids.
- Mako X no longer reports a failed state query while a frame effect is running: every service opens its own HID handle, so feature-report writes and reads for the same device now share one gate instead of overwriting each other's replies.
- Mako X restores frame-rendered effects (including rotation) on launch and profile replay; the frame pump is not persistent, so it is started again from the saved effect instead of leaving the strip dark until Apply.
- Mako X frame effects keep animating through a transient HID failure instead of freezing on the first missed frame; the pump retries and only stops after repeated failures.
- Mako X keeps the startup probe view model alive until the device page takes it over; disposing that temporary probe stopped the frame pump after the first frame, which made rotation light up but stay frozen until the page was opened.
- Shutdown lighting now covers Mako X, whose Chroma channel lives on the audio HID collection rather than the RazerHid catalogue.
- BlackShark V2 Pro (0555) no longer stalls on “reading”: timed-out HID control requests are actually cancelled instead of piling up in the driver queue; USB-only headsets stay visible before HID is ready.
- Kiyo, sensor rotation, smart tracking and software-lighting cleanup no longer raise `PropertyChanged` on the thread pool, fixing the `0x8001010E` settings-page failure.
- Partial reads are informational instead of a whole-device error (Leviathan V2 X, Mako X and others), and the bass control is a slider.
- BlackShark V3 is no longer mislabelled as V2 Pro; missing headset identities were filled in.
- Razer driver setup now matches device, catalog key and installer PID, binds the staged INF by hardware ID, verifies the filter is really attached, treats 3010/1641 as success, stops rejecting republished packages by size, reinstalls the common driver during repair, and installs the DKM lower filter that carries Blade Fn input.
- The taskbar status strip returns after Show Desktop and passes clicks through to the taskbar.
- The taskbar strip keeps a headset, BlackShark or standalone keyboard battery when the tray read misses; it now falls back to the value the device page already read.
- The tray menu no longer leaves a black strip below the battery rows after the display-off item was removed.
- The launch overlay waits for the first device scan, so the device list is no longer empty during startup.
- CPU temperature now reads on AMD Ryzen as well as Intel through PawnIO, and low ACPI idle temperatures are no longer discarded.
- THX service, native DLL and startup now complete in one click.
- Fixed Blade logo effect ids, 02B6/029D reads, stale Fn state, control state and ChromaBroker startup.
- Fixed several mouse/keyboard button ids (009C DPI keys, Keypad, Basilisk Ultimate DKM, legacy mouse private keys) and mapping-page refreshes.
- Fixed the missing GPU level, CPU/GPU Boost and max-fan controls after switching to Custom performance mode; sensor rotation, analog-key layout and THX install visibility now refresh with state changes.
- The Blade 16 (2023) `029F` fixed-fan slider and fan curve reach its own 2000 RPM floor in every performance mode; every other Blade keeps the per-mode minimum its firmware publishes.
- Fixed update routing for non-MSI installs, MSI update permissions and same-version beta MSI upgrades.
- Fixed macro editor rename labels, playback controls and import status text.
- Fixed the mouse-record offsets in driver-level macros: relative movement, absolute coordinates and vertical scrolling no longer land in the wrong fields.
- The MSI now closes a running OpenSynapse before replacing files, so an overwrite install cannot leave old DLLs behind; update-task failures surface the real error.
- Fixed the keyboard Keypad mapping table, the wireless RazerHid keyboard transaction bank, and the DeathAdder V4 receiver indicator readout.
- THX enhancements stay available when the native export is missing or a read fails instead of disappearing.
- Device cards reuse the Lighting Studio product artwork.
- Keyboard lighting is saved to the app profile and restored on the next launch.
- Multiple connected Razer gamepads are all listed, and the previously selected one stays selected.
- Blade lighting remembers the colour chosen for each effect, so switching back no longer resets it.
- The Blade microphone mute light is seeded at startup and re-read after a missed notification, so F1 mute matches the real state.
- Macro steps can be moved or deleted after saving, and a recorded tap shows its release instead of only the press.
- Hold and hold-repeat macros on Razer filter mice no longer stop after the first 100 ms physical-state check; the trigger's release event ends them.
- Key bindings: bare modifier keys are written in the byte form each keyboard family expects, so Left Shift no longer fires a four-modifier chord; rows already rewritten by an earlier beta are repaired, and the full keyboard key table is read instead of stopping short.
- Onboard profiles: create and delete wait for the firmware to commit, the device's active profile is followed, id 0 is never cached, and a keyboard that rejects reset now points to create-and-delete.
- Blade Wave follows the device's LED axis, so left and right are no longer reversed on 2023 models.
- A sleeping wireless mouse is reported as a link state instead of a run of read failures.
- Analog keys verify their writes and only send changed settings; the dead zone shows 0.3 / 0.5 / 0.8 mm, and the report-mode control is hidden.
- Lighting Studio downloads and flattens multi-part SVG art, keeps static effects running on idle devices, and gives id-less media keys a selectable cell.
- Sidetone and ANC now cover more headset families; KrakenBase frames use the declared report length and stay out of the ANC path.
- Game mode uses the standard Game LED command, so the state persists on keyboards that store it.
- The driver check only judges the interfaces the package covers, so an installed receiver no longer prompts for a driver; downloaded driver packages must carry a Razer publisher signature.
- The MSI upgrade fails with the real reason instead of leaving a half-installed app when the running process cannot be closed.
- ProgramData service caches now use a SYSTEM/Administrators-only ACL, so a standard user cannot plant a junction that the service follows.

## [1.7.1] - 2026-11-09

### Fixed

- Blade diagnostics now list only the capabilities the connected model actually declares. Blade 15 (2019) Advanced (023A) no longer shows unsupported Boost, charge-limit, performance-mode and adapter rows, and a device that answers “does not support this command” is treated as unsupported instead of a failed read.
- Diagnostics no longer expose internal backend identifiers such as `HeadsetAudio`, `AudioAWKittyBLE` and `Keyboard`; accessory rows use the same localized device labels as the rest of the app.
- The onboarding guide is wider and better spaced, points at the device card the next step actually opens, and highlights the polling/DPI controls instead of the device-information card.
- Lighting effect names no longer append `Firmware` or `Software frames`; the separate render-mode selector carries that choice. The Chinese label now reads `软件渲染` instead of `软件帧泵`.

## [1.7.0] - 2026-11-08

### Added

- Chroma now covers every channel in Razer's own Chroma device manifest (327 PIDs). The REST API accepts effects on `/keyboard`, `/mouse`, `/headset`, `/mousepad`, `/keypad` and `/chromalink`, and a session may declare any of those channels instead of requiring `keyboard`.
- The Chroma SDK shim now routes ChromaLink and Keypad effects. Every connected light joins the channel Razer assigns to its PID: matrix devices receive the resized frame; single-zone devices, Aether lamps, docks, stands and ARGB controllers receive the frame's average colour; Kraken headsets receive a static colour.
- Keyboards driven only by the protocol-25 page (Pro Type, Pro Type Ultra, Pikachu, Cynosapro, BlackWidow X Tenkeyless, Huntsman Essential, Tartarus V2 Pro) now accept Chroma frames through their whole-device effect channel.
- The router snapshots each whole-device target before the first Chroma frame and restores its previous effect, colour and brightness when the session ends.
- Older mice, headsets and audio devices in the Chroma manifest now fall back to the class 0x10 whole-device static path whenever their 91-byte control interface is present, instead of requiring a hand-maintained allowlist.
- The Chroma SDK broker now reads the official Chroma SDK 4.x shared-memory protocol and is started by `OpenSynapseService`; the retired self-developed shim is archived and no longer starts with the app.
- The mapping page now covers every HID/BLE device: device art, button hotspots, software macros and onboard macros share one Macro action, with keyboard key tables, Naga side buttons, Snap Tap, analog keys and scroll-wheel modes.
- Driver-level macros are complete: the official Razer filter driver and RzCommon can be installed, and mouse and keyboard macros use the same driver injection path as Synapse; missing drivers are shown on the device page.
- Settings can download and install Razer's official `RzChromaSDK64.dll` without a browser or a separate Chroma SDK install.
- DeathAdder V4 Pro now uses its class 0x03 onboard profile dialect, fixing profile reads; BlackWidow V4 Pro wrist-rest lighting and Blade 2019-2023 logo controls are also covered.
- The taskbar status strip and performance overlay were reworked: the strip shows only peripheral battery on a transparent background and disappears while the taskbar is hidden or covered; the overlay has compact and detailed cards, and borderless games no longer inherit a topmost window.
- Kraken V4 wired lighting now keeps its HID session open, so changing colours does not require a second click.
- The project is licensed under AGPL-3.0-only, and the uninstaller can optionally remove local settings.

### Fixed

- Fixed onboard profile rejection, mappings that saved but did not work, Naga side-button software macros, unpaired Hue bridges appearing in the list, a flickering taskbar battery readout, and the performance page jumping back to the top.
- Fixed capability counts, keyboard and headset battery scaling, discrete-GPU fault states, and restoration of the previous lighting effect after a Chroma session.
- The uninstaller now removes the desktop and Start-menu shortcuts instead of leaving them behind.
- Blade Studio now uses the official per-model LED layout and frame cadence. Blade 16 2024 (7 x 15), Blade 18 2025 (8 x 18 logical / 7 x 19 device), the 2026 Blades and older 2019-2023 Blades no longer apply the wrong matrix, and static effects stay applied after the first frame.

## [1.6.0] - 2026-10-26

OpenSynapse now goes beyond recognizing devices: it controls them.

### What this release is about

- **All 119 Synapse middleware products are implemented.** We reverse-engineered the HID commands each product actually calls from Razer's own product bundles and grouped them into 33 command profiles. Devices that the OpenRazer catalogue never covered can now use their middleware protocol. Every one of the 278 products with a middleware bundle has a page, and the OpenRazer catalogue is pinned to upstream `477f4d6` with 259 entries.
- **Device pages grew from 5 categories to 9.** Keyboard, headset (including microphones), Chroma lighting and BLE device pages are new, and Philips Hue has its own lighting page. The device table lists 268 models: 112 mice, 72 keyboards, 48 laptops, 16 accessories, 8 mouse mats and 1 monitor.
- **Audio controls cover 34 devices.** Eighteen protocol 25 gaming headsets (Nari, Kraken V3/V4, Barracuda, BlackShark V2 Pro, USB audio controllers and others) get EQ presets and 8/10-band curves, bass, microphone mute and volume, input selection, AI noise suppression and ANC. Another 11 Kraken, Leviathan and Nommo devices and 5 Seiren microphones (V2 Pro, V2 X and V3 Mini) are covered too.
- **Lighting now covers 38 devices that previously had no page.** Viper V4, Basilisk V4, DeathAdder V4 and Naga V3 mice, the Key Light and Aether lamp families, Thunderbolt 5 Dock, Core X V2 and monitor stands all get effects, brightness and colour with readback verification.
- **The keyboard page adds 39 devices.** That includes 16 keyboards with only the class `0x0F` lighting channel (Turret, BlackWidow X, Huntsman Essential, V4 Low-profile, Reclusa, Tartarus V2 Pro and others), 12 new device pages and 11 protocol 25 keyboard pages. Firmware, serial number, battery, game mode and polling rate up to 8000 Hz are probed per device; unsupported commands hide themselves instead of leaving empty controls.
- **Onboard macros are readable and writable.** The `Set/Get Single Button Assignment` commands (class `0x02`, `0x0C`/`0x8C`) expose the button list and current assignments. A normal or HyperShift layer button can be remapped to another mouse button, a keyboard key with Ctrl/Shift/Alt/Win, a DPI action, profile navigation, a media key, a power key, double click, a scroll-wheel mode, a Razer key, a Windows shortcut or HyperShift, with readback verification.
- **The macro editor reads Synapse macros.** Synapse 3 and Synapse 4 XML exports import directly; the root `<Version>` selects the format. All 13 real export files passed.
- **The Chroma ARGB controller (`0F1F`) is per-LED addressable.** Pick a port and LED count, then paint cells directly; fill or clear a strip and apply it. Frames use the 320-byte channel exposed by Razer's filter driver and switch the controller into custom-frame mode first. The hardware is 6 ports x 80 LEDs; the 105-LED frame limit is only wire headroom.
- **Philips Hue is fully supported.** Enter the bridge address, press the bridge's link button and pair. Lights can then be switched, dimmed and coloured (sRGB to CIE xy, written to `color.xy`). Every write is read back and restored if the bridge rejects it; the bridge's self-signed certificate is trusted only for the address you entered.
- **BLE devices have a page.** Bluetooth-only Razer mice such as the Viper V4 Pro now appear in the device list with firmware, serial number, battery, charging state, polling rate and DPI, and accept polling-rate and DPI writes over the middleware's GATT protocol 30.
- **THX controls now cover every V3 and V4 model.** Spatial audio, presets, 10-band EQ, volume levelling and voice clarity are exposed, with sidetone on V3. Model-specific native DLLs are checked before download, and V4 offers GameProfiles and Patcher entries. The BlackShark V2 Pro (2020 and 2023) audio page also gains a THX status card that checks the service and control component and offers Razer's official installer when either is missing.
- **Integrated-graphics-only mode is a real display switch.** A machine-wide MSI install registers a protected GPU service, asks for administrator permission once during installation and then switches without UAC; per-user and portable installs still fall back to one UAC prompt per change. The machine-wide install migrates an older per-user install, keeps settings and updates the startup entry. User data now lives in `%LOCALAPPDATA%\A1mAssist\OpenSynapse`, outside the directories removed by MSI upgrades.
- **HyperBoost no longer requires a Razer cooling pad.** On supported models (Blade 14 2023 and Blade 16 2023/2024/2025) it is selectable with a verified full-power adapter. Choosing it without a pad shows a disclaimer first and leaves third-party cooling to the user; battery, low-power adapters and an unreadable adapter wattage refuse it. With the pad attached, HyperBoost takes the pad away from its own curve and drives Razer's eight-step temperature table; unplugging the pad rolls the mode back to the previous one.
- **Blade 14 (2022) is now a fully supported device.** It exposes the performance modes Synapse lists (Balanced, Silent, Custom and Performance), a fixed fan target of 3500-5000 RPM that only acts in Custom mode, the CPU Boost level and firmware-rendered keyboard lighting.
- **Kraken V4 gets wired lighting.** It is no longer matched as a BlackShark, and its effect and brightness writes are applied and verified.
- **HID command scans now work on mice.** The sweep only sends device-to-host reads, so the old mouse guard protected nothing; a wireless mouse now gets its 2.4 GHz command space probed too.
- **Seiren Emote is a real product now, not an unnamed PID.** `0F1B` is the Razer Seiren Emote microphone (it shares the Camyt3 middleware bundle with `0524`). It has an audio page with 10-band EQ and microphone volume under the microphone category, plus an 8x8 LED emote matrix card over class `0x10` commands `10:03` and `10:05`.
- **The minimum window width drops from 1080 to 700 logical pixels.** Small windows are usable again; page content keeps a 640-pixel floor plus the 48-pixel navigation pane.

### Added

- The Blade 14 (2022) is now a supported device: it exposes the performance modes Synapse lists (Balanced, Silent, Custom and Performance), a fixed fan target of 3500-5000 RPM that only acts in Custom mode, the CPU Boost level, and firmware-rendered keyboard lighting.
- The macro editor can import the XML macros Synapse 3 and Synapse 4 export.
- The Kraken V4 headset now gets wired lighting: it is no longer matched as a BlackShark, and the lighting effect and brightness are written and verified.
- Mice can now run the HID command scan. The sweep only sends device-to-host reads since the write half was removed, so the old mouse guard protected nothing; a wireless mouse now gets its 2.4 GHz command space probed too.
- HyperBoost no longer requires the Razer Laptop Cooling Pad. On models that support it (Blade 14 2023, Blade 16 2023/2024/2025) it is selectable from the performance-mode list whenever the adapter wattage was read and matches the full-power unit. Selecting it without a pad shows a disclaimer first and leaves third-party cooling to the user; battery, a lower-wattage adapter or a failed wattage read refuse it. With the pad attached, HyperBoost drives the pad from the bundle's eight-step temperature/hysteresis table and restores the pad's own mode on exit; losing the pad falls back to the previous performance mode unless the pad-less disclaimer was accepted.
- Middleware-derived mice now expose onboard button mapping: read the button list and current assignments over the bundle's `Set/Get Single Button Assignment` commands (class 0x02, 0x0C/0x8C), then remap a button on the normal or HyperShift layer to off, another mouse button, a keyboard key with Ctrl/Shift/Alt/Win, a DPI action, profile navigation, a media key, a power key, double click, a scroll-wheel mode, a Razer key, a Windows shortcut or HyperShift. Every write is verified by reading it back, and the card stays hidden when the device refuses the command.
- When the 0F1F ARGB controller is missing Razer's filter driver, the lighting page now offers Razer's driver download instead of only showing an error.
- The BlackShark V2 Pro (2020 and 2023) audio page now shows THX status: it checks the THX service (VSSrv) and the control component, installs the official THX package silently when the service is missing, and downloads plus verifies the control component when only that is missing. The package is THX-only; Synapse is not installed.
- THX headset controls now cover V3 and V4 models: spatial audio, presets, 10-band EQ, volume leveling, voice clarity, and sidetone on V3. The app downloads and verifies the model-specific native DLL and offers V4 GameProfiles / Patcher entries. Not hardware-verified.
- Added per-LED control for the Chroma Addressable RGB Controller (0F1F): pick a port and LED count on the lighting page, click cells to paint, then fill, clear or apply the whole strip. The app switches the controller to custom-frame mode first and remembers the LED count per port. Frames hold up to 105 LEDs; the UI follows the device's real 6 ports x 80 LEDs.
- After pairing, the Hue card shows the bridge name, model and software version so it is clear which bridge is connected.
- The lighting page now shows device identity: serial number and firmware version for devices that answer, hidden without an error when they do not.
- The lighting page now shows battery for devices that have one: wireless mice display their percentage and charging state under the name, while lamps and docks hide the line because the probe fails silently.
- Added Philips Hue support. Enter the bridge address in Settings, press the link button on the bridge, then choose Pair to list lights and control on/off and brightness. Every write is read back and the previous state is restored when the bridge keeps a different value; the bridge certificate is trusted only for the address you entered.
- Philips Hue also sets colour: pick a light, choose a colour, and the app converts sRGB to CIE 1931 xy and writes color.xy, with the same read-back check.
- Added a BLE device page: Razer mice that only speak Bluetooth (such as the Viper V4 Pro) now appear in the device list with firmware, serial number, battery, charging state, polling rate and DPI, and accept polling-rate and DPI writes. Every write is read back, and the previous value is restored when the device does not take it. The channel is the middleware's GATT protocol 30.
- The lighting page no longer stops at a single device: every attached Aether lamp, mouse or accessory gets its own row, several HID interfaces of one device collapse into one row, and the previous selection survives a refresh.
- The keyboard page now drives the class 0x0F lighting channel used by 16 keyboards that have no class 0x10 support (Turret, BlackWidow X, Huntsman Essential, V3 X, V3 Pro series, BlackWidow V4 Low-profile, Reclusa, Tartarus V2 Pro and others): off/static/breathing/spectrum with one or two colours. The channel has no brightness command, so the brightness controls hide themselves; writes are read back when the firmware answers 0F:130 and applied without a readback otherwise, matching the middleware.
- The previously unnamed 0F1B is the Razer Seiren Emote microphone (it shares the Camyt3 middleware bundle with 0524). It now has an audio page with the 10-band EQ and microphone volume, filed under the microphone category.
- The Seiren Emote LED matrix now has a lighting card: effect (off/static/breathing/spectrum), brightness and primary/secondary colours over the class 0x10 10:03 and 10:05 commands, with read-before-write, readback verification and restore on failure. Other audio devices do not answer these commands, so the card stays hidden.
- Two edge cases are now covered: Razer Marci (audio) on the audio page and the Razer Wireless Control Pod on the lighting page. Of the 119 devices with identifiable middleware commands, 118 now have a page; only Philips Hue (a network bridge, not HID) is left.
- The keyboard page now covers 12 more models: BlackWidow X, V4 Pro 75%, V4 Low-profile (including TKL), Huntsman Essential, V3 X and V3 Pro Low-profile, Reclusa Mini and Reclusa X Mini, Pro Type Ergo, Tartarus V2 Pro and the Turret keyboard. Features the device answers (firmware, serial, game mode, polling rate, battery) appear automatically; the rest stay hidden.
- The audio page now covers 5 more devices: Seiren V2 Pro, V2 X and V3 Mini microphones, the Leviathan V2 Pro speaker, and the Kraken V4 X headset, plus a new microphone device category.
- Added a shared lighting page for 38 devices that had no page: Viper V4 / Basilisk V4 / DeathAdder V4 / Naga V3 mice, the Key Light and Aether lamp family, Chroma ARGB controllers, and accessories such as Thunderbolt 5 Dock, Core X V2 and monitor stands. It offers effect (off/static/breathing/spectrum), brightness and colour, verified by reading the value back, and skips anything already owned by the OpenRazer catalogue, audio page, keyboard page or the 320-byte ARGB channel.
- Added a lighting card to the keyboard page: effect (off/static/breathing/spectrum), brightness, and one or two colors, each verified by reading the value back. The underlying class 0x10 Chroma commands (effect and brightness) are also used by 51 mice, lamps, ARGB controllers, and docks, so later pages can reuse them directly.
- The audio page now covers 11 more devices that use the same protocol 25 audio commands: Kraken BT (Sanrio / Kitty), Kraken X USB, Kraken V3 X, Kraken Kitty V2 (including BT Quartz), plus Leviathan V2 and Nommo V2 / V2 Pro / V2 X. Speakers are labelled as speakers, and models without ANC hide the noise-cancelling card.
- Added a device page for 11 keyboards the OpenRazer catalogue does not cover (Huntsman V3 series, Pro Type series, BlackWidow V4 75% Xbox edition): firmware, serial number, battery and charging, game mode, and polling rate up to 8000 Hz. Each item probes the device first, and unsupported commands are hidden instead of leaving an empty control.
- Added an audio page for the 18 protocol 25 gaming headsets (Nari, Kraken V3/V4, Barracuda, BlackShark V2 Pro, USB audio controllers): firmware, battery, charging state, EQ presets and 8/10-band curves, bass, microphone mute and volume, audio source, AI noise suppression, and ANC. Every write reads the current value first, verifies the readback, and restores the previous value when the device does not accept the change.
- Added an integrated-graphics-only display switch. The machine-wide MSI install registers a protected GPU service, asks for administrator permission once during installation, and then switches without UAC; per-user and portable installs still fall back to a UAC prompt per change. The machine-wide install migrates an older per-user install, preserving settings and updating its startup entry. User data now lives in `%LOCALAPPDATA%\A1mAssist\OpenSynapse`, outside the directories removed by MSI upgrades.

### Fixed

- Fixed a failing discrete GPU driver being reported as "the discrete GPU is enabled". The switch only looked for problem code 22, which is a device someone turned off, so a driver that failed to start (code 43) counted as healthy and the switch tried to disable an adapter that was already broken. The adapter state is now one of healthy, disabled or faulted; a fault shows its error code, the switch is disabled, and a "Restart GPU device" button restarts the device through the machine-wide service without a UAC prompt, falling back to one administrator request on a per-user install.
- Fixed the discrete GPU not coming back after the integrated-only switch is turned off. The state comparison was inverted: an adapter that was already disabled matched the request to enable it, so the change returned success without running it and the UI claimed the GPU was back while the device stayed disabled.
- Audited the 12 models (16 PIDs) that reuse a sibling protocol against the middleware bundle `DeviceInfo`: restored the missing 125/500/1000 Hz polling rates for the Abyssus Lite and removed the Viper V4 Pro from the lighting catalogue because it has no lighting.
- Kraken Tournament Edition, Ultimate and Kitty V2 (0x0520/0x0527/0x0560) used to appear twice — once on the audio page and once on the 37-byte lighting page. They now keep a single card on the audio page with the lighting merged in; the other Kraken models (7.1, 7.1 Chroma, …) keep their lighting page.
- Fixed battery readings for headsets and keyboards: the middleware reports 0–255, now scaled to percent, and the charging flag is read from the first data byte instead of being off by one.
- The window minimum width is now 700 logical pixels instead of 1080, so the app can be resized small again; page content still has a 640-pixel floor plus the 48-pixel navigation pane, and going smaller would require reflowing the pages.
- Fixed the legacy per-user install directory lingering after a machine-wide install. Installer artifacts (`Update.exe`, `packages\`) are now cleaned on every launch instead of only once during installation; user settings, backups, and logs are always kept.
- Fixed the desktop and Start-menu shortcuts disappearing when upgrading from a per-user install to a machine-wide install. Shortcuts still pointing at the old directory are redirected to the new launcher; shortcuts the user deleted are not recreated.
- Fixed the transitional data root being removed too eagerly. The directory is deleted only once every file in it has been migrated; files still pending are kept for the next launch.
- Fixed the GPU-mode switch falling back to a UAC prompt when the service was still waking up. The client retries once when the pipe connection fails, so the common wake-up race no longer reaches UAC.
- Fixed the device list refresh switching the page away from the current device.
- Fixed Chroma adding a card for a device that already has a native page.
- Fixed two mice without lighting showing up on the lighting page: the Viper V3 HyperSpeed page offered a lighting button that could only produce a read-failure card, and the Viper V4 Pro reports `brightness:false` in its own DeviceInfo. Both are out of the lighting catalogue.
- Fixed Hue discovery running in the background all the time. It now runs only while the devices page is visible, reuses its HTTP client, and slows polling on battery power.
- Fixed the missing restart offer after a display-mode (MUX) switch. Writing only stores the firmware value, so the app now offers a restart right away (`shutdown /r /t 5`, without `/f`, so unsaved applications can still prompt).
- Fixed the macro editor trimming the shortcut summary in the playback bar with no way to read it in full (it now carries a tooltip). The properties card is always open, so its chevron and the click-to-collapse handler are gone.

### Improved

- Closed the last two gaps in the middleware bundle list: Razer Cobra (`00A2`, reuse the `00A3` Cobra definition) and the Chroma Wireless ARGB Controller (`0F2E`). All 278 products with a middleware bundle now have a page.
- Removed the System audio card from Settings. Default playback/recording devices, volume and mute stay in Windows Sound settings, and the app no longer maintains the undocumented default-endpoint switch.
- The OpenRazer catalogue is upgraded to upstream `477f4d6`, adding Razer Joro, Cobra HyperSpeed (wired/wireless), Blade 16 (2026), and Blade 18 (2026), for 259 entries in total.
- Added the middleware device protocol reference, listing the HID commands 119 Synapse products actually call from their own middleware, grouped into 33 command profiles. It shows what is implementable for devices the OpenRazer catalogue does not cover.
- The cooling-pad protocol now uses the generic `rzDevice25` thermal layout that 0F43 actually uses: an 8-bit speed byte, a 12-byte fan-information payload, and a 125–2600 RPM range taken from the firmware. The previous implementation applied the 16-bit big-endian layout of the PWM fan controller (0F3C).
- CPU telemetry now reads the HWiNFO shared memory: the clock is `Processor Frequency × % Processor Performance`, the temperature prefers the HWiNFO package sensor, a flat ACPI reading hides itself, and the GPU temperature falls back to HWiNFO when IGCL is empty.
- Added Intel IGCL for the integrated GPU clock and power, without AIDA64 or HWiNFO64.
- OpenRazer diagnostics now log requests before they reach the HID layer and record the expected command, transaction, length and actual response fields on failure. Writes also show the value the device actually holds, distinguishing a successful write from one the device accepts and immediately reverts.
- The telemetry bars animate again and show the session minimum and maximum alongside the current value.
- Added six reverse-engineering documents: the Razer 0F1F filter driver and ARGB channel, the native Razer THX layers, the middleware mouse audit, Philips Hue bridge discovery, BLE protocol 30, and the Leviathan V2X.
- Icon fonts now use the `Segoe Fluent Icons,Segoe MDL2 Assets` fallback chain instead of swapping application resources at runtime, and `Cascadia Mono` and the Chinese UI text fall back to `Consolas` and `Segoe UI`.
- Windows 10 now falls back for Mica, dark title bars and tray corners instead of showing light title bars or a transparent background.
- The window minimum scales with DPI, so the device page is no longer clipped at 200% scaling.
- The tray menu can hide its battery row and remembers the window size.

### Notes

OpenSynapse v1.6.0 is unsigned and targets Windows 11 x64. The THX V3/V4 headset path is built from the native clients and middleware protocol but was not verified on physical hardware; the app still checks the model-specific DLL and verifies downloads.

## [1.5.5] - 2026-10-23

### Added

- Added a macro page and full-size editor with the Synapse-style macro list, action sequence, trigger binding, recording, once/repeat/continuous playback, and per-step delay and hold settings. The editor includes keyboard and mouse pickers; a captured key or mouse button becomes a complete action.
- Manual macro steps can include a mouse-move path: add, drag, and delete points on the plot, or enter exact X/Y and time values. The existing macro is unchanged until the edit is applied.
- The tray menu now reads battery levels for connected peripherals when opened, shows mouse/keyboard icons, and opens the clicked device page; the computer itself is not listed.
- Fan control is now a three-way picker for automatic, fixed RPM, and manual curve. The RPM editor appears only in fixed mode; the manual curve remains in its own window.
- Added Razer Bluetooth HID discovery and control-interface fallback for `BTHLE`, `BTHENUM`, and GATT HID paths.
- Added baseline device-page admission and CPU performance levels for the Blade 14 (2022) `1532:028C`; maximum fan and the fan curve remain closed.
- Added read-only recognition for the DeathAdder 2000 `1532:005F` and `1532:004D`; controls remain read-only until hardware evidence is available.

### Fixed

- Fixed the entire CPU performance column disappearing in Blade 16 (2025) Custom mode; visibility now follows the model capability contract instead of the last firmware readback.
- Fixed fan fixed-RPM writes, target readback, and the switch into manual mode, including the fixed-RPM gate on the Blade 15 (Mid 2019) `0245`.
- Fixed Bluetooth HID devices failing to resolve a control interface; devices such as the Naga Pro can now enter the discovery flow.
- Fixed the tray battery row icons, click targets, and keyboard/mouse glyphs.
- Fixed macro recording being committed when the editor closed mid-recording, editor clicks entering the macro, localized button content replacing step icons, and the keyboard layout becoming unusable in narrow windows.
- Fixed firmware update links opening an unstable Razer download page or a 401 answer page.
- Fixed macro-page and mouse-picker layout, wheel position, region highlighting, and button separators.

### Improved

- OpenRazer diagnostics now log requests before they reach the HID layer and record the expected command, transaction, length, and actual response fields on failure.
- OpenRazer writes now show the value the device actually holds, distinguishing a successful write from one the device accepts and immediately reverts.
- The macro editor uses a full-size window, so the keyboard, mouse, and properties panels remain usable when the main window is narrow.
- Device query and recovery state in diagnostics now refresh with the device, so recovered errors stop appearing as permanent failures.

This release is unsigned and targets Windows 11 x64. CPU core-voltage offset, GPU clock/memory offset, and HyperBoost are not implemented yet (#6); the manual fan curve remains limited to the admitted Blade 16 (2025); the 1.5.4 fan-speed crash report in #14 is still awaiting the reporter's log, and a reproduction should include `%LOCALAPPDATA%\OpenSynapse\logs\opensynapse.log`. DeathAdder 2000 `005F`/`004D` currently have read-only recognition.

## [1.5.4] - 2026-10-21

### Added

- Blade 16 (2025) fan control now offers automatic, fixed-RPM, and manual-curve modes. The curve editor opens in a separate window with draggable CPU/GPU points, exact temperature and RPM inputs, tier add/remove, and reset-to-default.
- Added Razer BlackShark V3 Pro support (2.4 GHz `1532:101B`, USB `1532:101C`): battery, charging state, sidetone, THX Spatial Audio, ANC, and game/chat balance.
- The CPU and GPU temperature, power, and frequency readings in the system telemetry card now show the lowest and highest values seen while OpenSynapse was running when hovered.
- Fixed fan targets are now admitted for the Blade 15 (Mid 2019) `1532:0245`, with both fan-target channels read back.

### Fixed

- Fixed the target-RPM input appearing while automatic fan mode was selected. The RPM input and Apply button now appear only in fixed mode, while manual curve mode shows only Edit.
- Fixed the panel-mode card appearing on machines without that capability. It now appears only when the SKU hardware configuration explicitly reports a dual-resolution mini-LED panel.
- Fixed polling-rate reads for high-rate OpenRazer mice so the displayed rate no longer lands on the wrong step.
- Fixed missing battery and DPI controls on the DeathAdder V2 X HyperSpeed by using the transaction IDs OpenRazer sends.
- Fixed the DeathAdder V4 Pro not restoring driver mode after its 2.4 GHz link went down.
- An unanswered OpenRazer command no longer disables the whole device, and recovered errors are cleared from diagnostics.
- Fixed BlackShark V3 Pro control-interface selection and saves that could stall; both USB and 2.4 GHz channels are now recognized.
- Fixed an external-display-only laptop being reported as a display error.
- Fixed repeated retries when the Blade Fn filter endpoint is absent.
- Fixed Viper button-mapping selection being lost and added the DPI-cycle action.
- Fixed excessive tray-menu side padding, bottom clipping, and empty space on the right.
- Blade controls without model evidence are now hidden instead of showing switches that cannot work.

### Improved

- The fan-curve chart now includes a temperature X axis, RPM Y axis, ticks, grid, unit labels, and a point marker for every tier.
- The fan-speed and fan-control cards use equal widths again, aligned with the three-column performance, fan, and charge-limit row below.
- OpenRazer now reports the value the device actually holds after a write, with command, expected-response, and actual-response arguments recorded in diagnostics.
- Added a device-adaptation guide and device-support issue template so users can collect evidence and help add new models.

This release is unsigned and targets Windows 11 x64. BlackShark V3 Pro does not yet include EQ, microphone gain, firmware updates, or indicator-LED modes; the manual fan curve is available only on the admitted Blade 16 (2025).

## [1.5.3] - 2026-10-19

### Added

- Added support for the Razer Blade 16 (2023) `1532:029F`: keyboard brightness, firmware-rendered effects (Off, Breathing, Spectrum, Wave), performance modes, Custom CPU/GPU levels with CPU Boost and Max Fan, fixed fan targets from 2000 to 5000 RPM, charge limit, one-time full charge, and Gaming mode.
- Added THX Spatial Audio controls for supported Blade 16 and Blade 14 models: speaker/headphone selection, spatial audio, EQ presets and bands, voice clarity, and speaker volume normalization. The vendor native component is not bundled; if missing, the app offers a verified download from Razer's official server.
- Added panel mode and local dimming cards, hidden when the device does not expose the corresponding capability.

### Fixed

- Fixed the Blade 16 (2023) keyboard lighting reports, which used the brightness query command for writes and omitted the store and region selector, so every brightness write failed.
- Fixed the lighting effect selector picking the wrong effect on the Blade 16 (2023): the selected index is now resolved against the effect list that model actually renders.
- Fixed the Blade 16 (2023) lighting switch, brightness, and saved profiles having no effect, because they were routed through the per-key matrix lighting path that generation does not have. Screen-off and wake now restore its lighting as well.
- Saved lighting profiles on the Blade 16 (2023) no longer store an effect key that the profile reader rejects on the next launch.
- The .chroma import button and the wave direction selector are now hidden on the Blade 16 (2023), which can neither play a .chroma file nor change the wave direction.
- Blade capabilities are now admitted per exact model instead of per successful readback. Blade 16 (2025) `1532:02C6` no longer offers Max Fan, CPU Boost, or the undervolt level.
- Leaving Custom performance mode on a Max Fan model now turns Max Fan off and confirms it first, so a preset change cannot leave the fans pinned at maximum.
- Enabling Max Fan is refused while other Power Mode Control settings are on, because the write replaces the whole shared control byte.
- Fixed the tray menu being too wide on the sides and clipped at the bottom: item spacing now matches AskKey and the window height follows the real content.
- Fixed the tray menu leaving excess space on the right: the width now follows the widest localized label, so Chinese and English both sit flush.
- Fixed the tray menu closing when the pointer left the taskbar. It renders in its own window that never takes focus and closes only on an outside click, Esc, a menu selection, or app exit.

### Improved

- THX controls now live behind an Audio card in the Blade device view and open in a reusable popout window instead of occupying a separate navigation page.
- Blade game mode, startup animation, and one-time full charge are shown as three separate cards. Raw SKU flags are no longer shown in the device UI; the value is used only for capability detection.
- Added the rule that release notes and changelog entries must be written in both Chinese and English.

## [1.5.2] - 2026-10-13

### Fixed

- Fixed device discovery stopping during startup when validating the saved Blade logo mode, restoring OpenRazer device cards and their controls.

## [1.5.1] - 2026-10-09

### Fixed

- Blade keyboard brightness now responds while dragging the slider, including pointer events handled by the slider's internal thumb.
- Pending brightness changes are merged into the latest requested value, and older readback results no longer overwrite newer slider settings.
- Multi-color lighting presets are hidden for single-color effects across Blade, OpenRazer, and Kraken. Compatible dual-color Starlight presets remain available.

## [1.5.0] - 2026-10-08

### Added

- Added built-in color presets and custom three-color palettes for compatible Blade and OpenRazer keyboard lighting effects.
- Blade Wave and Spectrum now offer firmware and software-frame rendering; the saved palette determines which path is restored. OpenRazer keyboards show the choice only where both paths are available for the selected lighting zone.

### Improved

- Added speed controls for supported lighting effects and descriptive labels for the four reactive speed levels.
- Aligned color, speed, direction, and preset controls across Blade and OpenRazer lighting pages. The Blade direction selector now uses the full settings-column width.
- Firmware rendering hides color controls that the device firmware cannot apply.

## [1.4.5] - 2026-10-07

### Fixed

- OpenRazer and Kraken query failures now participate in the global hardware error summary while remaining grouped by device in Diagnostics.
- Audio-reactive lighting now turns the keyboard fully off at the silence floor instead of leaving the leftmost column lit by residual smoothing noise.
- OpenRazer custom lighting validates the requested zone against the device's actual custom-frame endpoint.

### Improved

- OpenRazer Chroma frame output skips unchanged frames and clears stale device state when targets disappear.
- Device discovery is event-driven during normal operation, with refreshes triggered by startup, device changes, resume, power changes, and explicit requests.
- Audio meter attack/release smoothing and ripple fade transitions are less abrupt.
- Power-source wording is consistent between the Chinese and English UI.

## [1.4.4] - 2026-10-06

### Fixed

- Updates now preserve the user's desktop and Start-menu shortcut choices. Existing shortcuts are updated to the new installed version; deleted shortcuts are not recreated.

## [1.4.3] - 2026-10-06

### Fixed

- The introduction walkthrough now highlights the first complete device card, matching the current full-card click interaction.
- Updated the Chinese and English walkthrough copy to describe selecting a device card instead of switching between fixed device types.

## [1.4.2] - 2026-10-06

### Fixed

- Diagnostics now includes OpenRazer devices again, groups errors by device, and keeps the details collapsed until expanded.
- Device diagnostics now show VID/PID alongside the HID collection so devices using the same HID usage and feature length remain distinguishable.

## [1.4.1] - 2026-09-30

### Fixed

- Blade lighting now turns off in one controlled transaction when the display is turned off, without briefly falling back to the firmware's WASD/number-key pattern.
- Blade lighting restores the active effect after display wake while preserving the HID software-mode lifecycle.
- Screen-off uses Windows' native input wake path instead of an application-level wake loop, avoiding delayed or repeated wake behavior.

### Improved

- Removed the startup-launch toggle from the tray context menu.
- Release packaging remains self-contained so the published application can start without a separately installed .NET runtime.

## [1.4.0] - 2026-09-26

### Fixed

- Blade `R`, `T`, `B`, and `P` input now passes ordinary unmapped keys back through the verified Razer filter-driver path instead of synthetic Win32 input, fixing input methods and applications that rejected the previous injection path.
- Preserved press/release pairing across Fn and HyperShift layer changes and released any driver-submitted keys during shutdown to prevent stuck keys.

### Improved

- Added protocol, host, mapping-state, and shutdown regression coverage for the filter-driver keyboard pass-through path.

## [1.3.10] - 2026-09-21

### Fixed

- Blade native lighting keepalive now runs every five seconds, survives transient HID read failures, stops on unsupported commands, and no longer holds the lighting controller lock during HID I/O.

## [1.3.9] - 2026-09-20

### Fixed

- Firmware-native Blade lighting effects now remain active while the display is on by using a low-frequency read-only keepalive that stops on display-off, suspend, effect changes, and application shutdown.

## [1.3.8] - 2026-09-19

### Fixed

- Keyboard lighting and mute indicators now follow display availability and restore the active brightness and effect after wake.

### Improved

- Split the main ViewModel into focused Blade, Viper, telemetry, display, lighting, fan, OpenRazer, refresh, operations, and profile partials without changing the runtime contract.

## [1.3.7] - 2026-09-16

### Fixed

- Keyboard lighting now remains off while the console display is unavailable and restores the active profile when the display returns.
- Velopack restarts now resolve runtime files from the deployed application directory instead of inheriting an unrelated working directory.

### Improved

- Core Audio mute indicators now use Windows endpoint notifications instead of polling every 250 milliseconds.
- System telemetry runs only while the overview is visible and the display is available.
- Background device discovery is event-driven; foreground fallback scans avoid full telemetry and UI rebuilds when the device fingerprint is unchanged.
- Smart fan curves sample only their required CPU or GPU temperatures, with a throttled NVIDIA fallback when native temperature data is unavailable.
- Chroma REST session cleanup sleeps until the actual expiry deadline instead of polling every 100 milliseconds.
- Stable OpenRazer connections retain their existing UI state instead of being recreated during refreshes.

## [1.3.6] - 2026-09-13

### Fixed

- Blade Starlight now sends its complete color-mode, speed, and RGB payload, so single-color and dual-color modes no longer fall back to random colors.

### Improved

- Blade lighting colors now use a compact quick palette with recently used colors and an expandable custom picker.
- The expanded custom color picker can extend beyond the main window instead of being compressed into a scrolling panel.

## [1.3.5] - 2026-09-13

### Fixed

- Blade Audio Meter now renders the power key and M1-M5 as part of the shared rightmost column instead of pulsing them independently.

## [1.3.4] - 2026-09-12

### Added

- Blade native firmware lighting controls now expose Reactive speed and Starlight speed, color mode, and dual-color parameters.

### Fixed

- Native Blade lighting effects are explicitly turned off before application shutdown, including emergency exit cleanup.

### Improved

- Blade lighting parameters use a consistent two-column layout and show localized labels.

## [1.3.3] - 2026-08-30

### Fixed

- Keyboard lighting now turns off before Windows suspends instead of freezing on the last frame.
- Lighting resumes normally after wake, including rebuilding the HID channel and restoring the active profile.
- The app no longer remains unresponsive after a suspend/resume cycle.

### Improved

- Suspend and resume now use the native Windows power notification callback so the timing is aligned with device availability.

## [1.3.2] - 2026-08-30

### Added

- Keyboard lighting turns off automatically when Windows enters sleep or turns off the display.

### Improved

- Suspend is handled through the window power broadcast path before the HID device becomes unavailable.
- The software-lighting frame pump sends a complete black matrix frame before closing its persistent HID session.
- Duplicate suspend notifications are coalesced.
- Lighting runtime resources and the Software Mode lease are released even if suspend shutdown reports an error.

## [1.3.1] - 2026-08-29

### Fixed

- Plugged-in and battery keyboard-lighting and performance settings are edited independently.
- Switching lighting effects no longer carries unrelated effect parameters into the resolved profile.
- Editing the inactive power profile no longer overwrites the hardware-confirmed state.

## [1.3.0] - 2026-08-29

### Improved

- Device discovery backs off while the window is hidden and wakes immediately on device changes.
- Chroma REST status refresh pauses outside the visible Settings page.
- Software lighting adapts between 60 and 30 FPS when HID delivery falls behind.
- Disk capacity sampling is cached for 30 seconds, and NVIDIA detailed telemetry is sampled at most once every five seconds.
