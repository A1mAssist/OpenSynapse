<p align="center">
  <img src="src/OpenSynapse.App/Assets/OpenSynapseLogo.svg" width="112" height="112" alt="OpenSynapse logo">
</p>

<h1 align="center">OpenSynapse</h1>

<p align="center">Control supported Razer hardware on Windows 11 without keeping Razer Synapse open.</p>

<p align="center">
  <a href="https://github.com/A1mAssist/OpenSynapse/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/A1mAssist/OpenSynapse?style=flat-square"></a>
  <a href="LICENSE"><img alt="AGPL-3.0 License" src="https://img.shields.io/badge/license-AGPL--3.0-44D62C?style=flat-square"></a>
  <img alt="Windows 11 x64" src="https://img.shields.io/badge/Windows-11%20x64-0078D4?style=flat-square">
</p>

<p align="center"><a href="README.zh-CN.md">简体中文</a> · English</p>

OpenSynapse reads connected devices first, then exposes only the controls resolved for that exact USB device and HID endpoint. It recognizes 389 device IDs across mice, keyboards, laptops, headsets, speakers, microphones, mouse pads, monitors, accessories, and network lighting.

> Current release `v1.8.3` · Windows 11 x64

**[Code signing policy](CODE_SIGNING_POLICY.md)** — Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org). See the [Privacy policy](PRIVACY.md) for local data and network requests.

See [CHANGELOG.md](CHANGELOG.md) for release history, or read it in [简体中文](CHANGELOG.zh-CN.md).

### Highlights in 1.8.3

- See the active DPI on mice that report only a stage table, switch stages on supported models, and keep the display in sync across button presses, reconnects and profile changes.
- Use software Rapid Trigger and dual-stage input on Huntsman V2 Analog, and assign Joro Fn shortcuts to cycle onboard profiles.
- Control the cooling pad with its physical buttons and add its strip to Lighting Studio. Blade now applies saved manual fan curves on selection and spends less time waiting for Intel XTU.
- Restore THX spatial audio after wake or headset reconnection and improve battery text on compact transparent taskbars.

## What it supports

OpenSynapse is not limited to a small list of models. The current support surface covers **389 recognized device IDs**, grouped by device type: 136 mice, 96 keyboards, 50 laptops, 40 headsets, 8 speakers, 4 microphones, 8 mouse pads, 2 monitors, 44 accessories, and 1 network lighting bridge.

**[Browse the complete device and capability list](docs/SUPPORTED_DEVICES.md)** for model names, USB PIDs, controls, and the exact support boundaries.

### Capability-driven controls

OpenSynapse reads connected devices first, then exposes only the controls resolved for that exact USB device and HID endpoint. Depending on the model, a device page may include device information, battery state, polling rate, DPI and DPI stages, power saving, lighting, matrix output, scroll settings, keyswitch optimization, Fn behavior, or HyperPolling receiver controls.

The list is grouped by device type and includes every recognized PID, so a Device Manager entry can be matched directly. Presence in the list does not mean every control has been physically verified on every model. An unresolved or busy endpoint stays read only until the next scan; OpenSynapse does not guess support from a product name or send a write through an unverified HID collection.

### Controls by capability

- **Device and power:** identity, firmware, serial number, battery, charging, sleep, charge limit, and low-battery behavior when the connected endpoint exposes them.
- **Input and performance:** DPI, DPI stages, polling rate, scroll behavior, key actuation, Fn and key remapping, onboard profiles, and macro storage where the device protocol supports them.
- **Lighting:** per-zone brightness and effects, matrix output, Chroma REST, and the official Chroma DLL broker. Lighting Studio adds an SVG device canvas, per-LED editing, regions, profiles, and effect composition.
- **Thermals and display:** telemetry, performance modes, fan curves, panel and GPU modes, local dimming, and touchpad controls on supported laptops. Integrated-graphics-only mode disables the discrete GPU through Windows PnP; it is not a MUX switch, and external displays may stop working until the GPU is re-enabled.
- **Audio:** EQ, microphone volume, sidetone, ANC, THX, and game/chat balance when the installed audio stack exposes them.

