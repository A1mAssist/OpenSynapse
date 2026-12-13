# 能力缺口审计（2026-12-13）

范围：`src/OpenSynapse.Windows/Devices/RazerHid/*.json` 四份设备目录（来源 OpenRazer
`477f4d6`）里声明、但 `src` 中没有实现的能力，以及音频设备 bundle 中独立于
通用音频通道的硬件模块（震动/Sensa）。逐个候选再用本地雷云 bundle 与
OpenRazer 驱动核对，区分“雷云真的提供”和“只有 OpenRazer 提供”。

## 方法

1. 汇总四份目录的 capability set，去掉 `RazerHidDeviceService.Capabilities.cs`
   显式消费的名字、`LightingCapabilities` 的通用 zone 模式（`get/set_{zone}_*`）
   以及运行期注入/元数据项。
2. 对残余项按设备族核对 bundle（`artifacts/razer-mw-full-cdn/bundles/<PID>`）与
   `artifacts/openrazer/driver/*.c`。

## 结论

| # | 能力 | 设备 | 雷云是否提供 | 状态 |
|---|---|---|---|---|
| 1 | 充电灯效 / 充电灯颜色 | 9 款无线鼠标（0045/005A/006F/0072/007B/007D/0088/0090/00A8）+ BlackWidow V3 Pro（025A/025C） | 是 | 未实现，协议已定 |
| 2 | 小键盘 Profile 指示灯（R/G/B 组合） | 0111/0113/0201/0207/0208/022B | 是 | 未实现，协议已定 |
| 3 | 宏录制 LED（`get/set_macro_mode`、`set_macro_effect`） | 65 款键盘 | 否 | 不属于缺口，关闭 |
| 4 | Mode Modifier | 6 款小键盘 | 否（纯用户态） | 不属于缺口，关闭 |
| 5 | 经典单色背光（`bw_set_static` / `bw_set_pulsate`） | 010D/010E/0113/0118/011A/011B/011C/0201/0202 | 无本地 bundle | 需抓包 |
| 6 |  Mug Holder 杯垫在位检测 | 0F07 | 无本地 bundle | 需抓包 |
| 7 | 老款单字节 DPI 比例 | 0015/001F/0020/002E/0036/0037/0038/0041 | 无本地 bundle | 需抓包 |
| 8 | 052D 触感强度量程 | 052D | 已修 UI 上限 0..6 | 默认值待抓包 |

## 1. 充电灯效 / 颜色（OpenRazer 有，雷云本地报文未证实）

雷云实际使用 `0x03/0x10`，1 字节，取值 `0x00..0x01`（OpenRazer
`razerchromacommon.c (line 1075)` 的 `razer_chroma_misc_set_dock_charge_type`）。
颜色是在发送 `0x01` 之后，对 `BATTERY_LED`（id `0x03`）走标准 Set LED RGB。

容易误认的两组常量：

- `[3,3,32]`（`Set LED Charging Effect Control`）在 0046 bundle 里被 GPU 卡检测的
  setter 使用，不是充电灯效，也没有任何调用点。
- `[3,3,160]` 同理只有定义，无调用。

9 款鼠标没有本地 bundle；`025A` 的 bundle 里也搜不到 `chargeEffect` /
`chargeColour` 调用，只有电池状态和充电上限。`0x03` 类命令的事务号按 OpenRazer
分支：Naga Pro / Naga V2 Pro 为 `0x1F`，其余为 `0xFF`。BlackWidow V3 Pro 走键盘
通道。当前唯一有本地雷云证据的充电灯效是 Mouse Dock V2 Pro `00F1`
（`RazerDockAccessoryProtocol` 的 `0x03/0x90` 读、`0x03/0x10` 写）；不能把
`00F1` 的命令直接外推到这 11 款。

## 2. 小键盘 Profile 指示灯（真实缺口，已修）

雷云用 `Keymap_Red/Green/Blue = 12/13/14` 表示 8 种组合（`022B/6737.*.js`）：

```js
Me=[12,13,14];
Be={1:{colors:[12]},2:{colors:[13]},3:{colors:[14]},
    4:{colors:[12,13]},5:{colors:[12,14]},6:{colors:[13,14]},
    7:{colors:[12,13,14]},8:{colors:[],isOn:0}};
```

每次切换先 `getLedState(0,id)` 关掉已亮项，再 `setLedState(0,id,1)` 点亮目标项，
即标准 `0x03/0x80` 与 `0x03/0x00`。这是“当前板载配置”的指示灯，不是用户取色。

已在 `RazerHidDeviceService.SetActiveOnboardProfileIdAsync` 后接入
`SyncKeypadProfileIndicatorAsync`：仅当设备声明
`keypad_set_profile_led_red/green/blue` 且存在
`razer_chroma_standard_set_led_state` 时，按 1..8 组合写 LED 12/13/14，
storage 0，写入失败只记诊断、不回滚配置切换。`022B` 的本地 bundle 直接证明；
`0111/0113/0201/0207/0208` 只有 OpenRazer 能力声明，机制相同但未逐款抓包。

## 3. 宏录制 LED（关闭）

0228 bundle 有 `Get/Set LED State` 常量和 `MacroRecordingLED:7` 枚举，但 UI 从未
调用 LED 7；实际用到的只有 Logo、Mute(24)、GameMode(8)、Keymap(12/13/14)。
OpenRazer 的 `macro_led_state` 是它自己的便利接口，雷云不暴露。

## 4. Mode Modifier（关闭）

022B bundle 无 `mode modifier` / `thumbpad` 字样；OpenRazer 在
`key_event_management.py (line 697)` 里纯用户态把 `MODE+KEY` 拼成宏名，没有 HID
命令、没有请求/应答布局。

## 5–8. 需抓包

- 经典单色键盘：本地没有 010D/011B/0202 等 bundle，`bw_set_static` /
  `bw_set_pulsate` 的 class/id 与亮度映射无从核对；现状是这几款只有映射页。
- Mug Holder 0F07：无 bundle，`is_mug_present` 的应答位置未知。
- 老款 DPI：`RazerHidMouseProtocol.EncodeLegacyDpi` 固定按 6750 缩放，但这 9 款的
  目录最大 DPI 是 1800/4000/5600/6400，同一字节不可能对全部成立；没有抓包不敢改。
  9 款是 `0013/0015/001F/0020/002E/0036/0037/0038/0041`（之前漏了 `0013`）。
