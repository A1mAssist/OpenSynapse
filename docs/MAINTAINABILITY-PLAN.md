# Maintainability Plan

See the [execution plan (Chinese)](refactor/README.md) for work packages, behavior contracts and validation gates.

The architecture is intentionally a layered monolith. The goal is to stop its
largest aggregates from continuing to grow, then reduce them through small
extractions that keep hardware behavior stable.

## Active ratchet

- `.structure-budget.json` records every existing file over the 600-line
  default and freezes aggregate line and public-member counts for the largest
  partial families.
- `scripts/check-structure.ps1` also checks the dependency direction
  `App -> Windows -> Core`.
- `scripts/check-localization.ps1` checks `en-US`/`zh-CN` key parity and
  static XAML and `AppStrings` resource references.
- `.github/workflows/checks.yml` runs both checks, the structure-governance
  tests and `dotnet build OpenSynapse.slnx -c Release` on pushes and pull
  requests. The signing workflow runs the same static checks before packaging.

Feature changes must not raise a saved file or family budget. New code over a
default limit must be split rather than added to a budgeted partial family.
Only a dedicated refactor may lower a limit, and the lowering belongs in the
same change as the extraction.

## Extraction order

1. **Device session ownership.** Gamepad and BLE sessions are created through
   `RazerGamepadSessionFactory` and `RazerBleSessionFactory`, and
   `UsbAccessoriesWorkspace` receives the app-owned Razer feature transport.
   Finish by moving headset, PWM, monitor-stand and reconnect lifecycle
   ownership out of `UsbAccessoriesWorkspace`. Keep ViewModels responsible for
   commands and observable state.
2. **Profile orchestration.** Split application-rule, Blade, RazerHid, and
   accessory profile transitions out of
   `src/OpenSynapse.App/Workspaces/Telemetry/RefreshWorkspace.Profiles.cs` into
   focused coordinators. Preserve the existing resolver/applier/readback split.
3. **Hot partial families.** Reduce the aggregate budget in this order:
   `RazerHidDeviceViewModel`, `RazerHidDeviceService`,
   `RazerHeadsetAudioViewModel`, `MainViewModel`, then the remaining frozen
   families. Extract cohesive collaborators rather than adding more partials.
4. **Public contract tests.** Device-specific fixtures remain in the private
   local test tree. As pure coordinators and codecs are extracted, add
   deterministic, fixture-free contract tests that can run in CI.

Each extraction should preserve existing entry points, profile data meaning,
hardware verification, and rollback behavior. Do not combine a large
structural move with a protocol or hardware behavior change unless the affected
behavior is covered by a targeted test or hardware evidence.
