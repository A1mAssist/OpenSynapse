# 支持设备

OpenSynapse 只为已连接且成功识别 Windows HID 端点和协议的设备创建页面。Razer Kiyo 相机系列（`1532:0E03`、`0E05`、`0E06`、`0E08`、`0E0A`、`0E0B`、`0E0C`）是例外：它的页面使用雷蛇相机 DLL，不走 HID。下表按设备类型分组，不按协议或目录来源分组。

当前表格共收录 389 个可识别设备 ID：鼠标 136、键盘 96、笔记本 50、耳机 40、音箱 8、麦克风 4、鼠标垫 8、显示器 2、配件 44、网络灯光桥 1。

每一行是一个可识别的设备 ID。没有说明的行使用该型号的标准控制集；有说明的行标注专用页面、额外能力、仅灯光、只读探针或备用接口。部分实体设备会暴露多个 PID，因此每个可识别 PID 都单独列出，方便直接对照设备管理器。

Chroma REST 是软件集成，不是设备，因此不放进下表。

## 鼠标

标准鼠标控制包括 DPI、轮询率、电量、灯光和板载映射；板载映射在设备回应按钮列表探测后显示，不支持的项目会自动隐藏。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| Razer Abyssus | `1532:0042` | — |
| Razer Abyssus 1800 | `1532:0020` | — |
| Razer Abyssus 2000 | `1532:005E` | — |
| Razer Abyssus Elite (D.Va Edition) | `1532:006A` | — |
| Razer Abyssus Essential | `1532:006B` | — |
| Razer Abyssus Lite | `1532:0074` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Abyssus V2 | `1532:005B` | — |
| Razer Atheris (Receiver) | `1532:0062` | — |
| Razer Basilisk | `1532:0064` | — |
| Razer Basilisk Essential | `1532:0065` | — |
| Razer Basilisk Mobile (Receiver) | `1532:00D4` | — |
| Razer Basilisk Mobile (Wired) | `1532:00D3` | — |
| Razer Basilisk Ultimate | `1532:0086` | — |
| Razer Basilisk V2 | `1532:0085` | — |
| Razer Basilisk V3 | `1532:0099` | — |
| Razer Basilisk V3 35K | `1532:00CB` | — |
| Razer Basilisk V3 Pro (Wired) | `1532:00AA` | DPI、轮询率、电量、灯光和板载映射；蓝牙连接时提供 BLE 页面 |
| Razer Basilisk V3 Pro (Wireless) | `1532:00AB` | DPI、轮询率、电量、灯光和板载映射；蓝牙连接时提供 BLE 页面 |
| Razer Basilisk V3 Pro 35K (Wired) | `1532:00CC` | — |
| Razer Basilisk V3 Pro 35K (Wireless) | `1532:00CD` | — |
| Razer Basilisk V3 Pro 35K Phantom Green Edition (Wired) | `1532:00D6` | — |
| Razer Basilisk V3 Pro 35K Phantom Green Edition (Wireless) | `1532:00D7` | — |
| Razer Basilisk V3 X HyperSpeed | `1532:00B9` | — |
| Razer Basilisk V4 HyperSpeed (Wired) | `1532:00EB` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Basilisk V4 HyperSpeed (Wireless) | `1532:00EA` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Basilisk V4 Pro (Wired) | `1532:00E2` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Basilisk V4 Pro (Wireless) | `1532:00E3` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Basilisk X HyperSpeed | `1532:0083` | — |
| Razer Cobra | `1532:00A2` | 通过中间件协议提供 DPI、轮询率和板载映射 |
| Razer Cobra | `1532:00A3` | — |
| Razer Cobra HyperSpeed (Wired) | `1532:00DA` | — |
| Razer Cobra HyperSpeed (Wireless) | `1532:00DB` | — |
| Razer Cobra Pro (Wired) | `1532:00AF` | — |
| Razer Cobra Pro (Wireless) | `1532:00B0` | — |
| Razer DeathAdder 1800 | `1532:0038` | — |
| Razer DeathAdder 2000 | `1532:004F` | — |
| Razer DeathAdder 2000 (read-only probe) | `1532:004D` | 只读探针：固件、序列号、DPI、轮询率和亮度 |
| Razer DeathAdder 2000 (read-only probe) | `1532:005F` | 只读探针：固件、序列号、DPI、轮询率和亮度 |
| Razer DeathAdder 2013 | `1532:0037` | — |
| Razer DeathAdder 3500 | `1532:0054` | — |
| Razer DeathAdder Chroma | `1532:0043` | — |
| Razer DeathAdder Elite | `1532:005C` | — |
| Razer DeathAdder Essential | `1532:006E` | — |
| Razer DeathAdder Essential (2021) | `1532:0098` | — |
| Razer DeathAdder Essential (White Edition) | `1532:0071` | — |
| Razer DeathAdder V2 | `1532:0084` | — |
| Razer DeathAdder V2 Lite | `1532:00A1` | — |
| Razer DeathAdder V2 Mini | `1532:008C` | — |
| Razer DeathAdder V2 Pro (Wired) | `1532:007C` | — |
| Razer DeathAdder V2 Pro (Wireless) | `1532:007D` | — |
| Razer DeathAdder V2 X HyperSpeed | `1532:009C` | — |
| Razer DeathAdder V3 | `1532:00B2` | — |
| Razer DeathAdder V3 HyperSpeed (Wired) | `1532:00C4` | — |
| Razer DeathAdder V3 HyperSpeed (Wireless) | `1532:00C5` | — |
| Razer DeathAdder V3 Pro (Wired) | `1532:00B6` | — |
| Razer DeathAdder V3 Pro HyperPolling (Wired) | `1532:00C2` | — |
| Razer DeathAdder V3 Pro (Wireless) | `1532:00B7` | — |
| Razer DeathAdder V3 Pro HyperPolling (Wireless) | `1532:00C3` | — |
| Razer DeathAdder V4 Pro (Wired) | `1532:00BE` | — |
| Razer DeathAdder V4 Pro (Wireless) | `1532:00BF` | — |
| Razer DeathAdder V4 Pro Carbon Fiber Edition (Wired) | `1532:00EF` | DPI、轮询率、电量和板载映射；无灯光 |
| Razer DeathAdder V4 Pro Carbon Fiber Edition (Wireless) | `1532:00F0` | DPI、轮询率、电量和板载映射；无灯光 |
| Razer Diamondback Chroma | `1532:004C` | — |
| Razer HyperFlux V2 | `1532:00CF` | 仅灯光 |
| Razer HyperPolling Wireless Dongle | `1532:00B3` | — |
| Razer Imperator 2012 | `1532:002F` | — |
| Razer Jugan | `1532:0063` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Krakoff | `1532:00DD` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Lancehead (Wired) | `1532:0059` | — |
| Razer Lancehead (Wireless) | `1532:005A` | — |
| Razer Lancehead Tournament Edition | `1532:0060` | — |
| Razer Lancehead Wireless (Receiver) | `1532:006F` | — |
| Razer Lancehead Wireless (Wired) | `1532:0070` | — |
| Razer Mamba 2012 (Wired) | `1532:0024` | — |
| Razer Mamba 2012 (Wireless) | `1532:0025` | — |
| Razer Mamba Chroma (Wired) | `1532:0044` | — |
| Razer Mamba Chroma (Wireless) | `1532:0045` | — |
| Razer Mamba Elite | `1532:006C` | — |
| Razer Mamba Hyperflux | `1532:0069` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Mamba Tournament Edition | `1532:0046` | — |
| Razer Mamba Wireless (Receiver) | `1532:0072` | — |
| Razer Mamba Wireless (Wired) | `1532:0073` | — |
| Razer Naga | `1532:0015` | — |
| Razer Naga 2012 | `1532:002E` | — |
| Razer Naga 2014 | `1532:0040` | — |
| Razer Naga Chroma | `1532:0053` | — |
| Razer Naga Classic Edition | `1532:0093` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Naga Epic | `1532:001F` | — |
| Razer Naga Epic Chroma (Wired) | `1532:003E` | — |
| Razer Naga Epic Chroma (Wireless) | `1532:003F` | — |
| Razer Naga Hex | `1532:0041` | — |
| Razer Naga Hex (Red) | `1532:0036` | — |
| Razer Naga Hex V2 | `1532:0050` | — |
| Razer Naga Left Handed Edition 2020 | `1532:008D` | — |
| Razer Naga Pro (Wired) | `1532:008F` | — |
| Razer Naga Pro (Wireless) | `1532:0090` | — |
| Razer Naga Trinity | `1532:0067` | — |
| Razer Naga V2 HyperSpeed (Receiver) | `1532:00B4` | — |
| Razer Naga V2 Pro (Wired) | `1532:00A7` | — |
| Razer Naga V2 Pro (Wireless) | `1532:00A8` | — |
| Razer Naga V3 Pro (Wired) | `1532:00E7` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Naga V3 Pro (Wireless) | `1532:00E8` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Naga X | `1532:0096` | — |
| Razer Orochi (Wired) | `1532:0048` | — |
| Razer Orochi 2011 | `1532:0013` | — |
| Razer Orochi 2013 | `1532:0039` | — |
| Razer Orochi V2 | `1532:00E0` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Orochi V2 (Bluetooth) | `1532:0095` | — |
| Razer Orochi V2 (Receiver) | `1532:0094` | — |
| Razer Ouroboros | `1532:0032` | — |
| Razer Pro Click (Receiver) | `1532:0077` | — |
| Razer Pro Click (Wired) | `1532:0080` | — |
| Razer Pro Click Mini (Receiver) | `1532:009A` | — |
| Razer Pro Click V2 (Wired) | `1532:00D0` | — |
| Razer Pro Click V2 (Wireless) | `1532:00D1` | — |
| Razer Pro Click V2 Vertical Edition (Wired) | `1532:00C7` | — |
| Razer Pro Click V2 Vertical Edition (Wireless) | `1532:00C8` | — |
| Razer Taipan | `1532:0034` | — |
| Razer Turret Mouse Xbox One Edition | `1532:0075` | DPI、轮询率、电量、灯光和板载映射 |
| Razer Viper | `1532:0078` | — |
| Razer Viper 8KHz | `1532:0091` | — |
| Razer Viper Mini | `1532:008A` | — |
| Razer Viper Mini SE (Wired) | `1532:009E` | — |
| Razer Viper Mini SE (Wireless) | `1532:009F` | — |
| Razer Viper Ultimate (Wired) | `1532:007A` | — |
| Razer Viper Ultimate (Wireless) | `1532:007B` | — |
| Razer Viper V2 Pro (Wired) | `1532:00A5` | — |
| Razer Viper V2 Pro (Wireless) | `1532:00A6` | — |
| Razer Viper V3 HyperSpeed | `1532:00B8` | Viper 专用页面：电量、DPI、轮询率、休眠和板载映射 |
| Razer Viper V3 Pro (Wired) | `1532:00C0` | — |
| Razer Viper V3 Pro (Wireless) | `1532:00C1` | — |
| Razer Viper V3 Pro SE (Wired) | `1532:00DE` | 00C0 的别名；Viper V3 Pro 专用控制 |
| Razer Viper V3 Pro SE (Wireless) | `1532:00DF` | 00C1 的别名；Viper V3 Pro 专用控制 |
| Razer Viper V4 Pro (Wired) | `1532:00E5` | DPI、轮询率、电量和板载映射；蓝牙连接时提供 BLE 页面；无灯光 |
| Razer Viper V4 Pro (Wireless) | `1532:00E6` | DPI、轮询率、电量和板载映射；蓝牙连接时提供 BLE 页面；无灯光 |
| Razer Basilisk Ultimate (Wireless) | `1532:0088` | — |