- 052D：NXP 串口的强度字节直通（`i[10]=intensity`），雷云 UI 默认值 `1`、硬件滚轮
  只分 Off/Low(1-2)/Medium(3-5)/High(6)。UI 上限已按本地 bundle 改为 0..6；
  软件滑杆的默认值和是否允许 0 仍建议用一次抓包确认。

## 9. Hanbo AIO 0F35（本地 bundle 已确认）

`0F35` bundle 的 `manifest.json` 是 `Elsa_MW`，`runtimeData.isChromaDevice=true`，
有 6 个端口和 CPU/GPU/TEMP 字段；当前 `RazerChromaStandardService.Discovery.cs`
把 `0F35` 映射成 `RazerChromaChannel.None`，`ChromaProfileApplier` 也排除它，
`RazerThermalAccessoryViewModel.ShowTemperatures` 固定为 `false`。所以现在只有
风扇/水泵转速和占空比，灯光、CPU/GPU 温度、曲线入口都没有暴露。灯光走的是 Elsa
的独立通道，不是标准 RazerHid Chroma，不能直接套 `RazerHidLightingProtocol`。

## 10. Kraken V4 X Sensa HD 059F（本地 bundle 已确认）

`rzDevice40BillieT3H` 创建独立的 `sensaEndpoint`，默认 `claimInterface=4`，有自己
的 report id/长度/命令：mode set/get、gain set、stream frame。它不在主音频 64 字节
report-2 通道上，现有 `RazerMxicHeadsetService`/`RazerHeadsetAudioService` 不能
复用。文档已经标注“独立 Sensa 端点与侧音尚未支持”。这是震动类里唯一剩下的缺口。

## 本轮同时修正的缺陷

Mouse Dock Pro（00A4）的电量优化器原先按 `0x93/0x13` 与 `0x08/0x0B` 发命令——那是
Smart Illumination 与 Time-to-Dim。bundle 与 `protocols.json` 都表明电量优化器是
`0x92/0x12`（1 字节，bit7=启用、低 7 位=百分比）和 `0x88/0x08`（2 字节：
`profileId, enabled`）。已改为正确命令与解析。

AW BLE 自动关机改回“档位索引”：`0309/AudioAWKittyBLE.*.js` 里同时存在两套实现，
基类 `AudioAWKittyBLE` 用原始分钟（`periodSec:60*data[0]`），而派生类 `AudioAWBLE`
覆盖为索引（`case 1:5 … case 5:60`，写入按 10/20/40/50 分钟分档）。本项目的六款
PID（0309/0530/0534/0562/057E/057F）正好等于该 bundle 的 `[1328,1332,777,1378,1406,1407]`
列表，走的是派生类，所以 `0x2C/0xAC` 必须写索引，读回再映射成 0/5/15/30/45/60。
命令字节本身（0x2C/0xAC；勿扰 0x27/0xA7）已与 bundle 核对一致。

BlackShark V3 Pro 游戏/语音写入的读回命令仍用旧类 `0x5C`，而实际读类是 `0xE5`；
写入前的基线和写入后的校验都会拿不到应答，导致保存必然失败。已改为
`BlackSharkV3ProProtocol.GameChatReadClass`，并加了服务级回归测试。

## 音频设备震动能力横向审计（2026-12-13）

判据：设备 bundle 里存在独立的震动控制命令，且硬件确有震动单元。仅按
“bundle 里出现 haptic 字样”会把共享 UI 代码算进来，因此逐个核对了设备类、
命令元组和响应解析。

| 设备 | Bundle 证据 | 当前状态 |
|---|---|---|
| Nari Ultimate（051A） | AudioAvnera `getHapticsControl` / `setHapticsControl`，`0x04/0x02` 类，载荷 `enabled + 16-bit intensity` | 已实现（Avnera65） |
| Kraken V3 Pro（052D） | AudioNXP `get[0x40,0x8B]` / `set[0x40,0x8A]`，载荷 `enabled + intensity byte` | 已实现（NXP）；软件上限仍待抓包确认 |
| Kraken V3 HyperSense（0533） | AudioKrakenDevice `get [0x60,0x8B]` / `set [0x60,0x8A,0x01,enabled,intensity]`，第 36 字节为字节和校验；响应 `0x61/0x8B`，`data[4]=enabled`、`data[5]=intensity`；Synapse 默认 `enabled=true, intensity=2`，硬件滚轮分档 0/1-2/3-5/6 | 本轮已实现 |
| Kraken V4 X Sensa HD Haptics（059F） | `rzDevice40BillieT3H` 使用独立 HID 接口 `claimInterface=4` 的 Interhaptics 通道：mode set/get、stream frame、gain set，均带自己的 report id/长度/命令字 | 未实现；不能复用主音频 64 字节通道 |
| Kraken BT / Kitty BT（0309/0530/0534/0562/057E/057F） | AudioAWKittyBLE `Get Haptic Level` / `Set Haptic Level`，`0x54/0xD4`，档位 0..6 | 已实现（AW BLE） |
| Sensa HD Haptics 配件（0F45/0F6D） | 独立配件类，mode/intensity/gain/perception/transient/signal gain | 已实现（HapticsAccessory） |

结论：本地雷云报文中，耳机类带震动模块的型号只有上述几组；除 059F 的独立
Sensa HID 接口外，没有发现其他“有硬件、有雷云命令、OpenSynapse 完全没入口”
的震动设备。059F 需要单独枚举并打开 `MI_04`/Sensa collection，再实现
Interhaptics 的 mode/gain 帧；它与主音频控制不是同一条 HID 通道，不能在本轮
用现有 `RazerHeadsetAudioService` 糊上去。

0533 的实现落在：

- `src/OpenSynapse.Windows/Protocols/RazerKrakenBaseProtocol.cs`：37 字节帧、
  `0x60/0x8B` 读、`0x60/0x8A` 写、字节和校验、0..6 强度校验。
- `src/OpenSynapse.Windows/Devices/RazerHeadsetAudioService.KrakenBase.cs`：
  仅对 0533 读取和写入，并在写入后回读比对。
