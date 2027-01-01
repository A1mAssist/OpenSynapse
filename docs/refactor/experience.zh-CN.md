# 09–10 · 设备资源、页面导航与设置提交

同一份图可以复用，设备身份不能复用。切页只等目标绑定，不等可选读数；用户提交的设置由原设备确认，切页不等于撤销。按[总工作单](README.md)分批实施，完成范围和验证结果见末尾实施记录。

## 09 · SVG、设备图片与布局缓存

**现状。** `StudioManifestService.GetAsync` 已缓存清单，但 `TryReadOfflineCatalog` 会同步打开压缩包。`LightingStudioViewModel.LoadVisualAsync` 和 `LoadAllVisualsAsync` 在等网络前都可能通过 `StudioDeviceVisualLoader.LoadOfflineVisual` 重建图形。`StudioDeviceVisualBuilder.Build` 解析 LED 表和所选 SVG；矩阵卡的 `LoadLayoutAsync` 也解析 LED 表，键盘图和映射图也调用 `StudioSvgLayoutParser.Parse`。

**首批：先复用解析结果，再限制卡图驻留。**

1. Core 在 `StudioSvgLayoutParser.Parse` 和 `StudioLedLayout.Parse` 复用成功的只读结果。分别按实际 SVG 文本、LED JSON 加解析用的 EditionId 匹配；外部 SVG 先按原规则解析文件引用，不能只认文件名、PID 或 ETag。限制条目数和保留的文本量，过大只解析不留存，失败不入缓存。锁内只查找和替换，不做文件读取或解析。仍由调用方填当前实例、名称和输出 PID，不共享带实例的成品或 WinUI 对象。
2. App 的 `MainViewModel.ApplyDeviceImages` 已按 `ImageKey` 合并请求，但 `LoadDeviceImageAsync` 投递 UI 回调后就释放请求标记，位图字典也未淘汰。让标记覆盖到回调结束，失败、取消或投递被拒也释放；回到 UI 先确认仍有匹配行，再建位图。刷新列表时移除不再使用的卡图引用，保留在用的基础版回退图。沿用 `StudioProductImageService` 的磁盘缓存、失败重试间隔和版本隔离，不把基础图记成特别版命中。

**后续与回退。** 离线解包、冷解析和裁剪不得占用 UI 关键路径；先显示可编辑网格或已有图，再按当前请求、实例和版本替换。保留单区、旧布局、设备包及无外网路径。裁剪沿用已有的原图变更失效和临时文件替换；失败用原图，无图保留图标。资源层不改输入命中规则或 08 的灯光输出；布局不一致先撤对应解析缓存，卡图异常单独撤位图改动，不清用户缓存。

**验收。** 合成两个同型号实例，重复打开总览、映射和 Studio；相同内容热读不再解析，实例名、键位、坐标各自正确。换版本、同名 SVG 换内容、坏文件修复后重试，分别验证重新解析和网格恢复。阻塞 UI 回调期间重复刷新只建一次图；断开后放行不回填，重新配对不串图。轮换超过容量的资源，检查旧项可重建、`MemoryTrace.DeviceImageCacheCount` 随列表缩减，断网仍可编辑。

## 10 · 页面先可用，设置按提交目标完成

**现状。** `MainWindow.NavigateAsync` 已用修订号淘汰旧导航，但 `SelectDeviceNavigationAsync` 在整个 `DevicesPage.ShowDeviceAsync` 期间禁用页面，结束后才放回页头和滚动位置。`SelectDeviceSourceAsync` 的 Kiyo 分支先选面板再等 `RefreshAsync`；`RazerKiyoViewModel.LoadAsync` 包含两次快照读取和配置应用。即使读取在线程池，页面仍在等。HID 的 `RazerHidWorkspace.SetSelectionVisible` 已把选中与 `SelectionRead` 分离，可作对照。

**首批：分两次交付。**