Naga V3 Pro（`00E7`/`00E8`）使用 Naga V2 Pro（`00A8`）协议。Viper V4 Pro 和 DeathAdder V4 Pro Carbon Fiber Edition 没有灯光。Viper V3 HyperSpeed 使用 Viper 专用页面，不使用标准鼠标布局。

## 键盘

标准键盘控制包括固件、序列号、电量、游戏模式、轮询率和灯光；设备不支持的项目会自动隐藏。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| BlackWidow Chroma V2 | `1532:0221` | — |
| Razer Anansi | `1532:010F` | — |
| Razer BlackWidow (Classic) | `1532:011B` | — |
| Razer BlackWidow 2019 | `1532:0241` | — |
| Razer BlackWidow Chroma | `1532:0203` | — |
| Razer BlackWidow Chroma (Overwatch) | `1532:0211` | — |
| Razer BlackWidow Elite | `1532:0228` | — |
| Razer BlackWidow Essential | `1532:0237` | — |
| Razer BlackWidow Lite | `1532:0235` | — |
| Razer BlackWidow Stealth Edition | `1532:010E` | — |
| Razer BlackWidow Tournament Edition 2014 | `1532:011C` | — |
| Razer BlackWidow Tournament Edition Chroma | `1532:0209` | — |
| Razer BlackWidow Ultimate 2012 | `1532:010D` | — |
| Razer BlackWidow Ultimate 2013 | `1532:011A` | — |
| Razer BlackWidow Ultimate 2016 | `1532:0214` | — |
| Razer BlackWidow V3 | `1532:024E` | — |
| Razer BlackWidow V3 Mini HyperSpeed (Wired) | `1532:0258` | — |
| Razer BlackWidow V3 Mini HyperSpeed (Wireless) | `1532:0271` | — |
| Razer BlackWidow V3 Pro 2.4 Ghz Wireless | `1532:025C` | — |
| Razer BlackWidow V3 Pro Wired | `1532:025A` | — |
| Razer BlackWidow V3 TK | `1532:0A24` | — |
| Razer BlackWidow V4 | `1532:0287` | — |
| Razer BlackWidow V4 75% | `1532:02A5` | — |
| Razer BlackWidow V4 75% Xbox 25th Anniversary Edition | `1532:02F0` | 键盘页面 |
| Razer BlackWidow V4 Low-profile HyperSpeed | `1532:02CC` | 键盘页面 |
| Razer BlackWidow V4 Low-profile Tenkeyless HyperSpeed | `1532:02D4` | 键盘页面 |
| Razer BlackWidow V4 Mini HyperSpeed (Wired) | `1532:02B9` | — |
| Razer BlackWidow V4 Mini HyperSpeed (Wireless) | `1532:02BA` | — |
| Razer BlackWidow V4 Pro | `1532:028D` | — |
| Razer BlackWidow V4 Pro 75% | `1532:02B3` | 键盘页面 |
| Razer BlackWidow V4 Tenkeyless HyperSpeed (Wired) | `1532:02D7` | — |
| Razer BlackWidow V4 Tenkeyless HyperSpeed (Wireless) | `1532:02D5` | — |
| Razer BlackWidow V4 X | `1532:0293` | — |
| Razer BlackWidow X Chroma | `1532:0216` | — |
| Razer BlackWidow X Tenkeyless | `1532:024F` | 键盘页面 |
| Razer BlackWidow X Tournament Edition Chroma | `1532:021A` | — |
| Razer BlackWidow X Ultimate | `1532:0217` | — |
| Razer Cynosa Chroma | `1532:022A` | — |
| Razer Cynosa Chroma Pro | `1532:022C` | — |
| Razer Cynosa Lite | `1532:023F` | — |
| Razer Cynosa V2 | `1532:025E` | — |
| Razer Cynosapro | `1532:028E` | 键盘页面 |
| Razer DeathStalker Chroma | `1532:0204` | — |
| Razer DeathStalker Expert | `1532:0202` | — |
| Razer DeathStalker V2 | `1532:0295` | — |
| Razer DeathStalker V2 Pro (Wired) | `1532:0292` | — |
| Razer DeathStalker V2 Pro (Wireless) | `1532:0290` | — |
| Razer DeathStalker V2 Pro TKL (Wired) | `1532:0298` | — |
| Razer DeathStalker V2 Pro TKL (Wireless) | `1532:0296` | — |
| Razer DeathStalker/DeathStalker Essential | `1532:0118` | — |
| Razer Huntsman | `1532:0227` | — |
| Razer Huntsman Elite | `1532:0226` | — |
| Razer Huntsman Essential | `1532:0250` | 键盘页面 |
| Razer Huntsman Mini | `1532:0257` | — |
| Razer Huntsman Mini Analog | `1532:0282` | — |
| Razer Huntsman Mini JP | `1532:0269` | — |
| Razer Huntsman Signature Edition | `1532:02D8` | 键盘页面 |
| Razer Huntsman Tournament Edition | `1532:0243` | — |
| Razer Huntsman V2 | `1532:026C` | — |
| Razer Huntsman V2 Analog | `1532:0266` | — |
| Razer Huntsman V2 Tenkeyless | `1532:026B` | — |
| Razer Huntsman V3 HE Magnetic Mini 65% 8KHz | `1532:02E4` | 键盘页面 |
| Razer Huntsman V3 HE Magnetic Tenkeyless 8KHz | `1532:02EA` | 键盘页面 |
| Razer Huntsman V3 Pro | `1532:02A6` | — |
| Razer Huntsman V3 Pro 8KHz | `1532:02CF` | — |
| Razer Huntsman V3 Pro Low-Profile Tenkeyless 8KHz | `1532:02E6` | 键盘页面 |
| Razer Huntsman V3 Pro Mini | `1532:02B0` | — |
| Razer Huntsman V3 Pro Mini 8KHz | `1532:02D1` | 键盘页面 |
| Razer Huntsman V3 Pro Tenkeyless 8KHz | `1532:02D0` | 键盘页面 |
| Razer Huntsman V3 Pro TKL | `1532:02A7` | — |
| Razer Huntsman V3 Tenkeyless 8KHz | `1532:02E5` | 键盘页面 |
| Razer Huntsman V3 X Tenkeyless | `1532:02B1` | 键盘页面 |
| Razer Joro | `1532:02CD` | — |
| Razer Nostromo | `1532:0111` | — |
| Razer Orbweaver | `1532:0113` | — |
| Razer Orbweaver Chroma | `1532:0207` | — |
| Razer Ornata | `1532:021F` | — |
| Razer Ornata Chroma | `1532:021E` | — |
| Razer Ornata V2 | `1532:025D` | — |
| Razer Ornata V3 | `1532:02A1` | — |
| Razer Ornata V3 (Alternate) | `1532:028F` | — |
| Razer Ornata V3 Tenkeyless | `1532:02A3` | — |
| Razer Ornata V3 X | `1532:0294` | — |
| Razer Ornata V3 X (Alternate) | `1532:02A2` | — |
| Razer Pikachu Limited Edition Backlit Keyboard | `1532:0251` | 键盘页面 |
| Razer Pro Type | `1532:0249` | 键盘页面 |
| Razer Pro Type Ergo | `1532:02C4` | 键盘页面 |
| Razer Pro Type Ultra | `1532:0277` | 键盘页面 |
| Razer Reclusa Mini 65% | `1532:02F4` | 键盘页面 |
| Razer Reclusa X Mini 65% | `1532:02E3` | 键盘页面 |
| Razer Tartarus | `1532:0201` | — |
| Razer Tartarus Chroma | `1532:0208` | — |
| Razer Tartarus Pro | `1532:0244` | — |
| Razer Tartarus V2 | `1532:022B` | — |
| Razer Tartarus V2 Pro | `1532:02EB` | 键盘页面 |
| Razer Turret Keyboard Xbox One Edition | `1532:023E` | 键盘页面 |