- `src/OpenSynapse.App/ViewModels/RazerHeadsetAudioViewModel*.cs`：能力位、
  Haptics 卡片、0..6 上限、配置保存/回滚。

同判据下仍开放的非震动缺口仍是本文前面的充电灯效/颜色、小键盘 Profile 指示灯、
经典单色背光、Mug Holder、老款单字节 DPI 和 052D 触感量程。它们各自需要
对应 bundle 或抓包证据，不能靠猜测补。

## 11. 第二轮横向复核（2026-12-13）

复核范围：338 个本地 bundle、`device-definitions.json`、`product-capabilities.json`、
`docs/MIDDLEWARE_DEVICE_PROTOCOLS.md` 的 33 个命令 profile，以及现有 Service /
ViewModel 的实际入口。

证据强度先说明：`product-capabilities.json` 和命令 profile 来自静态文本分析，
“命令出现在表里”不等于设备实际调用；本节只把 bundle 中有明确设备类、端点或
调用点的项列为确认缺口，其余仍标为待抓包。

### 11.1 新确认的模块缺口

| 设备 | 缺口 | 本地证据 | 现状 |
|---|---|---|---|
| Kraken V4 Pro（0567/0568） | OLED 音频控制器整块未接：command dial active mode / mode state / mode order、OLED 亮度、回首页时间、语言、熄屏时间、首页项、动画/图片状态、屏保、音量/音频表、系统信息、滚轮方向、低电量提醒、低功耗模式 | `0567/9601.2613137d9149010485b3.js` 有完整 class `0x17` 命令和参数布局；`RazerOledProtocol` 只覆盖亮度、语言、熄屏时间、首页项、屏保读取、动画读取、图片写入、音量等一部分，缺 time-to-home、动画写入、图片读取、屏保写入、系统信息、音频表、低电量读取、低功耗模式和拨盘模式顺序；`ProbeOledAsync` 只对 `DeviceCategory.Keyboard` 开放，耳机页面没有入口 | 未实现 / 协议未补齐 |
| Wireless Control Pod（0566） | OLED 只做了亮度、滚轮方向、低电量百分比；语言、回首页时间、熄屏时间、首页项、屏保、动画/图片状态等未暴露 | `RazerControlPodAccessoryService` 只调用 `0x17:0x83/0x03`、`0x8C/0x0C`、`0x92/0x12`；bundle 和 P5 命令 profile 有其余 class `0x17` 命令 | 部分实现 |
| Hanbo AIO（0F35） | 灯效未接；风扇/水泵曲线服务已实现但 UI 无入口；CPU/GPU 温度仍固定为 null | `RazerChromaStandardService.Discovery.cs` 把 0F35 映射成 `None`，`ChromaProfileApplier` 排除它；`RazerThermalAccessoryService` 有 `ReadHanboCurveAsync` / `SetHanboCurveAsync`，`RazerThermalAccessoryViewModel.ShowTemperatures` 固定 `false` 且没有曲线控件；P8 命令 profile 有 class `16` 灯效读写 | 部分实现 / 未实现 |
| Core X V2（0F51） | 灯效写入没有回读 | 支持文档已标注；P10 命令 profile 有 `16:131/133/136` 读命令，当前实现只写不读 | 回读缺失 |

### 11.2 已排除或不能算作“漏做”的项

- **Kraken V3 Pro（052D）**：`RazerNxpSerialDiscovery`、`RazerNxpHeadsetService` 和
  `RazerHeadsetChannelCatalog` 已经接好 NXP 串口路径，设备会显示音频页；之前
  `SUPPORTED_DEVICES.md` 的“Not shown: serial audio transport not implemented”
  是过时描述，本轮已修正。触感强度上限也已按 bundle 改为 0..6。
- **Audio Mixer（053E）**：当前 HID 子集只做 firmware/serial/device mode/brightness/
  channel mute/mic mute。fader 值来自 report 9，是只读状态；routing 和 EQ 是否
  能通过 HID 写，本地 bundle 没有给出和 `RazerMixer053EProtocol` 同级的明确帧。
  这不是漏做，而是尚未证实的写入能力，不能按共享音频命令外推。
- **Aether IoT（030D/030E/030F/0310/0316/0317）与 Key Light（030C）**：走
  `rzIoT` 网络端点，不是 HID；当前整类未实现，工作量和协议边界都远大于单个
  “模块缺入口”项。
- **030A（支持文档标为 ASRock Chroma 主板，本地命令表却把 bundle 名称写成
  RAZER CHROMA ADDRESSABLE RGB CONTROLLER）**：走厂商原生/通道端点，不是
  标准雷蛇 HID；整类未实现，且名称本身有冲突，先不据此改代码。
- **Barracuda（053C）**：没有本地 bundle 证据，当前不显示，不能凭型号猜协议。
- **Kraken 7.1 / 7.1 Chroma / 7.1 V2（0501/0504/0506/0510）**：当前只有灯效；
  本地没有对应音频控制 bundle，不能把其他 Kraken 的命令套上去。
- **BLE 身份 0578 / 101D / 0589**：这些是同一物理设备的 BLE 身份，当前只显示
  USB/2.4 GHz 路径；属于 BLE 音频通道未实现，不是设备功能缺入口。
- **Seiren Emote（0F1B）的 8x8 矩阵**：`0F1B` bundle 没有 frame 命令，
  支持文档已明确不暴露，属于证据不足而不是漏做。
- **原生 ripple**：`RazerHidLightingEffect.SoftwareRipple` 已用软件帧覆盖；
  `set_ripple_effect` 只是 OpenRazer 的原生效果入口，不等于雷云本地报文缺口。
- **宏录制 LED、Mode Modifier**：前文已核对，雷云不通过 LED 7 暴露或纯用户态，
  不算缺口。

### 11.3 结论

与“影鲛/海妖震动模块”同级的“有独立硬件模块、雷云有入口、OpenSynapse 完全没接”
的项，本轮只新增两个：

1. **Kraken V4 Pro 的 OLED 音频控制器（0567/0568）**：命令布局在 bundle 里完整，
   `RazerOledProtocol` 可复用一部分，但 time-to-home、动画写入、图片读取、屏保
   写入、系统信息、音频表、低电量读取、低功耗模式和拨盘模式顺序仍要补；耳机页
   也还没有入口。它比 059F 更接近可落地，但仍不是只接一根线。