Controls are resolved from the connected PID and HID endpoint. A control that is absent from the current endpoint is not guessed from the product name.

### Chroma REST

See [Chroma-supported devices](docs/CHROMA_SUPPORTED_DEVICES.zh-CN.md) for the current device and transport matrix.

Compatible games and integrations can send static, `CUSTOM`, `CUSTOM_KEY`, and `CUSTOM2` frames to `127.0.0.1:54235` for keyboard, mouse, headset, mousepad, keypad and ChromaLink. Matrix channels use the device's own grid; whole-device channels receive the frame's average colour. ChromaLink reaches Aether lamps, docks, stands, ARGB controllers and Chroma accessories. OpenSynapse restores the effect each device had before external control. Razer Synapse is not required.

### Chroma SDK broker

`OpenSynapse.ChromaBroker` reads the official Chroma SDK 4.x shared-memory protocol and decodes keyboard, mouse, headset, mousepad, keypad and ChromaLink frames. It runs as LocalSystem from the `OpenSynapseService` service registered at install time, so the app does not prompt for elevation on every launch. The only user-installed file is Razer's official `RzChromaSDK64.dll` in `C:\Windows\System32`; the settings page links the verified copy. When Razer's own Chroma service owns the arbitration mutex, the broker stands down and leaves game lighting to Razer. The retired self-developed shim is archived under `archive/OpenSynapse.ChromaSdk.Shim` and is not shipped or started.

## Screenshots

| Overview | Devices |
|---|---|
| ![OpenSynapse English overview page](screenshots/overview-en.png) | ![OpenSynapse English devices page](screenshots/devices-en.png) |

| Laptop controls | Settings |
|---|---|
| ![OpenSynapse English laptop controls](screenshots/blade-en.png) | ![OpenSynapse English settings page](screenshots/settings-en.png) |

## Install