## 笔记本

带专用 manifest 的 Blade 机型提供遥测、性能、风扇、显示、电池和键盘灯光；普通笔记本条目提供对应目录中的标准控制。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| Razer Blade (Late 2016) | `1532:0224` | — |
| Razer Blade (QHD) | `1532:020F` | — |
| Razer Blade 14 (2021) | `1532:0270` | — |
| Razer Blade 14 (2022) | `1532:028C` | Blade 专用控制；自定义模式下固定转速 3500–5400 RPM |
| Razer Blade 14 (2023) | `1532:029D` | Blade 专用控制 |
| Razer Blade 14 (2024) | `1532:02B6` | Blade 专用控制 |
| Razer Blade 14 (2025) | `1532:02C5` | Blade 专用控制 |
| Razer Blade 15 (2018) | `1532:0233` | — |
| Razer Blade 15 (2018) Base Model | `1532:023B` | — |
| Razer Blade 15 (2018) Mercury | `1532:0240` | — |
| Razer Blade 15 (2019) Advanced | `1532:023A` | — |
| Razer Blade 15 (2023) | `1532:029E` | — |
| Razer Blade 15 (Mid 2019) Base Model | `1532:0246` | — |
| Razer Blade 15 (Mid 2019) Mercury (read-only probe) | `1532:0245` | Blade 探针控制：遥测、风扇、电源、充电上限、键盘灯光和游戏模式 |
| Razer Blade 15 Advanced (2020) | `1532:0253` | — |
| Razer Blade 15 Advanced (Early 2021) | `1532:026D` | — |
| Razer Blade 15 Advanced (Early 2022) | `1532:028A` | — |
| Razer Blade 15 Advanced (Mid 2021) | `1532:0276` | — |
| Razer Blade 15 Studio Edition (2019) | `1532:024D` | — |
| Razer Blade 16 (2023) | `1532:029F` | Blade 专用控制；6×16 软件矩阵灯效 |
| Razer Blade 16 (2024) | `1532:02B7` | Blade 专用控制 |
| Razer Blade 16 (2025) | `1532:02C6` | Blade 专用控制 |
| Razer Blade 16 (2026) | `1532:02E0` | Blade 专用控制；原生键盘固件灯效和软件帧泵；MUX 按 0D:8A 能力位开放（仅报告 DDS 时显示） |
| Razer Blade 17 (2022) | `1532:028B` | — |
| Razer Blade 17 Pro (Early 2021) | `1532:026E` | — |
| Razer Blade 17 Pro (Mid 2021) | `1532:0279` | — |
| Razer Blade 18 (2023) | `1532:02A0` | — |
| Razer Blade 18 (2024) | `1532:02B8` | Blade 专用控制 |
| Razer Blade 18 (2025) | `1532:02C7` | Blade 专用控制；均热板 LED（亮度 region 38） |
| Razer Blade 18 (2026) | `1532:02E1` | Blade 专用控制；原生键盘固件灯效和软件帧泵；MUX 按 0D:8A 能力位开放（仅报告 DDS 时显示） |
| Razer Blade Advanced (Late 2019) | `1532:024B` | — |
| Razer Blade Base (Early 2020) | `1532:0255` | Blade 专用控制；百分比风扇目标不伪装成 RPM |
| Razer Blade Base (Early 2021) | `1532:026F` | — |
| Razer Blade Base (Early 2022) | `1532:027A` | — |
| Razer Blade Late 2020 Base | `1532:0268` | — |
| Razer Blade Pro (2017) | `1532:0225` | — |
| Razer Blade Pro (Early 2020) | `1532:0256` | — |
| Razer Blade Pro (Late 2016) | `1532:0210` | — |
| Razer Blade Pro (Late 2019) | `1532:024C` | — |
| Razer Blade Pro 17 (2019) | `1532:0234` | — |
| Razer Blade Pro FullHD (2017) | `1532:022F` | — |
| Razer Blade Stealth | `1532:0205` | — |
| Razer Blade Stealth (2019) | `1532:0239` | — |
| Razer Blade Stealth (Early 2020) | `1532:0252` | — |
| Razer Blade Stealth (Late 2016) | `1532:0220` | — |
| Razer Blade Stealth (Late 2017) | `1532:0232` | — |
| Razer Blade Stealth (Late 2019) | `1532:024A` | — |
| Razer Blade Stealth (Late 2020) | `1532:0259` | — |
| Razer Blade Stealth (Mid 2017) | `1532:022D` | — |
| Razer Book (2020) | `1532:026A` | — |