2. **Wireless Control Pod 的 OLED 高级设置（0566）**：同样是 class `0x17`，
   当前只暴露了三个最安全的单字节命令。

Hanbo 0F35 的灯效和曲线 UI 是“部分实现”，059F Sensa 是“独立端点未实现”。
其余项目要么是整类未支持（Aether/ASRock），要么是证据不足（充电灯效、经典
单色背光、Mug Holder、老款 DPI、053E routing/EQ），不能在没有报文的情况下
凭命令名补。

## 12. 第三轮：独立硬件模块横向复核（2026-12-13 补充）

本轮把“独立硬件模块”这一判据重新收紧：设备 bundle 里必须有**独立端点、独立命令类
或独立区域**，雷云 UI 有实际读写入口，当前代码完全没接；仅在共享 UI 里出现的
字符串、只读状态、Windows 音频端点能力不计入 HID 缺口。

### 12.1 确认缺口

| 设备 | 缺口 | 本地报文证据 | 当前代码 |
|---|---|---|---|
| Kraken V4 Pro（0567/0568） | OLED 音频控制器 | `AudioBillieT1Wired` / `AudioBillieT1Dongle`：64 字节 report id `2`，`report[2]=0x60`，`report[7]=0x17`，`report[8]=command`，载荷从 `report[9]` 开始；亮度、回首页时间、语言、熄屏、首页项、屏保、系统信息、音频表、拨盘模式都在 class `0x17` | `KrakenOled` 只创建了 ViewModel，未在 `HeadsetAudioPanel.xaml` 绑定，且错误复用只找 91 字节 feature HID 的 `RazerControlPodAccessoryService` |
| Kraken V4 Pro（0567/0568） | 触感 / Audio-to-Haptics | 同 bundle：`_createDataSendHaptics` 使用 64 字节 report id `2`、`report[2]=0x60`、`report[7]=22`、`report[8]=95`，载荷从 `report[10]` 开始，第 45 字节为字节和；命令含 Get/Set Haptics Intensity、Mode、Perception Volume、A2H Profile、BandThreshold、BandFrequency、Band Volume、streaming | `ValkyrieCapabilities` 不含 `Haptics`；`ApplyHapticsAsync` 对 Billie64 落到 `!IsFeature91 ? Task.CompletedTask`，写入是空操作 |
| Wireless Control Pod（0566） | OLED 高级设置 | 0566 走 Layla BLE（service `0000fd65-...`、write `416d0000-...`、notify `416d0001-...`），不是 65/91 字节 feature HID；bundle 的 class `0x17` 命令完整 | `RazerControlPodAccessoryService.ConnectAsync` 只找 91 字节 feature HID；`RazerAccessoryBodyViewModel` 明确 `ControlPod = null`，现有 OLED 控件不可达 |
| Kraken V4 X Sensa HD（059F） | 独立 Sensa HD 触感端点 | `rzDevice40BillieT3H` 创建独立 `sensaEndpoint`，`claimInterface=4`，有自己的 report id/长度/命令：mode set/get、stream frame、gain set | 主音频 64 字节 report-2 通道不覆盖；当前无独立 HID 枚举与打开逻辑 |
| Hanbo AIO（0F35） | 灯效、CPU/GPU 温度 | `Elsa_MW` manifest，`runtimeData.isChromaDevice=true`，6 个端口和 CPU/GPU/TEMP 字段；灯效走 Elsa 独立通道 | `RazerChromaStandardService.Discovery.cs` 把 0F35 映射为 `RazerChromaChannel.None`，`ChromaProfileApplier` 排除；`ShowTemperatures` 固定 `false`。风扇/水泵曲线已接，灯效和温度仍未接 |
| Core X V2（0F51） | 灯效回读 | P10 命令 profile 有 class `16` 的 `131/133/136` 读命令 | 当前只写不读 |
| Blade 18（02C7） | VC LED（region 38） | `rzDevice25LedMatrixBlade2`：`getVcLedState() => getBrightness(0, 38)`，`setVcLedState()` 同样写 region 38；功能标志 `hasVCLed` | 代码没有 region 38 / VC LED 入口 |

### 12.2 已排除，不属于 HID 缺口

- **Kraken V4 Pro 的侧音**：059F 的 `sideToneSupportType=simpleService` 走
  `simpleSetSidetoneVolume`，即 Windows 音频端点服务；0574/058C 的
  `sideToneSupportType=rzDevice` 走雷蛇私有 `rzDevice` DLL；都不是可以通过本地
  HID 报文复刻的命令。05B6 走 `rzDevice25ValkyrieT3` 的 class `0x18`，当前已实现。
- **音箱的 `useControlPod`**：7 款音箱的实体控制盘通过 mapping engine 产生
  `ControlPodInput` 事件，设置值本身仍走音量/低音/输入源 HID 命令；当前没有
  “控制盘按键重映射”入口，但这不是一个缺失的硬件设置，且没有独立 HID 配置帧。
- **`useHardwareBassBoost`**：Leviathan V2 / Nommo V2 的低音已走
  `RazerAudioFeatureProtocol` 或 `LeviathanV2XAudioService`；Mako/Mako X 走
  Joliet 的 `0x08/0x87`、`0x08/0x07`，已接。
- **`calibrationInterfaces`**：57 款鼠标的表面校准已由
  `RazerProximitySensorProfiles`、`RazerSurfaceCalibrationClient` 和
  `SurfaceCalibrationViewModel` 覆盖。
- **`inputMonitoring`**：是 mapping engine 的输入统计/热图回调，不是设备设置。
- **`supportIndicatorLed`**：`RazerHidDeviceViewModel` 已有 Indicator LED /
  HyperPolling Indicator 的读写页面；00C2、02B3 都可走通用路径。
- **`useNewKnobModeSetting`**：`RazerKnobProtocol.GetModeTable` 已包含 02C4
  （Pro Type Ergo）和 028D/02B3。
- **`hasModeSwitchSlider`**：02D8 的 `getModeSwitchSliderStatus()` 只读
  PC/BIOS/Mac 状态，没有写入命令，不是用户设置。
