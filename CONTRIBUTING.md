# Contributing to OpenSynapse

OpenSynapse controls real hardware. Keep changes small, traceable, and backed by tests or hardware evidence.

## Licensing

OpenSynapse is licensed under AGPL-3.0-only. By submitting a contribution, you agree that it is licensed under the same terms.

## Device support

If you own a device that needs new or additional support, read [docs/DEVICE_ADAPTATION.md](docs/DEVICE_ADAPTATION.md) and use the [device support issue form](https://github.com/A1mAssist/OpenSynapse/issues/new?template=device-support.yml). The top of the guide is a three-step owner checklist; the lower sections are maintainer reference.

### Protocol verification

Before changing a Razer capability, report, parser, or macro, lighting, battery, or mapping behavior, read the local extracted JS bundle for the device PID under `artifacts/razer-mw-full-cdn/bundles/<PID>/`. Check the device-level `main*.js` (`runtimeData`, `deviceUI`, `useFeature`), `onLoad*.js`, and the branch that loads any shared chunk. A shared chunk present in the bundle does not mean that device enables the capability. Record the PID, files, fields or branch checked, and whether real hardware verified the change.

## What belongs in Git

Commit only files needed to build, test, document, or license the project:

- source code and project files;
- application configuration and the build script for the separate device catalog;
- documentation, localized screenshots, product artwork, and third-party license files;

The private test tree and device-specific fixtures are kept locally and are
not published in this repository.

Do not commit:

- `bin`, `obj`, `artifacts`, `dist`, `TestResults`, coverage output, installers, portable archives, NuGet packages, executables, DLLs, PDBs, or generated WinUI files;
- `.vs`, `.idea`, `.vscode`, user settings, caches, temporary files, dumps, logs, ETW traces, USB captures, or local diagnostics;
- Ghidra projects, extracted proprietary application files, reverse-engineering workspaces, or unreviewed protocol captures;
- API tokens, passwords, private keys, signing certificates, `.env` files, device paths, usernames, or absolute paths tied to one workstation;
- Razer binaries, drivers, firmware, or other proprietary files. These are external runtime prerequisites for some Blade Fn features, but users must install them from Razer or the device support package; they are not checked into or redistributed by this repository.
- local-only build or release automation under `scripts/`. Keep the shared wizard packaging script, both MSI patches, the close action, repository checks and their tests in Git.
- new user-visible strings hard-coded in C# or XAML. Add a stable English PascalCase key to both locale resource files and use `AppStrings.Text`, `AppStrings.Texts`, or `AppStrings.FormatText`; XAML fallback text is allowed only with `Localized.Uid`. Do not add new `AppStrings.Get("中文文案")` calls.

Release binaries belong on GitHub Releases, not in Git history.

## Device catalog

Keep the trusted device repository in `device-data/`. It supplies C# protocol implementations as well as device definitions. Do not put downloaded device packs there. To substitute data files only, set `OpenSynapseDeviceDataRoot` to an absolute path. This does not change where protocol source is compiled from.

Without a checkout, run `./scripts/prepare-device-data.ps1` from a Git clone. It exports the published protocol sources and resources from the pinned pre-split revision into an ignored directory. A shallow clone needs access to `origin` for that revision. The script never updates an existing directory. CI uses this frozen baseline, not unpublished changes to the local catalog.

## Screenshots and documentation

- Store README screenshots in `screenshots/`.
- Use explicit language suffixes such as `-zh.png` and `-en.png`.
- Remove personal information, notifications, account identifiers, device serial numbers, and unrelated windows before committing.
- Keep the English `README.md` and Chinese `README.zh-CN.md` aligned, while using screenshots from the matching language only.
- Reuse `src/OpenSynapse.App/Assets/OpenSynapseLogo.svg` as the canonical product logo.

## Before every commit

Run the smallest relevant tests, then run these repository checks from PowerShell:

```powershell
git status --short --untracked-files=all
git diff --check
./scripts/check-structure.ps1
./scripts/check-localization.ps1
dotnet build OpenSynapse.slnx -c Release
```

Do not raise limits in `.structure-budget.json` as part of a feature change.
Raise them only when deliberately refreshing the frozen baseline in a dedicated
maintainability change; lowering a limit after a refactor is preferred.

For application or packaging changes, also run:

```powershell
dotnet build src/OpenSynapse.App/OpenSynapse.App.csproj -c Release -p:Platform=x64
```

For every Velopack application or packaging change, also verify the deployed
executable with a non-application working directory (the way `Update.exe` can
restart it). The application entry point must set `Environment.CurrentDirectory`
to `AppContext.BaseDirectory` before WinUI or native initialization. A publish
directory smoke test alone is insufficient.

The setup wizard embeds a machine-wide MSI built by `scripts/pack-wizard.ps1`
with `vpk 1.2.161`. It installs under `Program Files` and registers the service
from `current\OpenSynapse.App.exe`. Verify a fresh install, an upgrade, desktop
and startup choices, the service path and account, and a UI toggle without UAC.
Check that Windows Settings opens the slim uninstaller and that removing the
app removes the service. Test both keeping data (default) and explicitly
removing it with disposable settings. Silent MSI uninstall must retain data.
Also upgrade a legacy per-user install and verify that profiles and
settings survive, the old directory no longer contains `current`, and the HKCU
startup entry points to the Program Files executable. User data must stay in
`%LOCALAPPDATA%\A1mAssist\OpenSynapse`, not under the Velopack-managed
`%LOCALAPPDATA%\OpenSynapse` directory, because MSI cleanup removes the latter.
The patch script also makes same-version products eligible for
`RemoveExistingProducts`, scheduled after `InstallValidate` and before new files are installed, so beta
builds sharing the numeric `ProductVersion` replace each other instead of
stacking and leaving a stale `MSI:OpenSynapse` ARP entry.
Quit the app from the tray before an upgrade or uninstall. The wizard blocks
while the app or recovery host is still running.

Velopack release assets must be generated as one set. Keep the generated feed
files (`*.nupkg`, `RELEASES`, `releases.win.json`, `assets.win.json`) unchanged.
Publish `OpenSynapse-<version>-win-x64-Setup.exe` and
`OpenSynapse-<version>-win-Portable.zip` alongside the feed. The raw MSI and
Velopack per-user setup are build intermediates. Before production signing,
use test signing to confirm that `payload-zip` includes `OpenSynapseUninstall.exe`
and `installers` accepts the MSI and outer wizard in separate requests.
The workflow signs the payload first, embeds the signed MSI, then signs the
wizard. Verify the deployed app and an in-app update from a legacy MSI install.

When Gitee's attachment quota requires space, remove attachments from the
oldest stable Gitee release first, after confirming the same release retains
all assets on GitHub. Keep its Gitee release entry, notes and Git tag; never
remove GitHub assets or tags for mirror rotation.

### Local beta installers

Create packages only when the user explicitly requests packaging. Code fixes,
builds, commits, and pushes do not authorize creating installers or portable packages.

For each beta, increment `Version` and `FileVersion` in `src/Directory.Build.props`
and align `AssemblyVersion` with the numeric release. Run
`./scripts/pack-wizard.ps1 -Vpk artifacts/tools/vpk.exe` from PowerShell 7.4+.
Deliver only the versioned `unsigned/*-win-x64-Setup.exe` by default. The
`preview/` executables simulate the wizard and cannot install or remove the app.
If a portable ZIP is requested, use `-IncludeReleaseAssets` on the same invocation
and keep the update feed out of the beta delivery.

Before delivery, check the embedded file versions and compare the MSI ProductCode
with the installed product while keeping the UpgradeCode unchanged. Reopening the
same installed ProductCode enters maintenance; copying or renaming that MSI does
not create an upgrade. Beta suffixes do not appear in the MSI ProductVersion.

### Test builds

A test build handed to a device owner for verification is always a pre-release.
It must never be a published release, and it must never be the latest release.
Keep local build output under `artifacts/test-packages/<build-name>/`; do not
create beta, test, or publish directories directly under `artifacts/`.

```powershell
gh release create <tag> <testbuild.zip> --draft --title "<title>" --notes "<notes>"
# when the issue reporter needs a download, publish it as a pre-release:
gh release edit <tag> --draft=false --prerelease
```

Do not attach the per-user installer, `*.nupkg`, or anything produced by `vpk pack` to a test
build: those assets feed the Velopack update channel, and a user would silently
auto-update onto an unverified build.

GitHub issue comments cannot host file uploads, so the test build has to live in
a release asset and the issue links to it. Give the tag an issue-specific name
such as `issue4-test-20261020`, keep the build self-contained so no reporter has
to install .NET, and verify the download URL returns HTTP 200 and the expected
content length before posting it. A draft release answers 404 for everyone but
collaborators, so publish it as a pre-release instead.

State plainly in the issue which parts are verified. A build that compiles and a
build that passed tests are not evidence that the reporter's hardware behaves
correctly, and saying so is what makes the report trustworthy.

Review the staged file list before committing:

```powershell
git diff --cached --name-status
```

If the list contains a generated binary, capture, log, secret, local tool directory, or unrelated change, remove it from the commit. Never use `git add .` without reviewing the result.

## Commit rules

- One commit should describe one coherent change.
- Use an imperative, specific subject such as `fix: preserve Fn key release state`.
- Do not commit an unverified hardware write as production-ready.
- Do not publish a test build as a release; see [Test builds](#test-builds).
- Do not silently ignore unknown protocol fields or unsupported device identifiers.
- Keep `DESIGN_SPECIFICATION.md` resource-key rules and both `Resources.resw` files synchronized with localization changes.
- Preserve unrelated user changes in a dirty worktree.
- Do not rewrite public history or move a published version tag unless correcting a confirmed release error.
- Commit as the repository owner's own Git identity (`A1mAssist <196530767+A1mAssist@users.noreply.github.com>`). Never invent a project author such as "OpenSynapse Dev": an address that maps to no GitHub account still shows up as a separate contributor with a default avatar.
- Never add a `Co-Authored-By` trailer for the assistant or any tooling. It registers a second contributor that does not belong to the project.