Blade 16 (2023) 只提供固件渲染的关闭、呼吸、光谱和波浪效果，没有逐键矩阵通道。Blade 15 Advanced (2019, `023A`) 使用继承的 6x16 `03:0A` 灯效和 `03:0B` 帧通道。2026 款 Blade 16/18 按 P23/P24 对齐热控状态、固定风扇转速、软件风扇曲线、充电上限、性能模式、适配器功率和 VGA MUX；原生键盘灯光使用中间件的 03:0A 固件灯效报文和 03:0B 软件帧报文。MUX 写入按 0D:8A 能力位；只有设备报告 DynamicDisplaySwitch 时才显示 DDS，否则只显示 Hybrid/Discrete。2026 的 deviceFeatures 未列出最大风扇开关，因此不暴露 Max Fan。Blade 18 (2026) 的 bundle 把 `Gaming` wire value（0x01）显示为 Turbo，OpenSynapse 只做同一个显示别名，不新增第二种模式。Blade 16 (2026) 的 HyperBoost 和风扇读取已在一台实机核对；Blade 18 (2026) 仍为 bundle 对齐结果。2018–2023 款中，中间件声明 `hasGPUmode` 的 Blade 使用 `0D:89/09/8A` VGA MUX。2021 款 Blade 15 Advanced（`0276`）也使用这组 size=2 命令，按 `0D:8A` 的实际能力位开放模式，切换及失败恢复均读回验证；`0D:90/10` 是风扇冷却模式，`0D:8B` 是独立的 Synapse UI 展示标志，不参与 MUX 控制。0276 的路由来自同 PID 原始产品调用，尚未做实机切换验收。