- **`startupAnimationControlFWVersion`**：02C5/02C6/02C7/02E0/02E1 的启动动画
  已在 `BladeDisplayTelemetryReader` / `BladeWorkspace` 完整读写。
- **`useSeperateChromaInterface` 的 17 款音频设备**：现有
  `RazerHidSpecialLightingService`、音频服务 lighting 能力和
  `RazerMakoXChromaService` 已覆盖其中绝大多数；本轮没有发现“flag 为 yes 但完全
  没有灯效入口”的设备。共享 flag 本身不等于缺失，剩余款仍以实际灯光页为准。
- **`sideToneSupportType` 的 0574/058C/059F**：见上，传输不在 HID。

### 12.3 仍然只能等报文

- 充电灯效/颜色（9 款无线鼠标 + BlackWidow V3 Pro）：没有本地 bundle 证明
  `0x03/0x10` 与颜色组合适用于这些 PID；不能把 Mouse Dock V2 Pro 00F1 的命令外推。
- 经典单色背光（010D/010E/0113/0118/011A/011B/011C/0201/0202）：没有本地 bundle，
  `bw_set_static` / `bw_set_pulsate` 的 class/id 与亮度映射未知。
- Mug Holder 0F07：没有 bundle，杯垫在位应答位置未知。
- 老款单字节 DPI（0013/0015/001F/0020/002E/0036/0037/0038/0041）：同一字节不可能
  同时适配 1800/4000/5600/6400 的最大 DPI，必须抓包确认缩放规则。
- Audio Mixer 053E 的 routing/EQ：当前 bundle 没有给出与
  `RazerMixer053EProtocol` 同级的明确 HID 写入帧，不能按共享音频命令外推。

### 12.4 修复顺序

1. 0567/0568：先做 Billie 64 字节 OLED + 触感，移除错误的 91 字节
   `RazerControlPodAccessoryService` 接线，再在耳机页加入 OLED 卡片。
2. 059F：独立 Sensa HID 端点与 mode/gain/stream 帧。
3. 0566：Layla BLE 的 class `0x17` OLED，不要复用 feature HID 服务。
4. 0F35：Elsa 灯效与温度；先确认 manifest 的端口/温度字段与现有 Elsa 解析器。
5. 0F51：补灯效回读。
6. 02C7：补 VC LED region 38。

## 13. 第四轮：震动 / Sensa 同类设备复核（2026-12-13）

这一轮按“设备 bundle 里有独立硬件模块、独立命令入口或独立页面，而当前代码
没有入口”重新检查，不把共享基类里出现的 `setHaptics...` 字符串直接算作缺口。
判断顺序是：设备 profile 是否有该硬件 → 是否有实际调用点 → 当前代码是否有
可到达的读写入口。

### 13.1 已覆盖的震动设备

| 设备 | 本地证据 | 当前状态 |
|---|---|---|
| Nari Ultimate 051A | AudioAvnera 65 字节族的 `getHapticsControl` / `setHapticsControl` | 已覆盖 `RazerAvneraHeadsetService`，UI 为 0–100 强度 |
| Nari 051C / 051E | 与 051A 共享 AudioAvnera bundle，但硬件没有 HyperSense 单元 | 不显示 Haptics，属于正确行为，不是缺口 |
| Kraken V3 Pro 052D | AudioNXP 的 `40:8B/40:8A` | 已覆盖 `RazerNxpHeadsetService` |
| Kraken V3 HyperSense 0533 | KrakenBase37 的 `60:8B/60:8A` | 已覆盖 `RazerHeadsetAudioService.KrakenBase` |
| Kraken V4 Pro 0567/0568 | Billie 64 字节 report 2 的 `16:5F`，36 字节载荷，第 45 字节校验 | 已覆盖 `RazerBillieHapticsProtocol` 与 `RazerValkyrieHeadsetService.BillieFeatures`；写入后回读 |
| Kraken BT / Kitty BT 0309/0530/0534/0562/057E/057F | AudioAWKittyBLE 的 `54:D4` | 已覆盖 `RazerAwBleHeadsetService` |
| Freyja 0F45 / Soma 0F6D | Interhaptics 91 字节 class `16` 的 mode/intensity/gain/perception/transient/signal | 已覆盖 `RazerHapticsAccessoryService` |

0567/0568 的 OLED 基础通道也已从错误的 91 字节 Control Pod 服务改为 64 字节
Billie 通道。`RazerKrakenOledService` 通过 `RazerHeadsetAudioTransport.Billie64`
连接，`HeadsetAudioPanel.xaml` 已绑定 `KrakenOled`。当前 OLED 仅开放亮度、
语言、回首页时间、熄屏时间、首页项和屏保；滚动方向、低电量提示、拨盘模式、
系统信息、音频表和动画/图片状态仍未开放。0568 的 bundle 中能看到滚轮方向和
低电量相关入口，但提取出的 0567 主 bundle 没有足够明确的帧布局，不能凭命令名
猜测。

### 13.2 新发现的确认缺口

| 设备 | 缺口 | 本地证据 | 当前代码 | 结论 |
|---|---|---|---|---|
| Razer Marci / Soma Pro（0F66） | Sensa HD 触觉整块没有入口 | `0F66/main.7496a06c8540c05c0ee5.js` 的设备 profile 为 `category:"CHAIR"`、`isSensaDevice:true`，配置里有 `audioHapticIntensity` 和 4 个 region；`3487.0b3fd9ec7e92325a1bd6.js` 实际调用 `rzDevice.setHapticsControl(...)` 和 `setHapticsPerceptionVolume(...)` | `RazerHeadsetAudioViewModel.Feature91Capabilities` 没有 `Haptics`；`RazerAccessoryBodyViewModel` 只给 0F45/0F6D 创建 `RazerHapticsAccessoryViewModel` | 真实缺口，且不是 0F45/0F6D 的同一入口。0F66 的 `setHapticsControl` 在 bundle 中只有调用点，定义位于共享/原生 `rzDevice` 桥，当前提取物没有可直接照抄的 HID 命令帧；不能用 0F45 的 class `16` 表直接外推，下一步需要定位共享模块或抓一次 HID 报文 |
| Kraken V4 X Sensa HD（059F） | 独立 `sensaEndpoint` 未实现 | `059F/rzDevice40BillieT3H.c101caba4ee6503e56fd.js`：`sensaClaimInterface=4`，独立 `hid.write/hid.read`，mode get/set、stream frame、gain 帧 | 主音频使用 `Mxic64`，没有接口 4 的枚举与打开 | 已知缺口，协议完全可从 bundle 复刻，但需要单独 transport 与 UI |

