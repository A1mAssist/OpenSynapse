# Native mapping defaults

`mapping-defaults.json` contains raw device assignments from the repository's
local Razer middleware reference, under
`artifacts/upstream-reference/razer-mw-full-cdn/bundles/`. Each admitted PID has
`sources`: its product `main.*.js` and the bundle containing its native
`InputIDToMapping_Mouse_Generic` / `InputIDToMapping_Keyboard_Generic` table.
The generic table was compared with that product's table before inclusion.
`main.*.js` supplies its `inputMapping` overrides. These are assignment facts,
not images, paid mappings, or a user's customized profile.

Keys are `layer:firmwareId`; values are `[functionId, ...data]`. Keyboard callers
on the legacy HID path convert their input IDs through `RazerHuntsmanV3ProKeys`;
unknown HID usages cannot be treated as firmware IDs. Modifiers use the existing
product-specific protocol normalization. Connection aliases come from
`RazerProductAliases`, whose identities are sourced from device manifests.

An absent PID/key or a null override is unavailable. An empty override object
means the product uses the evidenced generic table. Null never means identity
mapping. Product 02EA has unresolved expressions in its override, and several
HyperShift profile-navigation assignments lack native profile IDs; these remain
unavailable. If any loaded row is unavailable or unreadable, the whole current
page/layer restore stops before writes or macro changes.

02CF's virtual dial rows use `main.3f7424354eae237fe168.js` `DEFAULTMAPPINGS`:
ScrollUp is VolumeUp (media 233), ScrollDown is VolumeDown (media 234), on both
layers. They address the separate mouse table and cannot use keyboard IDs 9/10.

Host keypads (0111, 0113, 0201, 0207, 0208, 022B, 0244) reuse
`RazerKeypadInputCatalog.GetDefaultAssignment`, which already owns their native
default layouts. 02EB uses its firmware-key table. No ordinary-key identity
fallback is used in the new resolver.

The private extractor is `tests/mapping_defaults_reference.py`; it reads literal
objects without executing the vendor JavaScript. Byte conversion follows the
existing mapping protocol's function and data encoding (including DPI, profile,
media, power, Razer key and turbo-scroll functions).