## 耳机

音频页按设备和已安装组件提供 EQ、麦克风音量、侧音、ANC、THX 与游戏/语音平衡。

如果 Windows 已识别到耳机 USB 设备、但暂时没有暴露 HID 控制接口，音频页会保留设备卡片并显示“控制接口未就绪”，而不是把设备隐藏。重新插拔耳机或接收器后会自动恢复控制。

### 增强功能覆盖

THX 三项（低音增强、声音标准化、声音清晰度）由 THX 原生组件提供，覆盖 THX 准入名单内的耳机。任意一项缺组件导出或读取失败时只隐藏该项，其他两项和整张卡片照常显示。

勿扰的开关状态来自设备本身；读取失败时只隐藏这一个开关，不影响其他设置。

| 功能 | 协议组 | PID | 状态 |
|---|---|---|---|
| 低音增强 / 声音标准化 / 声音清晰度 | THX 原生组件（V3 / V4） | THX 准入名单内的耳机 | 支持；单项缺失只隐藏该项 |
| 勿扰 | `AudioMxicDevice`（Legacy / MabelT1） | `0539` `053A` `053B` `0555` `0583` `0584` | 支持读写 |
| 勿扰 | `rzDevice40` / Class 0x18 | `0A61` `0A64` `0A68` `0A6C` `0A81` `059F` `05B9` | 支持读写 |
| 勿扰 | `rzDevice25ValkyrieT3` | `057C` `057D` `05B6` `05B3` `0A54` `0A5B` `1021` `1022` | 支持读写 |
| 勿扰 | `rzDevice40HeadsetAiroha`（Protocol40） | `0592` `0593` | 仅读取探针，不提供写入 |