### 13.3 其他非震动模块缺口

以下表格记录的是修复前的审计快照；0566、0F35 和 02C7 的最终状态见 §15。

| 设备 | 缺口 | 当前状态 |
|---|---|---|
| Wireless Control Pod 0566 | class `0x17` OLED 高级设置不可达 | `RazerControlPodAccessoryService` 只走 91 字节 feature HID；`RazerAccessoryBodyViewModel` 仍为 `ControlPod = null`，0566 的 Layla BLE 通道没有接入 |
| Hanbo AIO 0F35 | 灯效、CPU/GPU 温度没有入口 | 风扇/水泵和曲线服务已实现，`ShowCurve` 已为 true；`ShowTemperatures` 仍固定 false，`0F35` 仍映射为 `RazerChromaChannel.None`，`ChromaProfileApplier` 排除它 |
| Blade 18 02C7 | VC LED（region 38） | bundle 的 `rzDevice25LedMatrixBlade2` 使用 `getBrightness(0, 38)` / `setVcLedState()`，当前代码没有 region 38 入口 |
| Core X V2 0F51 | 灯效回读 | 已补 `LedMatrix` 的 `0F:82` 回读并加测试，当前不再算缺口 |

### 13.4 结论

“影鲛震动模块”同类里，当前唯一完全没有入口的耳机类设备仍是 **059F**；
这次新增的 **0F66 Razer Marci / Soma Pro** 不是耳机，但它是独立 Sensa HD
触觉椅，bundle 的硬件标志和 UI 调用都成立，属于同一类“有硬件、有雷云入口、
OpenSynapse 没接”的缺口。其余出现 `setHapticsIntensity` / `Haptic` 字样的
056B、0574、0576、0579、057C、0587、058C、0593、05A2 等，是共享音频基类或
设备 profile 的通用能力，不能仅凭字符串判定有震动单元，暂不作为缺口。

修复顺序应调整为：

1. 0F66：先定位 `setHapticsControl` 的共享/原生实现或抓 HID，再决定能否复用
   `RazerHapticsAccessoryProtocol`；不能直接猜命令。
2. 059F：独立 Sensa 端点（mode/gain/stream），transport 与 UI 一并做。
3. 0566：Layla BLE 的 class `0x17` OLED；当前 `ControlPod = null` 是最直接的
   不可达点。
4. 0F35：先接 Elsa 灯效与温度，再补曲线页入口。
5. 02C7：VC LED region 38。

## 14. 第五轮：全部 bundle 特性表横向审计（2026-12-13）

前四轮主要按“已知硬件模块”逐类追查。这一轮改为先建立雷云自己的特性全集，
再对全部本地 bundle 做一次闭包检查，避免只盯着已经出问题的设备。

### 14.1 范围与判据

- 本地 bundle 共 337 个设备 profile；与 `docs/SUPPORTED_DEVICES.md` 中已接管的
  PID 交集为 298 个。
- 设备 profile 的权威特性表是 `deriveDeviceFeatures`，共 28 个键：
  `isObm`、`isBattery`、`isSidePanel`、`isChromaDevice`、`hasLayoutSwitch`、
  `noGameModeHardwareKey`、`hasColorProfiles`、`hasCustomPerformance`、
  `hasGPUmode`、`hasSystemTrackpad`、`hasAdapterWattageLevel`、
  `isNvidiaOverclockUISupported`、`isBalancedDCSupported`、`readSystemBattery`、
  `usePerformanceMaximumPowerNotificationTitle`、`hasVCLed`、`functionLighting`、
  `alwaysShowNativeDisplayMode`、`hasPortraitColorProfiles`、
  `supportsNVControlPanelSetting`、`startupAnimationControlFWVersion`、
  `onBatteryBatterySaver`、`thxv4spatialdriverneeded`、`thxProductID`、
  `patternAudioName`、`getBatteryOptimizerFromFW`、`persistentInHardware`、
  `thxAudioClientAppName`。
- 另外单独核对 `runtimeData` 中的硬件标志：`isSensaDevice`、`hasVCLed`、
  `isCamera`、`useBle`、`supportsStandbyMode`、`isMultiPairingDevice` 等。

### 14.2 28 项特性逐项结论

| 特性 | 结论 | 依据 |
|---|---|---|
| `isObm` / `persistentInHardware` | 已实现 | 板载 Profile、宏、按键表均有读写入口 |
| `isBattery` / `readSystemBattery` | 已实现 | 鼠标/键盘/耳机电池页与 Blade 系统电池 |
| `isChromaDevice` | 已实现 | Chroma 标准服务、Studio、Quick Effects |
| `hasColorProfiles` | 已实现 | `WindowsBladeDisplayColorController`、`WindowsDisplayColorProfiles` |
| `hasPortraitColorProfiles` | 已实现 | `PortraitDisplayColor`、`WindowsBladeDisplayColorController` |
| `hasCustomPerformance` | 已实现 | Blade 性能模式与自定义档 |
| `hasGPUmode` | 已实现 | `WindowsDedicatedGpuMode` |
| `hasSystemTrackpad` | 已实现 | `BladeTelemetryReader.LegacySettings` 的 Touchpad get/set |
| `hasAdapterWattageLevel` | 已实现 | Blade 电源适配器瓦数遥测 |
| `isNvidiaOverclockUISupported` | 已实现 | `NvApiGpuClockOffset`、`BladeGpuOverclockCard` |
| `isBalancedDCSupported` | 已实现 | `BladePerformanceMode.BalancedDc` 与电源模式映射 |
| `alwaysShowNativeDisplayMode` | 已实现 | `CapabilityIds.NativeDisplayModeGet/Set` |
| `startupAnimationControlFWVersion` | 已实现 | `BladeDisplayTelemetryReader` / `BladeWorkspace` |
| `hasLayoutSwitch` | **未接 UI** | 02CD 声明 true；`BladeKeyboardLayoutProtocol` 已存在但全仓库无调用点 |
| `hasVCLed` | **未实现** | 仅 02C7 声明 true；代码无 region 38 入口 |
| `supportsNVControlPanelSetting` | **未接** | 02C6/02C7/02E0/02E1 声明 true；这是 NVIDIA 控制面板页面，不是 HID 命令 |
| `functionLighting` | 无设备声明 true | 28 项派生逻辑存在，但 337 个 profile 中没有任何 `functionLighting:!0` |
| `onBatteryBatterySaver` | 无设备声明 true | 同上，只有派生代码，没有真实 profile |
| `getBatteryOptimizerFromFW` | 无设备声明 true | 同上 |
| `thxv4spatialdriverneeded` | 无设备声明 true | THX 走组件安装与应用内开关，不是 HID |
| `isSidePanel` | 不构成缺口 | 依赖 `wristrestConnected` 存在；028D 等实际值为 false |
| `noGameModeHardwareKey` / `usePerformanceMaximumPowerNotificationTitle` | 否定项 | 不产生用户设置 |
| `patternAudioName` / `thxProductID` / `thxAudioClientAppName` | 元数据 | 用于枚举音频端点/THX 组件，不是控制能力 |

