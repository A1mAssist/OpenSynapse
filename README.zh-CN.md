<p align="center">
  <img src="src/OpenSynapse.App/Assets/OpenSynapseLogo.svg" width="112" height="112" alt="OpenSynapse Logo">
</p>

<h1 align="center">OpenSynapse</h1>

<p align="center">在 Windows 11 上管理受支持的 Razer 硬件，不用让雷云一直留在后台。</p>

<p align="center">
  <a href="https://github.com/A1mAssist/OpenSynapse/releases/latest"><img alt="最新版本" src="https://img.shields.io/github/v/release/A1mAssist/OpenSynapse?style=flat-square"></a>
  <a href="LICENSE"><img alt="AGPL-3.0 License" src="https://img.shields.io/badge/license-AGPL--3.0-44D62C?style=flat-square"></a>
  <img alt="Windows 11 x64" src="https://img.shields.io/badge/Windows-11%20x64-0078D4?style=flat-square">
</p>

<p align="center">简体中文 · <a href="README.md">English</a></p>

OpenSynapse 会先识别已经连接的设备，再按具体 USB 设备和 HID 端点显示能够确认的控制项。当前可识别 389 个设备 ID，覆盖鼠标、键盘、笔记本、耳机、音箱、麦克风、鼠标垫、显示器、配件和网络灯光。

> 当前版本 `v1.8.3` · Windows 11 x64