1. **导航只试 Kiyo。** 确认目标仍连接、面板绑定完成后结束整页禁用；沿用 `IsBusy` / `CanEdit` 保护相机控件。刷新任务要有所有者观察完成和异常，不能直接丢弃任务。`_deviceSelection` 在绑定结束即释放，不能当后台任务寿命；含配置应用的刷新保留设备侧生命周期，离页只撤销页面续操作。回写路由、提示或切到空页前复核导航修订、页面、来源和连接；设备被替换时由 01 判定旧会话失效。不改变相机读写顺序或配置策略。
2. **提交先补队列边界。** `SettingAutoApply.Commit` 校验输入并准备提交，`Submit` 按上下文和修订号过滤过期结果。`SettingApplyQueue.Enqueue` 目前先进入 `DrainAsync` 才赋值 `WhenIdle`，首个回调同步重入时，`DevicesPage.CanReleasePanels` 可能仍看到空闲。先发布本轮未完成状态，再启动首项；所有待办处理完才结束。用阻塞首项、同步重入和失败后再提交验证。保留首项立即启动、同键只替换未开始项、异键顺序及卸载时提交有效编辑。导航不等待队列清空，失败不显示成功，重试只给原上下文。

**后续与回退。** 逐个拆出散热底座刷新、Kraken 的附加 THX 检查；先确认是否混有初始化或回放，保留键盘和手柄只取消导航等待的行为。设置提交只在 UI 捕获草稿、显示进度和结果；同步硬件调用交给 02 的设备调度，不能把整个 VM 委托扔进线程池。01/03 提供连接和编辑目标，10 不另判 DPI、配置、协议、输入或灯光所有权。旧结果改写新页、控件提前解锁或编辑丢失时，分别退回原分支等待或原队列，不重复发写入。

**验收。** 给相机刷新加模拟阻塞，放行前验证页头、滚动、切页可用，相机写控件仍禁用；切另一设备、拔出、同型号重连后再放行，旧结果不得改变当前页。模拟慢写期间继续编辑、切页和回读，确认不反向写入、已提交项只完成一次、旧反馈不复活；失败后原卡可重试。保留懒加载、草稿及队列忙时禁止回收。

## 定向检查入口

本机按 12 准备依赖。两条命令按改动分开运行；现有检查之外，上述缓存失效、相机慢读和队列重入需在实施时补例。

```powershell
dotnet test tests/OpenSynapse.Core.Tests/OpenSynapse.Core.Tests.csproj --no-restore --filter 'FullyQualifiedName~LightingStudioSvg|FullyQualifiedName~StudioSvgPartsTests|FullyQualifiedName~LightingStudioLedLayoutTests|FullyQualifiedName~LightingStudioDeviceVisualTests|FullyQualifiedName~LightingStudioKeyboardVisualTests|FullyQualifiedName~LightingStudioManifestCacheTests|FullyQualifiedName~LightingStudioProductImageTests'
dotnet test tests/OpenSynapse.Core.Tests/OpenSynapse.Core.Tests.csproj --no-restore --filter 'FullyQualifiedName~SettingApplyQueueTests|FullyQualifiedName~DevicePanelRefreshTests'
```

本机 Debug 模拟每次用唯一 `OPENSSYNAPSE_UI_TEST_INSTANCE`，分进程启动：

- 导航：设 `OPENSSYNAPSE_NAVIGATION_QA=empty`、`OPENSSYNAPSE_QA_NO_FOREGROUND=1`、`OPENSSYNAPSE_NAVIGATION_QA_OUT` 为新文件路径，要求 `PASS CheckDeviceRace` 且退出码 0。现有阻塞读覆盖 HID，不替代相机用例。
- 设置：设 `OPENSSYNAPSE_SETTING_AUTO_APPLY_QA=1`，依次触发 `QaReadback`、`QaNumbers`、`QaSliderBurst`、`QaStale`、`QaQueue`、`QaUnload`，逐项看 PASS；队列顺序应为 `[1, 4, 3]`。另按 `QaFailure` 后切换 `QaToggle`，确认原卡报错，点击重试后才显示已应用。改缓存寿命时另跑 `QaStudioLifetime`。

## 实施记录 · 2027-01-01

基于 `f59e3645` 的首批实现继续推进；已有解析缓存、裁剪失效、Kiyo 设备寿命和队列同步重入修复保持原实现。

### 09：离线资源和冷解析不再挡住画布