`Billie`、`Valkyrie`、`OdessaT2Wireless`、`MabelT3C`、`Avnera`、`KrakenBase37` 和 Protocol 25 的官方 bundle 没有勿扰命令，这些型号不显示开关。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| Razer Barracuda | `1532:053C` | 不显示：缺少该协议族的 bundle 证据 |
| Razer Barracuda 2.4 | `1532:053B` | 音频页 |
| Razer Barracuda 2.4 | `1532:0584` | 音频页 |
| Razer Barracuda Pro | `1532:0539`、`1532:053A` | 音频页；`053A` 是 2.4 GHz 接收器 |
| Razer Barracuda Pro | `1532:0583` | 音频页 |
| Razer Barracuda V2 Pro | `1532:0593`、`1532:0592` | 音频页（电量/充电）；提供 THX V4 安装入口；`0592` 是 2.4 GHz 接收器 |
| Razer Barracuda X Chroma | `1532:0574` | 音频页与 6 灯灯光 |
| Razer Hammerhead V3 | `1532:058C` | 音频页 |
| Razer Hammerhead V3 幻彩版 | `1532:05B9` | 音频页（`rzDevice40`，class 0x18） |
| Razer BlackShark V2 HyperSpeed | `1532:0565` | 音频页（2.4 GHz 接收器端点） |
| Razer BlackShark V2 HyperSpeed | `1532:056E` | 音频页 |
| Razer BlackShark V2 Pro (2020) | `1532:0528` | 音频页；提供 THX 安装入口 |
| Razer BlackShark V2 Pro (2023) | `1532:0555` | 音频页；提供 THX 安装入口 |
| Razer BlackShark V3 | `1532:0579`、`1532:057A` | 音频页；`057A` 是 2.4 GHz 接收器；BLE 身份（`0578`）不显示 |
| Razer BlackShark V3 Pro (0x0576 interface) | `1532:0576` | 音频页；BlackShark V3 Pro 有线控制接口 |
| Razer BlackShark V3 Pro (2.4 GHz) | `1532:101B` | 音频、ANC、THX 和游戏/语音平衡（2.4 GHz） |
| Razer BlackShark V3 Pro (USB) | `1532:101C` | 音频、ANC、THX 和游戏/语音平衡（USB）；BLE 身份（`101D`）不显示 |
| Razer BlackShark V3 Pro Xbox | `1532:0A4E`、`1532:0A55` | 音频页；`0A55` 是 2.4 GHz 接收器 |
| Razer BlackShark V3 Xbox | `1532:0A51`、`1532:0A58` | 音频页；`0A58` 是 2.4 GHz 接收器 |
| Razer BlackShark V3 PlayStation | `1532:101E`、`1532:101F` | 音频页（有线与无线端点） |
| Razer BlackShark V3 X | `1532:057C`、`1532:057D` | 音频页（`rzDevice25ValkyrieT3`）；`057D` 是 2.4 GHz 接收器 |
| Razer BlackShark V3 X Xbox | `1532:0A54`、`1532:0A5B` | 音频页；`0A5B` 是 2.4 GHz 接收器 |
| Razer BlackShark V3 X PlayStation | `1532:1022`、`1532:1021` | 音频页；`1021` 是 2.4 GHz 接收器 |
| Razer Kraken 7.1 | `1532:0501` | 仅灯光 |
| Razer Kraken 7.1 | `1532:0506` | 仅灯光 |
| Razer Kraken 7.1 Chroma | `1532:0504` | 仅灯光 |
| Razer Kraken 7.1 V2 | `1532:0510` | 仅灯光 |
| Razer Kraken BT Kitty Edition | `1532:0530` | BLE 页：电量/充电、音量、侧音、游戏模式、低音、触觉、扬声器/麦克风 EQ、自动关机和 Chroma |
| Razer Kraken BT Sanrio Limited Edition | `1532:0309` | BLE 页：电量/充电、音量、侧音、游戏模式、低音、触觉、扬声器/麦克风 EQ、自动关机和 Chroma |
| Razer Kraken BT Sanrio Limited Edition | `1532:0534` | BLE 页：电量/充电、音量、侧音、游戏模式、低音、触觉、扬声器/麦克风 EQ、自动关机和 Chroma |
| Razer Kraken Kitty Edition | `1532:0521` | 音频页 |
| Razer Kraken Kitty V2 | `1532:0560` | 音频页与灯光 |
| Razer Kraken Kitty V2 BT Quartz Edition | `1532:0562` | BLE 页：电量/充电、音量、侧音、游戏模式、低音、触觉、扬声器/麦克风 EQ、自动关机和 Chroma |
| Razer Kraken Kitty V2 Pro | `1532:0554` | 音频页 |
| Razer Kraken Kitty V3 | `1532:05B6` | 音频页（`rzDevice25ValkyrieT3`） |
| Razer Kraken Kitty V3 Pro | `1532:0587`、`1532:0588` | 音频页（EQ/电量/充电）；提供 THX V4 安装入口；`0588` 是 2.4 GHz 接收器；BLE 身份（`0589`）不显示 |
| Razer Kraken Tournament Edition | `1532:0520` | 音频页与灯光；提供 Kraken TE 的 THX 安装入口 |
| Razer Kraken Ultimate | `1532:0527` | 音频页与灯光；提供 THX 安装入口 |
| Razer Kraken V3 | `1532:0549` | 音频页 |
| Razer Kraken V3 HyperSense | `1532:0533` | 音频页 |
| Razer Kraken V3 Pro | `1532:052D` | 音频页（NXP 串口）：电量、侧音、自动暂停和 0..6 震动强度；`052C` 接收器共用同一协议 |
| Razer Kraken V3 X | `1532:0537`、`1532:0582` | 音频页 |
| Razer Kraken V4 | `1532:056B` | 音频页与灯光（有线） |
| Razer Kraken V4 | `1532:056C` | 音频页与灯光（2.4 GHz 接收器） |
| Razer Kraken V4 Pro | `1532:0567`、`1532:0568` | 音频页；`0568` 是 2.4 GHz 接收器 |
| Razer Kraken V4 X | `1532:056D` | 音频页 |
| Razer Kraken V4 X Sensa HD Haptics | `1532:059F` | 音频页：64-byte report 2 的 Protocol40 feature 通道，支持 EQ、麦克风静音和勿扰；独立 Sensa 端点支持模式/增益/流；侧音尚未支持 |
| Razer Kraken X USB | `1532:0526` | 音频页 |
| Razer Marci | `1532:0F66` | 音频页；report 16 的 Sensa HD 触觉模式/强度/增益 |
| Razer Mako X | `1532:05AD` | 音频页（`rzDeviceJolie`）；对齐雷云的快速效果（静态/呼吸/火焰/光谱/星光/旋转/音频计）按 25 fps 逐帧输出，另含自动待机 |
| Razer Nari | `1532:051C` | 音频页 |
| Razer Nari Essential | `1532:051E` | 音频页；提供 THX 安装入口 |
| Razer Nari Essential (Wired) | `1532:051F` | 音频页；设备卡可见，控制通道失败时显示未就绪 |
| Razer Nari Ultimate | `1532:051A` | 音频页；HyperSense 触感开关与 0–100 强度、THX 安装入口和麦克风均衡器 |

Kraken 7.1 使用 37-byte output-report 通道；Kraken V4 有线版及其 2.4 GHz 接收器（`056C`）使用 64-byte report-0x02 通道。接收器把 byte 9 设为 `0x80`，有线版为 `0x00`。

### Mako X 灯光（`1532:05AD`）

灯光通道是音频页同一条 64 字节 report-id-7 feature report 上的 class `0x0F`：一个 1 × 10 灯区，逐帧用命令 `0x03` 写入。在零售版真机上探测 `0x0F:0x02` 的 `0x00`–`0x7F`，只有 `0x00`、`0x01`、`0x02`、`0x03`、`0x04`、`0x08` 返回状态 `0x02`，其余（包括其它 bundle 用 `0x09`/`0x0A`/`0x0D` 表示的火焰/音频计/星光）一律返回 `0x05`。发送这六个以外的 id 虽然会被写进回读，但灯带会熄灭，因此应用不会下发。

以上探测来自 `1532:05AD`。`1532:05AB`（Razer Mako）走同一条 Joliet 灯光通道，但本轮没有在真机上重新探测。

| 灯效 | 报文 | 说明 |
|---|---|---|
| 关闭 | `0x0F:0x02` id `0x00` | |
| 静态 | id `0x01` | 一个 RGB 颜色 |
| 呼吸 | id `0x02` | flags 为 1 或 2，表示单色或双色 |
| 光谱循环 | id `0x03` | 不带颜色 |
| 波浪 | id `0x04` | flags 1–4 为左/右/上/下，rate 40 |
| 自定义帧 | id `0x08` | 先切换一次，再用 `0x0F:0x03` 写 `[0,0,0,0,count-1,R,G,B...]` |
| 星光、火焰、音频计 | id `0x08` + 逐帧 | 应用以 25 fps 渲染：星光使用页面上的主色，火焰使用原生 7×23 热场调色板，音频计使用固定的绿-黄-红渐变 |