Download one of these files from [GitHub Releases](https://github.com/A1mAssist/OpenSynapse/releases/latest) or the [Gitee mirror](https://gitee.com/A1mAssist/OpenSynapse/releases).

- `OpenSynapse-<version>-win-x64-Setup.msi` — **Recommended.** Installs for all users under `Program Files` and registers the GPU mode service with administrator approval. When registration succeeds, supported GPU switches use the service without another UAC prompt. If an older per-user install is present, installation preserves its profiles and settings. The next unelevated launch verifies that every data file has a preserved copy, keeps conflicting versions as `.legacy-backup` files, and then removes the old install and repairs startup. Elevated launches leave the old uninstaller untouched.
- `OpenSynapse-<version>-win-Portable.zip` — Portable copy. It runs without installation; the GPU switch prompts for UAC when used.

Advanced: `OpenSynapse-<version>-win-AutoUpdate-PerUser.exe` is the per-user package. Do not download it for a normal install; use the MSI or Portable. It installs for the current user only and does not install the machine-wide service; use it only when you specifically need a per-user install. The MSI also supports in-app updates through the service registered at install time, without a UAC prompt.

`<version>` is the release version, for example `1.8.3`.

The MSI service runs as `LocalSystem` and uses the protected executable under `Program Files`. It accepts fixed status, GPU enable/disable/restart, CPU power/Curve Optimizer and GPU clock operations, the fixed macro-agent launch request, and verified update execution. The control pipe allows the configured installation-user SID, local Administrators and SYSTEM, and denies network logons. Available controls remain subject to model, driver and protocol admission; failed registration can still require the existing UAC fallback.

Profiles, logs, and device manifests live in `%LOCALAPPDATA%\A1mAssist\OpenSynapse`. Keeping user data outside the Velopack-managed directory prevents an MSI upgrade or uninstall from deleting it.

Exit Razer Synapse before scanning devices so both applications do not contend for the same HID endpoint. OpenSynapse reports access failures and does not terminate Synapse itself.

Version 1.8.3 is **unsigned**. Windows may show an unknown-publisher warning. See the [code signing policy](CODE_SIGNING_POLICY.md).

### Uninstall

- **MSI or per-user installation:** quit OpenSynapse from its tray menu, then open **Windows Settings → Apps → Installed apps → OpenSynapse → Uninstall**. Use the registered uninstaller rather than deleting installed files.
- **Portable copy:** disable OpenSynapse's startup option if you enabled it, quit the application, and delete the extracted application folder.

User profiles, macros, and logs remain in `%LOCALAPPDATA%\A1mAssist\OpenSynapse`. Back them up if needed; after uninstalling, delete that folder only if you want to erase the saved data. Separately installed drivers/components and exported files need separate removal. See the [Privacy policy](PRIVACY.md) for data locations and diagnostic sharing.

### Driver requirements

The application does not require Razer Synapse, AppEngine, or `mapping_engine.dll` for its core device controls. Some laptop Fn and multimedia keys still require the matching Razer device driver, which is not redistributed. THX audio requires the matching Razer THX stack and the signed native component offered by the audio window.

**Intel Blade CPU power limits:** Enable **Advanced features (danger)** in Settings, then open **Devices → Performance → CPU power limit**. Supported PIDs are `029F`, `02A0`, `02B7`, `02B8`, `02C7` and `02E1`. If components are missing, select **Install Razer XTU** and confirm to download the signed installers for your model from Razer. Synapse does not need to be running.

Firmware determines whether you can toggle PL2, change the turbo time window or adjust the core voltage offset. Leave these controls unchanged to adjust power limits only. Undervolting can cause system instability. If XTU becomes unavailable, OpenSynapse will not replay saved XTU settings through PawnIO.

## Not included

- Firmware updates, Razer accounts, cloud sync, and Chroma Studio AI color generation.
- GPU MUX modes beyond Hybrid/Discrete, and hardware writes without protocol evidence.
- Legacy fixed-report devices whose Windows transport is unavailable.

## Build

Building requires Windows 11 x64, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and Windows SDK `10.0.26100`.

```powershell
dotnet restore OpenSynapse.slnx
dotnet build OpenSynapse.slnx -c Release
dotnet build src/OpenSynapse.App/OpenSynapse.App.csproj -c Release -p:Platform=x64
```

Run the local build with:

```powershell
& '.\src\OpenSynapse.App\bin\x64\Release\net10.0-windows10.0.26100.0\OpenSynapse.App.exe'
```

## Contributing

Read [CONTRIBUTING.md](CONTRIBUTING.md) before submitting code or documentation. Keep generated binaries, logs, captures, reverse-engineering workspaces, credentials, and machine-local configuration out of Git.

If you own a device that needs support, follow the [Device Adaptation Guide](docs/DEVICE_ADAPTATION.md) and use the [device support issue form](https://github.com/A1mAssist/OpenSynapse/issues/new?template=device-support.yml). Never upload Razer proprietary files or personal device data to a public issue.

## License

OpenSynapse is licensed under the [GNU Affero General Public License v3.0](LICENSE), AGPL-3.0-only. Copyright (c) 2026 A1mAssist. If you modify the program and let users interact with it over a network, those users must be offered the corresponding source. Third-party components and bundled resources keep their own licenses and distribution terms.

The protocol implementation references [OpenRazer](https://github.com/openrazer/openrazer), [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB), and other public implementations. OpenSynapse is not affiliated with or endorsed by Razer Inc. Razer and related product names are trademarks of their respective owners.

Made with ❤ in C# by [A1mAssist](https://github.com/A1mAssist).

## AI usage

![OpenSynapse AI usage: $7,038.95* (* if billed at full API rate)](screenshots/ai-usage-dark.svg)
