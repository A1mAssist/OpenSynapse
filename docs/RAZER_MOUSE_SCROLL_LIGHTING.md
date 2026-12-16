# Mouse scroll and lighting power controls

The native mouse page keeps the current wheel mode separate from the modes the
hardware button is allowed to cycle through. Smart Reel and scroll acceleration
are independent switches. Products with level settings use Low, Medium and High
(protocol values 1–3). Older products retain their existing controls.

## Product selection determines capability

The evidence below is from the locally extracted middleware under
`artifacts/upstream-reference/razer-mw-full-cdn/bundles/<PID>/`. Product `main`
configuration, its `onLoad` entry and the selected implementation were checked
together where all three are present. Merely containing a shared module does not
enable a feature. Connection identities use `RazerProductAliases.Canonical`.

| Capability | Canonical product IDs | Admission |
| --- | --- | --- |
| Three wheel modes and allowed-mode mask | `00E2`, `00E7` | Product explicitly enables `ScrollModeV2Feature`; both mode and mask GETs must succeed |
| Profile-addressed scroll controls | `0099`, `00AA`, `00CB`, `00CC`, `00D6`, `00E2`, `00E7`, `B00A` | Product declares `scrollWheel`; individual valid GETs admit the corresponding controls |
| Acceleration and Smart Reel levels | Profile-addressed products except `0099`, `00AA` | Product declares the level; a valid level GET is also required |
| Smart dimming | `00AF`, `00C7`, `00CC`, `00D0`, `00D3`, `00D6`, `00DA`, `00DD`, `00E2`, `00E7`, `00EB`, `B00A` | Product declares `smartDimming` and selects protocol 25; a valid `07/93` GET is also required |

`00EB` / `00EA` Basilisk V4 HyperSpeed does not declare `scrollWheel`. Its
inherited Pro builders must not expose motorized wheel controls. The shared
three-mode implementation is present on more products than the two that enable it.

Representative traceable sources:

| PID | Product main | onLoad | Selected implementation checked |
| --- | --- | --- | --- |
| `00E2` | `main.6e4159f30f7ef28ad719.js` | `onLoad.68a491b9ce8959308641.js` | `rzDevice25`, `ScrollModeV2Feature`, `7846.8d3e3465fc6ae4ee8a38.js` |
| `00E7` | `main.5df0b811a655362f71f5.js` | `onLoad.538852e01c8155aefc40.js` | `ScrollModeV2Feature`, `763.7154dc3eac255be95806.js` |
| `00CC` | `main.640dbef98526f1d76818.js` | `onLoad.85ad4f19daf15958b469.js` | `scrollWheel`, `smartDimming`, `7846.eb572dc3dfca42dbdcb0.js` |
| `00D6` | `main.0115c2b6717e7eaae261.js` | `onLoad.736a649f7035128e6744.js` | `scrollWheel`, `smartDimming`, `763.66201313f35ab4c59b99.js` |
| `00D3` | `main.424b8401f450a3a0cbe6.js` | `onLoad.f620af7d436017d003bc.js` | Live-only smart dimming runner, `7846.e160c4bc3d1663558953.js` |
| `00DD` | `main.0aa1024b91767328ef37.js` | `onLoad.be642a769c06f4543c20.js` | Live-only smart dimming runner, `6259.2b6438bfbf1bd531d472.js` |
| `00EB` | `main.6739420e75dd4a70c12f.js` | `onLoad.ca8161fd50d2f919507c.js` | Live-only smart dimming, no `scrollWheel`, `7846.b95b607d35376e046961.js` |

The local `00C7` and `00D0` extracts have product declarations and protocol
selection but lack `onLoad` files. `B00A` has product settings and an `onLoad`
entry, but its actual native task runner is absent from the extract. These cases
remain limited by runtime GET admission and have not been verified on hardware.

## Scroll requests preserve per-slot state