`0x0F:0x80`（灯区列表）与 `0x0F:0x81`（灯效 id 列表）在这台设备上返回状态 `0x05`，因此灯区与灯效能力无法枚举。

设备页按雷云 4 在这台设备上的实际行为输出：所有灯效都以逐灯珠帧推送（约 24 fps，画面不变时跳过），切换灯效有 1.5 秒交叉淡变；旋转回放实抓的 25 帧周期，可正反两个方向；音频计把整条灯带染成调色板上的单一颜色（安静偏绿、响亮偏红），低于噪声门限时熄灭。

设备页不提供屏幕采样环境光：雷云把这一项放在 Chroma 幻彩应用里，它的壁纸联动无法通过设备通道复现。

## 音箱

音箱控制按型号提供 EQ 预设、频段、低音、输入源和灯光。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| Razer Leviathan V2 | `1532:0532` | 音频页（Protocol 25，65 字节 Feature Report） |
| Razer Leviathan V2 Pro | `1532:0548` | 音频页（Protocol 25，65 字节 Feature Report） |
| Razer Leviathan V2 ECR | `1532:05A3` | 音频页（Protocol 25，64 字节 Feature Report） |
| Razer Leviathan V2 X | `1532:054A` | 声霸音频与灯光；仍待实机验证 |
| Razer Mako | `1532:05AB` | 音频页（`rzDeviceJolie`）；Mako X 仍为 `1532:05AD` |
| Razer Nommo Chroma | `1532:0517` | 音频页：主音量/静音/低音/EQ/输入输出/麦克风；0x08 类命令，未实机验证 |
| Razer Nommo Pro | `1532:0518` | 音频页：主音量/静音/低音/EQ/输入输出/麦克风；0x08 类命令，未实机验证 |
| Razer Nommo V2 | `1532:055C` | 音频页 |
| Razer Nommo V2 Pro | `1532:055A` | 音频页 |
| Razer Nommo V2 X | `1532:055E` | 音频页 |

Leviathan V2 X（`054A`）覆盖 edition ID 0（标准版）、128（Pikachu）、129（Pokémon AP）、131（Kuromi）和 132（Kuromi Edition）；应用会读取 edition 信息区分 Pikachu 和 Kuromi 版本。

## 麦克风

麦克风控制按型号提供 EQ、麦克风音量和灯光效果。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| Razer Seiren Emote | `1532:0F1B` | 音频页；0F1B bundle 没有帧命令，因此不开放 8×8 点阵 |
| Razer Seiren V2 Pro | `1532:0542` | 音频页；麦克风音量/静音、高通滤波、限幅器（8 字节 HID 报告） |
| Razer Seiren V2 X | `1532:0543` | 音频页；麦克风音量/静音、高通滤波、限幅器（8 字节 HID 报告） |
| Razer Seiren V3 Mini | `1532:056A` | 音频页（Protocol 25，65 字节 Feature Report） |
| Razer Seiren V3 Chroma | `1532:056F` | 音频页（Protocol 25，65 字节 Feature Report） |
| Razer Seiren V3 Pro | `1532:058E` | 音频页（Protocol 25，65 字节 Feature Report） |
| Razer Seiren V3 Chroma 32-Bit DSP | `1532:05A6` | 音频页（Protocol 25，65 字节 Feature Report） |

## 鼠标垫

鼠标垫提供对应型号的 Chroma 灯光控制。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| Razer Firefly (2013) | `1532:0C00` | — |
| Razer Firefly Hyperflux (2018) | `1532:0068` | — |
| Razer Firefly V2 | `1532:0C04` | — |
| Razer Firefly V2 Pro | `1532:0C08` | — |
| Razer Goliathus (2018) | `1532:0C01` | — |
| Razer Goliathus Chroma 3XL | `1532:0C06` | — |
| Razer Goliathus Extended (2018) | `1532:0C02` | — |
| Razer Strider Chroma | `1532:0C05` | — |

## 显示器

Raptor 27 提供对应型号的 Chroma 灯光控制。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| Razer Raptor 27 | `1532:0F12` | Chroma 灯光 |
| Razer Raptor 27 | `1532:0F28` | Chroma 灯光 |

## 手柄

手柄配置走 91 字节 feature report；report id 默认为 4，`0A57`/`0A74`/`0A7C` 使用 10。页面提供摇杆/扳机、震动、D-pad、SOCD、按键映射、按 Profile 的轮询率和 Profile 切换；`0A4C` 和 `1013` 还会开放 bundle 声明的 Chroma 区域、效果和亮度。设备不回应的命令会自动隐藏对应行。

| 设备 | USB VID:PID | 备注 |
|---|---|---|
| Razer Kitsune | `1532:1013` | SOCD 和按键映射；无摇杆、无扳机 |
| Razer Raiju V3 Pro Signature Edition | `1532:1030` | — |
| Razer Wolverine V3 Pro | `1532:0A4C` | Interhaptics 强度与音频转触觉 |
| Razer Wolverine V3 Pro PC | `1532:0A57` | — |
| Razer Wolverine V3 Pro Playstation | `1532:1025` | — |
| Razer Wolverine V3 TE PC | `1532:0A5A` | — |
| Razer Wolverine V3 Tournament Edition | `1532:0A45` | — |
| Razer Wolverine V4 Pro | `1532:0A74` | — |
| Razer Wolverine V4 Tournament Edition | `1532:0A7C` | — |

## 配件

