# Mouse polling rates follow the physical connection

`RazerMousePollingPolicy.ForConnection(childDefinition, parentProductId, devicePath)`
resolves the mouse definition after discovery chooses an endpoint. The VID/PID in
the actual HID path takes precedence over the parent identity. Without a physical
receiver identity, the catalog ladder remains unchanged. Catalog definitions are
never mutated.

The connection's `EffectivePollingRates` supplies the ordinary UI, service writes,
protocol validation, and profile replay. A successful high-rate query identifies
the command encoding; it does not add rates. Unsupported saved rates are skipped
without a polling query or write, and the saved value is retained for another
connection. Low-rate read/write fallback and readback remain unchanged.

An ordinary multi-device receiver limits the mouse ladder to its declared rates
at or below 1,000 Hz. Accelerated receivers are Mouse Dock Pro (`00A4`),
HyperPolling Wireless Dongle (`00B3`), and Mouse Dock V2 Pro (`00F1`). They expose
the model's explicit high-rate ladder, retaining any 4,000 Hz limit. For the
source-backed wireless models below whose catalog only describes the stock
receiver, they expose 125/500/1000/2000/4000/8000 Hz. Empty ladders remain empty.
The high-rate command pair is added only when this accelerated connection needs it.

## Product source and selected branches

Checked on December 16, 2026 against local extracted files under
`artifacts/upstream-reference/razer-mw-full-cdn/bundles/<PID>/`. This is source
verification; these changes have not been tested on physical hardware.

Each main below was checked for `DeviceInfo.productId/dongleId`, `POLLING_RATE`,
the enabled `highSpeedPollingRate` feature, and the `Promise.all` imports that
select the shared implementation. These mains have no `deviceUI` declaration.
The corresponding `onLoad` files contain translation/loading setup and no
polling feature override.

| Bundle PID / wireless PID | Main file | onLoad file | Selected shared chunk |
| --- | --- | --- | --- |
| `00A5` / `00A6` Viper V2 Pro | `main.c1690aa9826e996b22d0.js` | `onLoad.5ac23a3d80187d7e44d8.js` | `6120.f94e73c8ca92ae272492.js` |
| `00AA` / `00AB` Basilisk V3 Pro | `main.825b80863ba2ac985e91.js` | `onLoad.b6cbdfcd5ccc84b4f862.js` | `7846.dfaa04dd16bc0a90aea6.js` |
| `00AF` / `00B0` Cobra Pro | `main.e592dd8263f928ce6fa9.js` | `onLoad.2e00e111d96fe92ad50d.js` | `6259.216cef0850e06d5076b9.js` |
| `00B6` / `00B7` DeathAdder V3 Pro | `main.7d7bac778fbfcdb02c10.js` | `onLoad.03b94aa9b589596f080c.js` | `6259.98d162c59be4fff20fa2.js` |
| `00B8` / `00B8` Viper V3 HyperSpeed | `main.4169aceeced34caf9138.js` | `onLoad.8a71801336d945f20bd9.js` | `6259.1760d9027e91dd97f6f5.js` |
| `00C0` / `00C1` Viper V3 Pro | `main.33313feaf2ec220de5be.js` | `onLoad.b5d57d7e7dcab60107c3.js` | `6120.8edb169da43f3f616033.js` |
| `00C2` / `00C3` DeathAdder V3 Pro HyperPolling | `main.229bb3264d0da8829ebd.js` | `onLoad.6059ef7881ed46a37baf.js` | `6120.eb8bcc5662ae2ffa2ed9.js` |
| `00C4` / `00C5` DeathAdder V3 HyperSpeed | `main.373bc6c28c6486649d04.js` | `onLoad.05b8435cddd67a8979f5.js` | `6120.c553d3491acbb7a4bf09.js` |
| `00CC` / `00CD` Basilisk V3 Pro 35K | `main.640dbef98526f1d76818.js` | `onLoad.85ad4f19daf15958b469.js` | `7846.eb572dc3dfca42dbdcb0.js` |
| `00D6` / `00D7` Basilisk V3 Pro 35K Phantom Green | `main.0115c2b6717e7eaae261.js` | `onLoad.736a649f7035128e6744.js` | `763.66201313f35ab4c59b99.js` |
| `00DA` / `00DB` Cobra HyperSpeed | `main.b3fa481ba20e970f41b1.js` | `onLoad.c14010e0aefa31aa9be5.js` | `6259.c54a7c46d0e5944dea60.js` |
| `00DE` / `00DF` Viper V3 Pro SE | `main.134623557a51cf61698d.js` | `onLoad.59cfb1d4cfee53da4b65.js` | `6120.e58c89f147aa90207bcd.js` |
| `00E7` / `00E8` Naga V3 Pro | `main.5df0b811a655362f71f5.js` | `onLoad.538852e01c8155aefc40.js` | `763.7154dc3eac255be95806.js` |

The selected shared high-speed gate checks the logical `dongleId`, a
connected dual link, an accelerated `hyperPollingMaster`, and the enabled product
feature. A body needs `isHyperpollingDevice`; a stock receiver needs
`isHyperpollingWireless`. The profile runner caps wireless polling at 1,000 Hz
when this gate is false. Thus `00DE`'s explicit
`isHyperpollingWireless:false` limits its stock receiver, while its enabled
feature still admits an accelerated master. `00C0` and `00C2` explicitly enable
`isHyperpollingWireless:true` and already have high-rate catalog ladders.

The older shared master list contains `UMA=179` (`00B3`) and `ZIA=164` (`00A4`).
The selected `00DA/6259.c54a7c46d0e5944dea60.js` and
`00E7/763.7154dc3eac255be95806.js` also contain `ZIA_REFRESH=241` (`00F1`).
These are enabled connection branches, rather than unused shared files.

The 8 kHz model ceiling is corroborated by Razer's
[8 kHz mouse list](https://mysupport.razer.com/app/answers/detail/a_id/6108/) and
[connection polling-rate table](https://mysupport.razer.com/app/answers/detail/a_id/13377/).
The latter lists Viper V3 Pro SE and Naga V3 Pro with the accelerated receivers;
neither model acquires that ceiling on its stock receiver.

`B00A`'s `main.08187447c207896153a0.js` enables the high-speed feature, and
`onLoad.1a832333244f078ad87d.js` contains no polling override. Its actual selected
chunk is `7846.72cf4ad1fede8b64dc02.js`, which is absent from the local extraction.
The `B00B` Xbox edition therefore keeps its existing catalog ladder; it is not
promoted from a sibling's shared implementation. Other models without product
admission likewise retain their catalog ceiling.

## Local regression coverage

Targeted tests cover the three accelerated receiver identities, the product
admissions above, ordinary receiver limits, actual-path precedence, preservation
of explicit 4 kHz ladders, stock ladders for every catalog mouse even after a
high-rate read, rejection before hardware requests, and old-profile replay on
both stock and accelerated connections. Existing polling fallback/readback and
profile switching tests remain part of the same targeted run.