| Setting | GET class/command | SET class/command | Declared argument size |
| --- | --- | --- | --- |
| Three-way current mode | `02/B0` | `02/30` | 2 |
| Allowed-mode mask | `15/8B` | `15/0B` | 2 |
| Acceleration switch | `02/96` | `02/16` | 2 |
| Acceleration level | `02/A2` | `02/22` | 2 |
| Smart Reel switch | `02/97` | `02/17` | 80 |
| Smart Reel level | `02/A3` | `02/23` | 2 |
| Two-way free/notched mode | `02/94` | `02/14` | 2 |

Arguments begin with `[profile, value]`. Current mode values are Tactile=0,
FreeSpin=1 and MicroTactile=2; allowed-mode bits are 1, 2 and 4. A valid mask is
1–7. Selecting a mode enables its bit; disabling the current mode selects the
first remaining enabled mode. Smart Reel never doubles as a mode on these products.

Writes target live slot 1 and the selected onboard slot, once each. Active-slot
resolution must succeed before a write. Each slot is captured separately, the
mask is written before the current mode, and readback verifies the result.
Replies must match command, declared payload, checksum and profile echo, and
contain a value valid for the setting. Transport matches the transaction ID.

A partial update or cancellation restores touched slots in reverse order. The
returned update also preserves each slot's original value for rollback after a
profile save failure. Scroll edits retain the software profile they began on.
Configuration replay restores the three-way mode and mask in the same operation.

## Smart dimming retains its own enable setting

Smart dimming uses GET `07/93` and SET `07/13`, with three arguments
`[profile, enabled, mode]` for SET. Mode Half=0, Quarter=1 and Off=2 corresponds
to displayed levels 50%, 25% and 0%. The GET status byte does not report the
enable switch; the saved software profile supplies that state.

Product runners on `00D3`, `00DD`, `00E2` and `00EB` write only live slot 1.
Other supported multi-slot products update live and selected onboard slots.
Single-slot and live-only products do not query an active onboard slot for this
feature. Smart dimming does not change mouse sleep timeout.
The editor keeps its starting software profile and each target slot's original
mode until the profile save completes. A failed save restores those captured
slots in reverse order, even if the selected onboard slot has since changed.
The previous enable switch comes from the saved software state because the
hardware GET does not report it. One failed restore does not skip the other slot.

## Display and idle light-off are reversible host policies

The mouse page adds display-off and 1–15 minute idle light-off controls. They
apply while OpenSynapse runs, including in the background. They do not change
the mouse's sleep timeout or replace its chosen effect.

The policy captures brightness once, then uses a temporary brightness override.
Native zones preserve their raw brightness; shared Chroma channels use their
existing percentage brightness API. Wake restores that baseline, including an
originally zero brightness. A failed baseline read sends no off write. Failed
writes, incomplete restoration and temporary disconnection retain the snapshot
for a later retry. Multiple zones keep the whole output paused until restoration
finishes. Native and shared representations of the same physical mouse share one
brightness owner to avoid capturing an earlier override as the baseline.

Policy evaluation precedes the normal display/idle I/O early returns. It resolves
the device's effective rule profile and current power override. The editor saves
to that same device profile; a profile change reloads the controls instead of
saving stale edits into the new profile. Game Chroma, fallback frames and both
native and shared Lighting Studio outputs honor the pause. Resume invalidates
frame caches so an unchanged lighting project can play again. Application exit
restores temporary brightness overrides before device services are disposed.

## Verification scope

Focused fake-transport tests cover command encoding, invalid replies, active-slot
resolution, independent mode/mask state, capability admission, per-slot rollback,
profile serialization/resolution, light-off/wake and Lighting Studio pause.
On 2026-12-16, the focused suite passed 70/70 tests. The final complete
App/WinUI build succeeded with zero errors and six existing compiler warnings
(three source locations reported twice). Isolated intermediate and output
directories avoided contention with other builds. All eight locale resource
files and the changed XAML also passed XML checks.

No physical mouse write or interactive UI verification was performed for this
change. A successful probe establishes that a command answered; it does not
replace owner confirmation of wheel feel, wireless behavior or lighting output.