`runtimeData` 复核结果：

| 标志 | 声明 true 的已支持设备 | 结论 |
|---|---|---|
| `isSensaDevice` | 0567、059F、0A4C、0F45、0F66、0F6D | 0567/0F45/0F6D 已覆盖；0A4C 有独立 Interhaptics 强度与 Audio-to-Haptics，当前只有基础震动，属缺口；059F、0F66 为缺口 |
| `hasVCLed` | 02C7 | 缺口 |
| `useBle` | 0309、0530、0534、0566 | 前三个已有 BLE 页；0566 的 OLED 不可达 |
| `supportsStandbyMode` | 0F64、0F66、0F6D | 设备电源状态字段，不是独立用户设置 |
| `isCamera` | Kiyo 0E03/0E05/0E06/0E0A/0E0B/0E0C | 已通过 Razer 相机 DLL 支持 |
| `isMultiPairingDevice` | 29 款 | 双模/多设备配对已有 `RazerDualDongleCatalog` 与切换入口 |

### 14.3 本轮补齐的帧证据

#### 0F66 Razer Marci / Soma Pro

`rzDevice25MarciT1` 的触觉不是 `setHapticsControl`（那是旧 Kraken/NXP/Avnera
类的方法，Marci 继承链里没有定义，调用点失败会被 `console.warn` 吞掉）。
Marci 实际走 Interhaptics：

- Report ID `0x10`（16），总长 91 字节；
- 帧：`[0]=0x10`，`[1]=0`，`[2]=transaction(0..0x1F)`，`[3..5]=0`，
  `[6]=dataSize`，`[7]=class(0x16)`，`[8]=command`，`[9..]=payload`，
  `[89]=checksum`，`[90]=0`；
- 校验：`XOR report[3..59]`（原始模块 `_calculateChecksum` 对 payload `[2..58]` 异或），
  不是 0F45/0F6D 的标准 91 字节校验。

class `0x16` 命令与现有 `RazerHapticsAccessoryProtocol` 完全一致：
mode get/set `0x87/0x07`、intensity `0xA5/0x25`、gain `0x88/0x08`、
perception `0x89/0x09`、transient `0x8A/0x0A`、signal `0x8B/0x0B`、
band `0x8C/0x0C`、stream `0x0E`。身体分区为
`all=0, chest=340, waist=325, rightLeg=126, leftLeg=226`，强度档位
`0/17/33/50/67/83/100`。

结论：命令表可直接复用，**只需要为 0F66 换 envelope**（report ID 16 +
Marci 校验），再把 headset 的 `_hasHaptics` 与写路径接上。不需要重写协议表。

#### 0566 Razer Wireless Control Pod

0566 的 OLED 走 Layla BLE（service `fd65`、write `416d0000-...`、
notify `416d0001-...`），class `0x17`；不是 91 字节 HID feature report。
现有 `RazerLaylaProtocol` / `RazerLaylaService` / `RazerBleSession` 可直接复用。

当前 `RazerControlPodAccessoryProtocol` 的命令号与 0566 实际值有 5 处错位：
语言 `0x85` 应为 `0x89`、熄屏时间 `0x86` 应为 `0x85`、首页项 `0x8D` 应为 `0x88`、
屏保 `0x96` 应为 `0x8F`、低电量 `0x92` 应为 `0x8D`。直接复用会把设置写到错误
字段，必须使用 0566 专用命令表。

最小接入：`RazerLaylaOledProtocol`（class `0x17` 常量与帧）+
`RazerLaylaService` 的 OLED 读写 + `RazerLaylaViewModel` 的 OLED 属性与
`RazerLaylaPanel` 的 OLED 卡片。`0x94` 图片 GUID 的 22 字节 payload 会超过
默认 MTU，首版不做；`0x84` 回首页时间是 0/5/10/15/20 秒枚举，不是分钟。

#### 059F Kraken V4 X Sensa HD

独立 Sensa 端点：`claimInterface=4`，report id 2，input report id 1，
64 字节。mode set/get `[2,5,0,tx,7,mode]` / `[2,4,0,tx,0x87]`；
gain set `[2,9,0,tx,8,mode,bodyLo,bodyHi,gainLo,gainHi]`（16 位小端）；
stream `[2,4+len,0,tx,0x0E,...]`，单帧最多 59 字节。

#### 0A4C Razer Wolverine V3 Pro

手柄 profile 明确 `isSensaDevice:!0`，并带独立的
`hapticIntensity` / `audioHapticIntensity`（含 `enableAudioToHaptics`）字段。
实际命令是完整的 Interhaptics class `0x16`，与 0F45/0F6D 同一张表：

| 功能 | Get | Set |
|---|---:|---:|
| Mode | `0x87` | `0x07` |
| Intensity | `0xA5` | `0x25` |
| Gain | `0x88` | `0x08` |
| Perception | `0x89` | `0x09` |
| Transient | `0x8A` | `0x0A` |
| Signal gain | `0x8B` | `0x0B` |
| Band volume | `0x8C` | `0x0C` |
| Equalization | `0x8D` | `0x0D` |
| Stream frame | — | `0x0E`（103 字节） |
| Motor feature | `0x8F` | — |
| Metadata length/content | `0x90` / `0x91` | — |