配件控制包括灯光、扩展坞、支架、风扇控制和在位检测。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| Razer Freyja | `1532:0F45` | 灯光 + Sensa HD 触觉页：开关、强度、增益、感知/瞬态/信号增益 |
| Lian Li O11 Dynamic - Razer Edition | `1532:0F13` | — |
| Razer Soma Sensa HD Haptics | `1532:0F6D` | 灯光 + Sensa HD 触觉页：开关、强度、增益、感知/瞬态/信号增益 |
| Razer Aether Lamp | `1532:030E` | 未支持：尚未实现 rzIoT 网络端点 |
| Razer Aether Lamp Pro | `1532:030D` | 未支持：尚未实现 rzIoT 网络端点 |
| Razer Aether Light Bulb | `1532:030F` | 未支持：尚未实现 rzIoT 网络端点 |
| Razer Aether Light Strip | `1532:0310` | 未支持：尚未实现 rzIoT 网络端点 |
| Razer Aether Monitor Light Bar | `1532:0316` | 未支持：尚未实现 rzIoT 网络端点 |
| Razer Aether Standing Light Bars | `1532:0317` | 未支持：尚未实现 rzIoT 网络端点 |
| Razer Audio Mixer | `1532:053E` | 专用 HID 子集：固件/序列号/设备模式、推子与静音状态、通道/麦克风静音、亮度；推子/路由/EQ 仍由雷蛇原生混音器处理 |
| Razer Base Station Chroma (Headphone Stand) | `1532:0F08` | — |
| Razer Base Station V2 Chroma | `1532:0F20` | — |
| Razer Base Station V3 Chroma | `1532:0F6A` | 仅灯光 |
| Razer Charging Pad Chroma | `1532:0F26` | — |
| ASRock Chroma 主板 | `1532:030A` | 未支持：尚未实现 ASRock native/channel 端点 |
| Razer Chroma Addressable RGB Controller | `1532:0F1F` | 逐灯 ARGB 控制；6 端口 × 80 颗 |
| Razer Chroma Hardware Development Kit (HDK) | `1532:0F09` | — |
| Razer Chroma Mug Holder | `1532:0F07` | — |
| Razer Chroma Wireless ARGB Controller | `1532:0F2C` | 标准 Chroma 灯光 |
| Razer Chroma Wireless ARGB Controller | `1532:0F2E` | 标准 Chroma 灯光 |
| Razer Core | `1532:0215` | — |
| Razer Core X Chroma | `1532:0F1A` | — |
| Razer Core X V2 | `1532:0F51` | 机箱风扇目标转速读写与回读，支持自动控制和按机箱或 GPU 温度调速。支持 class 03 逐灯亮度和 LedMatrix 灯效，灯效写入尚无回读 |
| Razer Hanbo AIO 240MM / 360MM | `1532:0F35` | 风扇和水泵分别显示实测转速、实际占空比（%）和目标占空比（%），支持模式、灯光亮度、CPU/GPU 温度显示和曲线调节 |
| Razer Handheld Dock Chroma | `1532:0F5C` | 仅灯光 |
| Razer Head Cushion Chroma | `1532:0F36` | 仅灯光 |
| Razer Key Light Chroma | `1532:030C` | 未支持：尚未实现 rzIoT 网络端点 |
| Razer Laptop Cooling Pad | `1532:0F43` | 设备目标转速读写与回读，支持低/中/高固定挡位及每挡板载转速（低 500–2000、中 1500–2500、高 1900–3200 RPM）、修改后自动应用、静音/平衡/性能和自定义曲线、灯光（波浪仅支持向左/向右），包括灯光工作室单色灯效输出。Alpha 按键循环开关关闭时使用固件低/中/高三档循环，开启时由 OpenSynapse 模拟雷云六档循环。手动刷新时可在日志中查看设备返回的风扇原始采样值 |
| Razer Laptop Monitor Stand Chroma | `1532:0F5A` | 仅灯光 |
| Razer Laptop Stand Chroma | `1532:0F0D` | — |
| Razer Laptop Stand Chroma V2 | `1532:0F2B` | — |
| Razer Monitor Stand Chroma | `1532:0F59` | 仅灯光 |
| Razer Mouse Bungee V3 Chroma | `1532:0F1D` | — |
| Razer Mouse Dock | `1532:007E` | — |
| Razer Mouse Dock Pro | `1532:00A4` | — |
| Razer Mouse Dock V2 Pro | `1532:00F1` | 灯光 + 底座页：灯光同步、充电灯效；读成功的命令才开放写入 |
| Razer PWM PC Fan Controller | `1532:0F3C` | 灯光及 8 路风扇控制，分别显示实测转速和目标转速，逐路回读校验并提示错误 |
| Razer Soma Chroma | `1532:0F64` | 仅灯光 |
| Razer Thunderbolt 4 Dock Chroma | `1532:0F21` | — |
| Razer Thunderbolt 5 Dock Chroma | `1532:0F52` | 仅灯光 |
| Razer Tomahawk ATX | `1532:0F17` | — |
| Razer Tomahawk Gaming Desktop | `1532:0F27` | 仅灯光 |
| Razer USB Sound Card | `1532:0529` | 音频控制器页面；声卡控制 |
| Razer Wireless Control Pod | `1532:0566` | 灯光 + 音频页：主音量/静音/输入输出/麦克风；OLED 亮度、旋钮方向、低电量提醒、语言、回首页时间和屏保；图片与变暗时间写入未暴露 |

## 网络灯光

Philips Hue 配对后通过桥的 HTTPS API 控制。

| 设备 | USB VID:PID | 说明 |
|---|---|---|
| Philips Hue Bridge | `Network` | 桥配对；开关、亮度和颜色 |

## 能力与验证边界

条目出现在表里表示应用已经有对应代码路径，不代表每个控制项都完成了真机验证。端点无法解析或正被占用时，页面会保持只读，直到下一次扫描。协议允许时写入会读回校验；设备提供旧值时，失败会恢复原值。

THX V3/V4 耳机路径和部分中间件推导设备来自原生客户端与协议证据，标注未实机验证的仍需硬件验收。BLE 鼠标必须暴露 Razer protocol 30 服务 `52401523`；该页面面向 Basilisk V3 Pro、Viper V4 Pro 这类设备，按实际响应提供电量、轮询率、DPI、灯光和按键映射。AudioAWKittyBLE 耳机（`0309`、`0530`、`0534`、`0562`）使用服务 `416d656c-2d52-617a-6572-424c4501f40a`，走独立的 GATT 控制页。

外部灯光集成见 [Chroma 支持设备](CHROMA_SUPPORTED_DEVICES.zh-CN.md)。

返回 [README](../README.zh-CN.md)。
