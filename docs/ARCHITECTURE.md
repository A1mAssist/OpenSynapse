# Architecture

OpenSynapse is a Windows-first .NET 10 and WinUI 3 desktop application. The
repository is a layered monolith with a small set of helper processes; it is
not a plugin or module-per-feature system.

## Dependency direction

```
OpenSynapse.App  ->  OpenSynapse.Windows  ->  OpenSynapse.Core
OpenSynapse.App  ->  OpenSynapse.ChromaSdk.Protocol
OpenSynapse.Windows  ->  OpenSynapse.ChromaSdk.Protocol
OpenSynapse.ChromaBroker  ->  OpenSynapse.ChromaSdk.Protocol
```

- `Core` contains platform-independent models, profile resolution and
  persistence, lighting composition and render modules, macro formats,
  diagnostics, and storage policies. It must not reference `App`, `Windows`,
  or WinUI types.
- `Windows` contains hardware and operating-system adapters: HID/BLE/chassis
  transports, device services, profile appliers, lighting output routers,
  input hooks, lifecycle helpers, and sensors. It must not reference `App`.
- `App` owns WinUI pages, presentation state, commands, settings, and startup
  composition. A ViewModel may depend on a device service, but the service
  must not own UI state.
- `ChromaBroker`, `RecoveryHost`, and `ThxHelper` are separate helper projects
  because they need independent process lifetimes or privilege boundaries.

`scripts/check-structure.ps1` enforces the project-reference and source-import
direction above.

## Composition and ownership

`Program.Main` dispatches installation, service, elevated-agent, and helper
modes before normal WinUI startup. `App.OnLaunched` is the composition root
for the interactive application; there is no DI container. Device services
that are shared across features, especially the Razer feature transport,
should be created there or in an app-level session coordinator and passed in.

ViewModels own presentation state and user commands. Long-lived hardware
sessions, reconnect logic, shared transport gates, and shutdown coordination
belong in an app-level session/service object, not in view-only state.

Under `src/OpenSynapse.App`, `ViewModels` groups presentation by device or
feature, including `Devices/Hid`, `Devices/Keyboard`, `Devices/Ble`,
`Devices/Gamepad`, `Devices/Audio`, `Devices/Cooling`, `Devices/Accessories`,
`Blade`, `Mapping`, `Macros`, `Profiles`, `Studio`, and `Shell`. UI-bound
aggregates live in `Workspaces` by responsibility: `Telemetry/RefreshWorkspace.cs`
coordinates readouts and `Profiles/ProfilesWorkspace.cs` owns profile editing.
Independent execution state belongs in `Runtime`; asset retrieval and parsing
belong in `Services`, such as `Mapping/RazerMappingAssetService.cs` and
`Images/DeviceCardImage.cs` and `Studio/StudioDeviceVisualLoader.cs`. Card-image
publication stays with the Shell presentation because it updates device rows
on the UI dispatcher. A factory
that creates an editor stays beside that editor. Directory grouping preserves
existing namespaces and XAML contracts; it does not itself separate lifetimes.

The connected-device and playback owners provide the lifetime boundaries:

- The HID software-lighting owner retains `RazerHidLightingSession`, which owns
  the endpoint frame pump, audio input, and firmware baseline. Device editors
  attach to that session rather than keep the pump alive themselves.
- `HeadsetAudioSession` owns `HeadsetAudioRuntime`: the THX controller and
  recovery, software-lighting output, and shutdown drain. A connected headset
  ViewModel borrows that runtime; disposing the editor does not dispose the
  connected session.
- `StudioPlaybackSession` owns the sampler, output routers, and applied project
  snapshot. Startup restoration and playback use this application session;
  the Studio page attaches when opened and does not own playback lifetime.
  `Runtime/PackStudioOutput.cs` owns device-pack output leases, while
  `ViewModels/Studio/StudioDocumentSession.cs` retains editor revisions,
  autosave timing, and UI feedback, not the playback session.

`ChromaAccessorySessions` remains in `Workspaces/Devices`: its monitor-stand
instances still carry presentation state. Profile replay that coordinates UI
workspaces also stays in `Workspaces/Profiles`, rather than being labelled an
independent runtime merely because its file moved.

## Device data and protocols

The [device repository](../CONTRIBUTING.md#device-catalog) supplies vendor wire codecs,
calibration tables, model manifests, driver metadata, keypad artwork, mappings and
lighting layouts. The Windows project compiles the trusted codecs at build time.
Runtime device packs supply data only. End users don't need the repository.
Model differences should be expressed in those resources or a protocol-family
capability contract before adding a PID-specific branch in a ViewModel.

Shared HID transport and recovery belong in `Windows/Protocols`; stateful device operations belong
in `Windows/Devices`; policy and parsing that can run without Windows APIs
belong in `Core`.

## Profiles and lighting

Profile application has three stages:

1. `Core/Profiles` resolves the effective profile for a device, power state,
   and application rule.
2. `Windows` profile appliers write the selected settings and verify readback.
3. `App` workspaces coordinate user actions, device refresh, and foreground or
   power transitions.

Lighting Studio separates the portable document, compositor, and render-module
registry in `Core/Lighting` from capture, playback, Chroma, and device output
routers in `Windows/Lighting`.

## Structure ratchet

New files are capped at 600 lines and 100 public members. Existing oversized
files and the major partial-class families are frozen in
`.structure-budget.json`. Partial files are an organization tool, not a way to
grow an aggregate without bound. See `docs/MAINTAINABILITY-PLAN.md` for the
ratchet policy and the next extraction order.