- `StudioManifestService.GetAsync` 从资源 worker 开始，避免磁盘缓存和同步完成的 HTTP 结果把清单解析留在 UI。`StudioDeviceVisualLoader` 的离线解包、SVG/LED 构建和旧布局冷加载也在 worker 上完成；Core 的同步 builder 和离线清单入口保留，供已有非 UI 调用者使用。
- Studio 批量加载先给所有设备补齐可编辑网格，再依次升级离线图和在线图。发布前核对请求取消、VM 寿命及设备选项引用；同实例的版本替换也不能接收旧结果。Edition 回退只借资源，不丢失请求实例、名称和版本。单区设备不借多灯位图，Cooling Pad 条带异步升级；设备包和 ARGB 保留已有布局。
- 独立输出的 `.work/experience-tests` 已通过首轮 85 项；新增真实 loader 的定向 7 项通过，覆盖冷清单不阻塞调用线程、破损离线包修复后重试、同型号实例隔离、版本回退、内容替换和取消。卡图裁剪整体移到 worker 后，卡图合并和原图失效的 2 项复测通过，UI 仍只负责创建位图。未写入生产构建目录。
- 主线程对冻结候选统一执行 Debug `--no-incremental` 构建，0 警告、0 错误；原设置自动入口十项全 PASS、进程退出码 0，其中 `QaStudioResources` 覆盖所有网格先显、离线解包、同实例换版本和晚到结果，`QaStudioLifetime` 验证 36/36 个旧对象释放。旧 Cooling Pad 图形用例已迁到异步入口；私有测试不加入 Git。

### 10：草稿与旧完成结果分开

- `SettingAutoApply` 仍在 UI 校验输入和捕获提交，不把 VM 委托整个搬到线程池。`CanRefreshValues` 阻止回读覆盖排队、在途及失败待重试的草稿；较新编辑进入防抖后，旧完成不能恢复成功、错误或重试反馈。硬件指令继续走既有 Windows 调度入口。
- 本机私有 `QaDraftBoundary` 已随原设置自动入口通过，覆盖排队时回读保护、慢写期间继续编辑、新草稿与旧失败反馈隔离；连同原分组输入、防抖、换设备、卸载、队列及失败重试共十项全 PASS，进程退出码 0。使用上述统一 Debug 构建，不另建验证平台。

### 10：Cooling Pad 与 Kraken 附加刷新不挡导航

- Cooling Pad 绑定后由 MainViewModel 观察刷新完成和异常；与 Kiyo 复用同一观察入口，以应用寿命完成 rediscovery、初始化及原有回放。晚到的断开仅更新设备列表，不直接切换页面。Kraken 的导航选择与初始化令牌分开，省略新参数时保留原取消契约；附加 THX 检查由 workspace 观察，不参与导航等待。THX 属性只呈现已取得的状态，冷检查在 worker 完成，同一检查不重复启动；旧 VM 的错误不改当前页提示。
- 原私有导航入口 `CheckDeviceRace` 已通过，进程退出码 0；包含 Cooling Pad 慢连接期间可切页、控件保持禁用、离页不取消初始化，以及 Kraken 附加 THX 阻塞不挡导航、晚到失败不改当前页的新增用例。使用同一冻结候选的统一 Debug 构建；没有新增公开测试或验证平台。
- 收尾发现 THX 首次状态通知可同步重入刷新：现在先置忙，再让出一次 UI 执行，确保本次任务先发布到 `_thxRefresh`，之后才发通知。最终候选通过主线程统一 x64 Debug 构建，0 警告、0 错误；原导航入口附加 `OPENSSYNAPSE_NAVIGATION_QA_CASE=kraken-thx`，只复测同步重入返回同一个未完成任务、THX 阻塞及晚到失败，结果 `PASS CheckDeviceRace`、进程退出码 0。
- 结构预算未提高，整体检查通过：`DevicesPage.RazerHid.cs` 为 599/600，`RazerHidWorkspace` 类族为 4458/4458，`LightingStudioViewModel` 类族已收紧到 5021/5021；本组 `MainViewModel.Devices.cs` 净减 5 行，MainViewModel 类族剩余 3 行已由主线程收敛。最终 Release 关闭私有 QA 构建通过，0 警告、0 错误；真机拔插、断网和休眠仍待实机验收。