0A4C 走手柄自己的 91 字节 feature report（report id 4），现有
`RazerGamepadService` / `RazerFeatureReport.CreateRequest` 已经能发 class `0x16`。
因此这一项不需要新 transport；需要补协议命令、service 方法和手柄页的
“触觉强度 / 音频转触觉”卡片。现有“震动”只写 5–8 号马达的 scale，不覆盖
Interhaptics 强度与 A2H。

### 14.4 结论

全部 337 个本地 profile、298 个已接管 PID 的横向检查后，**没有发现新的设备
家族级缺口**。确认缺口为 6 项，且 0A4C、0F66 与 0566 现在都有完整帧证据：

1. 0A4C Wolverine V3 Pro：Interhaptics 强度 / Audio-to-Haptics（class `0x16`，
   手柄 91 字节 report 4）
2. 0F66 Marci / Soma Pro：Sensa HD 触觉（class `0x16`，report 16，Marci 校验）
3. 059F Kraken V4 X Sensa HD：独立 Sensa 端点（mode/gain/stream）
4. 0566 Wireless Control Pod：Layla BLE class `0x17` OLED
5. 0F35 Hanbo AIO：Elsa 灯效与 CPU/GPU 温度
6. 02C7 Blade 18：VC LED region 38

次要项：02CD Joro 的 `hasLayoutSwitch` 协议已存在但未接 UI；
02C6/02C7/02E0/02E1 的 `supportsNVControlPanelSetting` 是 NVIDIA 控制面板
入口，不是 HID 能力。两项都不影响本轮修复顺序。

修复顺序：

1. 0A4C：复用 `RazerHapticsAccessoryProtocol` 的 class `0x16` 载荷，套手柄
   envelope，补强度/A2H 与手柄页卡片。
2. 0F66：同一张表，新增 Marci envelope（report 16 + XOR `[3..59]`）与 headset UI。
3. 059F：独立 Sensa transport + 端点卡片。
4. 0566：Layla OLED 协议、服务、ViewModel、面板。
5. 0F35：Elsa 灯效与温度。
6. 02C7：VC LED region 38。

## 15. 修复完成状态（2026-12-13）

| # | 设备 | 能力 | 状态 | 主要入口 |
|---|---|---|---|---|
| 1 | 0A4C Wolverine V3 Pro | Interhaptics 强度 / Audio-to-Haptics | 已实现 | `RazerGamepadProtocol.Haptics.cs`、`RazerGamepadService.Haptics.cs`、手柄页触觉卡片 |
| 2 | 0F66 Marci / Soma Pro | Sensa HD 模式/强度/增益（report 16 + Marci 校验） | 已实现 | `RazerHeadsetAudioProtocol.Haptics.cs`、`RazerHeadsetAudioService.Feature91.cs`、音频页触觉卡片 |
| 3 | 059F Kraken V4 X | 独立 Sensa 端点（mode/gain/stream） | 已实现 | `RazerSensaHapticsProtocol.cs`、`RazerSensaHapticsService.cs`、音频页 Sensa 卡片 |
| 4 | 0566 Wireless Control Pod | Layla class 17 OLED | 已实现 | `RazerLaylaOledProtocol.cs`、`RazerLaylaService.Oled.cs`、Control Pod 面板 |
| 5 | 0F35 Hanbo AIO | Elsa LED 亮度（0x72/0x70）与 CPU/GPU 温度上报（0xC0/0x01） | 已实现 | `RazerThermalAccessoryProtocol.cs`、`RazerThermalAccessoryService.cs`、`RazerThermalAccessoryViewModel`、配件页亮度/温度/曲线卡片 |
| 6 | 02C7 Blade 18 (2025) | VC LED region 38（03:83/03:03） | 已实现 | `BladeLighting2023Protocol.cs`、`BladeDisplayTelemetryReader.cs`、Blade 页面均热板 LED 开关 |

02C7 的写入值按 02C7 bundle 的 `setVcLedState(1, enabled, 38)` 使用 1/0 状态字节，不是亮度百分比；读取使用 profile 0、写入使用 profile 1，均走 `keyboard-brightness.get/set` 的 03:83/03:03 帧。

0F35 的 CPU/GPU 温度使用 `rzDeviceElsa.getCPUGPUTemperature`：class `0xC0/0x01`、回复 `0xC1/0x02`，载荷为 `[cpu 整数, cpu 小数, gpu 整数, gpu 小数, 0]`。官方 helper 会把小数写入 `Uint8Array`，实际会被截断，因此这里按整数温度发送；温度来源复用现有 `IPerformanceMonitor`，与风扇曲线共用同一组传感器。

验证：`dotnet build OpenSynapse.slnx -c Debug --no-restore` 通过（0 警告 0 错误）；本轮定向测试 117 项全部通过，覆盖手柄触觉、Marci、Sensa、Layla OLED、Hanbo 灯效/温度、Blade VC LED 以及映射模式负缓存。

未改动的两项：

- **02CD Joro `hasLayoutSwitch`**：官方 bundle 只在启动时读取布局，若为 Mac 则静默写回 Windows（02:A4 读 / 02:24 写），没有用户开关。没有实机可验证，本轮不加入自动写入。
- **02C6/02C7/02E0/02E1 `supportsNVControlPanelSetting`**：这是 NVIDIA 控制面板入口，不是 HID 命令，不构成本项目的设备能力缺口。

仍然保留的非家族级边界：

- **0567/0568 Kraken V4 Pro 的 OLED 高级项**：亮度、方向、低电量、语言、回首页/熄屏时间、首页项和屏保已接；command dial mode/order、动画/图片状态、系统信息和音频表没有可靠的主 bundle 帧布局，未凭命令名猜写。
- **0F51 Core X V2 的灯效回读**：写入已实现，P10 命令 profile 有 `16:131/133/136` 读命令，但当前没有用户可感知的读回入口；属于可靠性缺口，不是整块能力缺失。
- **证据不足类**：充电灯效/颜色、经典单色背光、Mug Holder、老款单字节 DPI、053E routing/EQ、052D 触感量程；没有对应 bundle 或抓包，不能用其他型号的命令外推。