**[代码签名政策（Code signing policy）](CODE_SIGNING_POLICY.md)** — 代码签名由 [SignPath.io](https://signpath.io) 免费提供，证书由 [SignPath Foundation](https://signpath.org) 签发。本机数据与联网请求说明见[隐私政策](PRIVACY.md)。

完整版本记录见 [CHANGELOG.zh-CN.md](CHANGELOG.zh-CN.md)，英文版见 [CHANGELOG.md](CHANGELOG.md)。

### 1.8.3 主要更新

- 仅支持读取档位表的鼠标也能显示当前 DPI；支持写入的型号可直接切换档位。改善实体按键切换、重连和配置回放时的同步。
- 猎魂光蛛 V2 模拟光轴恢复软件快速触发与双段触发；Joro 可将 Fn 组合键绑定到板载配置循环。
- 压风散热器支持实体键自动接管，灯带可加入灯光工作室。灵刃选择手动曲线即应用，减少 Intel XTU 超时造成的等待。
- 改善耳机唤醒和重连后的 THX 空间音频恢复，修复窄任务栏透明背景下的电量文字渲染。

## 支持范围

OpenSynapse 不只有少数型号。当前支持范围包含 **389 个可识别设备 ID**，按设备类型分为鼠标 136、键盘 96、笔记本 50、耳机 40、音箱 8、麦克风 4、鼠标垫 8、显示器 2、配件 44 和网络灯光桥 1。

**[查看完整设备与能力列表](docs/SUPPORTED_DEVICES.zh-CN.md)**，其中包含型号名称、USB PID、控制项以及明确的验证边界。

### 按能力显示控制项

OpenSynapse 会先识别已经连接的设备，再按具体 USB 设备和 HID 端点显示能够确认的控制项。不同型号可能提供设备信息、电池状态、轮询率、DPI 与 DPI 档位、省电设置、灯光、矩阵输出、滚轮设置、键轴优化、Fn 行为或 HyperPolling 接收器控制。

列表按设备类型分组，并逐个列出可识别的 PID，可直接对照设备管理器。设备出现在列表中，不代表每个控制项都已在该型号上完成真机验证。端点无法解析或正被占用时，页面会保持只读，直到重新扫描；OpenSynapse 不会按产品名称猜测能力，也不会通过未经验证的 HID 接口强行写入。

### 按能力提供的控制项

- **设备与电源：** 设备信息、固件、序列号、电量、充电、休眠、充电上限和低电量行为；仅在连接端点实际提供时显示。
- **输入与性能：** DPI、DPI 档位、轮询率、滚轮行为、键轴触发、Fn 与按键重映射、板载配置和宏存储等，按设备协议能力开放。
- **灯光：** 分区亮度与灯效、矩阵输出、Chroma REST 和官方 Chroma DLL broker；灯光工作室提供 SVG 设备画布、逐 LED 编辑、区域、配置档和效果组合。
- **散热与显示：** 遥测、性能模式、风扇曲线、面板与 GPU 模式、局部调光和触控板控制等，按笔记本能力开放。仅核显模式通过 Windows PnP 禁用独显，不是 MUX 切换；重新启用独显前外接屏可能没有画面。
- **音频：** EQ、麦克风音量、侧音、ANC、THX 和游戏/语音平衡；取决于设备与已安装音频栈。

控制项由连接的 PID 和 HID 端点解析。当前端点没有提供的能力不会按产品名称猜测。

### Chroma REST

参见 [Chroma 支持设备](docs/CHROMA_SUPPORTED_DEVICES.zh-CN.md) 查看当前设备与传输方式矩阵。

兼容的游戏和外部程序可以向 `127.0.0.1:54235` 提交键盘、鼠标、耳机、鼠标垫、键区和 ChromaLink 的静态、`CUSTOM`、`CUSTOM_KEY` 和 `CUSTOM2` 灯光帧。矩阵通道使用设备自己的网格；单区设备取整帧的平均色。ChromaLink 覆盖 Aether 灯具、扩展坞、支架、ARGB 控制器和 Chroma 配件。外部控制结束后会恢复每台设备原来的效果。不需要安装雷云。

### Chroma SDK broker

`OpenSynapse.ChromaBroker` 读取官方 Chroma SDK 4.x 的共享内存协议，解码键盘、鼠标、耳机、鼠标垫、键区和 ChromaLink 的灯效帧。它由安装时注册的 `OpenSynapseService` 服务以 LocalSystem 启动，不需要每次启动都弹 UAC。用户只需要把雷蛇官方的 `RzChromaSDK64.dll` 放到 `C:\Windows\System32`，设置页提供已验证文件的下载链接。雷云自己的 Chroma 服务持有仲裁 mutex 时，broker 会主动让出，游戏灯光继续由雷云接管。原来的自研 shim 已归档到 `archive/OpenSynapse.ChromaSdk.Shim`，不再随包发布或启动。

## 界面预览

| 概览 | 设备 |
|---|---|
| ![OpenSynapse 中文概览页面](screenshots/overview-zh.png) | ![OpenSynapse 中文设备页面](screenshots/devices-zh.png) |

| 笔记本控制 | 设置 |
|---|---|
| ![OpenSynapse 中文笔记本控制页面](screenshots/blade-zh.png) | ![OpenSynapse 中文设置页面](screenshots/settings-zh.png) |

## 安装

从 [GitHub Releases](https://github.com/A1mAssist/OpenSynapse/releases/latest) 或 [Gitee 国内镜像](https://gitee.com/A1mAssist/OpenSynapse/releases) 下载其中一种安装文件。

- `OpenSynapse-<version>-win-x64-Setup.msi` — **推荐。** 安装到 `Program Files`，并在取得管理员权限后为所有用户注册 GPU 模式服务。注册成功后，受支持的显卡切换通过服务执行，不再重复弹 UAC。检测到旧的当前用户安装时，安装阶段先保全配置和设置；下一次非提升启动确认所有数据文件已有保留副本后才卸载旧版并修复启动项。内容冲突保留为 `.legacy-backup` 版本副本；提升启动不执行旧用户卸载器。
- `OpenSynapse-<version>-win-Portable.zip` — 便携版，解压后即可运行；使用“仅核显”时会请求 UAC。

进阶用途：`OpenSynapse-<version>-win-AutoUpdate-PerUser.exe` 是当前用户安装包。**普通安装不要下载，请用 MSI 或 Portable。** 它只安装到当前用户目录，不安装机器级服务，切换“仅核显”仍会逐次请求 UAC；只有明确需要当前用户安装时才用它。MSI 同样支持应用内更新，更新由安装时注册的 OpenSynapse 服务执行，不再请求 UAC。

`<version>` 是发布版本号，例如 `1.8.3`。

MSI 服务以 `LocalSystem` 运行，使用 `Program Files` 内受保护的应用程序，接受固定的状态查询、GPU 启用／禁用／重启、CPU 功耗／Curve Optimizer、GPU 时钟操作、固定宏代理启动请求及校验后的更新执行。控制管道允许配置的安装用户 SID、本机 Administrators 和 SYSTEM，并拒绝网络登录；各控制项仍受型号、驱动和协议准入限制。注册失败时仍可能需要既有 UAC 后备路径。

配置、日志和设备清单保存在 `%LOCALAPPDATA%\A1mAssist\OpenSynapse`。用户数据与 Velopack 管理的目录分离，避免 MSI 升级或卸载时被清理。

扫描设备前请先退出 Razer Synapse，避免两个程序争用同一个 HID 端点。OpenSynapse 会报告访问失败，不会自行结束雷云进程。

1.8.3 **未签名**，Windows 可能提示发布者未知。详见[代码签名政策](CODE_SIGNING_POLICY.md)。

### 卸载

- **MSI 或当前用户安装：** 从托盘菜单退出 OpenSynapse，打开 **Windows 设置 → 应用 → 安装的应用 → OpenSynapse → 卸载**。使用已注册的卸载程序，不要直接删除安装目录。
- **便携版：** 如果启用过 OpenSynapse 的开机启动，先关闭该选项，再退出应用并删除解压目录。

用户配置、宏和日志保留在 `%LOCALAPPDATA%\A1mAssist\OpenSynapse`。如有需要请先备份；卸载后只有确定要清除保存的数据时，才删除该目录。单独安装的驱动／组件和导出的文件需要另行移除。数据位置与诊断分享说明见[隐私政策](PRIVACY.md)。

### 驱动要求

核心设备控制不依赖 Razer Synapse、AppEngine 或 `mapping_engine.dll`。部分笔记本的 Fn 和多媒体键仍需要匹配的雷蛇设备驱动，仓库不随包分发该驱动。THX 音频需要匹配的雷蛇 THX 音频栈，以及音频窗口提供的带签名原生组件。

**Intel 灵刃的 CPU 功耗墙：** 在「设置」中打开「高级功能（危险）」，进入「设备 → 性能 → CPU 功耗墙」。支持的 PID 为 `029F`、`02A0`、`02B7`、`02B8`、`02C7` 和 `02E1`。缺少组件时，点击「安装 Razer XTU」并确认，OpenSynapse 会从雷蛇下载与机型匹配的签名安装包。无需运行雷云。

PL2 开关、睿频时间窗和核心电压偏移取决于固件开放的选项。只改功耗时，其他项保持默认即可。降压可能导致系统不稳定。若 XTU 暂不可用，已保存的 XTU 设置不会改用 PawnIO 写入。

## 当前不包含

- 固件更新、Razer 账号、云同步和 Chroma Studio 的 AI 配色。
- 除 Hybrid/Discrete 之外的 GPU MUX 模式，以及没有协议证据的硬件写入。
- 缺少 Windows 传输实现的旧式固定报告设备。

## 构建

需要 Windows 11 x64、[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 Windows SDK `10.0.26100`。

```powershell
dotnet restore OpenSynapse.slnx
dotnet build OpenSynapse.slnx -c Release
dotnet build src/OpenSynapse.App/OpenSynapse.App.csproj -c Release -p:Platform=x64
```

本地构建完成后可以这样启动。

```powershell
& '.\src\OpenSynapse.App\bin\x64\Release\net10.0-windows10.0.26100.0\OpenSynapse.App.exe'
```

## 参与贡献

提交代码或文档前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)。生成的二进制文件、日志、抓包、逆向工程目录、凭据和本机配置不应进入 Git。

如果需要为新设备补齐支持，请阅读 [设备适配协作指南](docs/DEVICE_ADAPTATION.zh-CN.md)，并使用[设备支持 issue 模板](https://github.com/A1mAssist/OpenSynapse/issues/new?template=device-support.yml)。不要把 Razer 专有文件或用户设备隐私数据上传到公开 issue。

## 许可

OpenSynapse 采用 [GNU Affero General Public License v3.0](LICENSE)，即 AGPL-3.0-only。Copyright (c) 2026 A1mAssist。修改后在网络上向用户提供服务时，需要向这些用户提供对应源代码。第三方组件和随附资源继续遵循各自的许可证与分发条款。

协议实现参考了 [OpenRazer](https://github.com/openrazer/openrazer)、[OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) 及其他公开实现。OpenSynapse 与 Razer Inc. 没有隶属或认可关系，Razer 及相关产品名称是其各自所有者的商标。

Made with ❤ in C# by [A1mAssist](https://github.com/A1mAssist).

## AI 用量

![OpenSynapse AI 用量：$7,038.95*（按完整 API 价格估算）](screenshots/ai-usage-dark.svg)
