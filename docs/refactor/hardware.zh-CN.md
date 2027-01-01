# 硬件稳定性执行分册：01、02、05

按 **01 会话 → 02 端点 → 05 轮询** 分批实施。连接决定谁持有资源，端点决定谁能发包，订阅决定何时读取。切页只撤销页面需求；取消等待不代表原生 I/O 已结束。

硬件组负责下列生命周期、HID 准入和采样调度。保留工作区入口，不改 DPI、配置选择与事务、协议报文、固件维护策略或关灯路径。每批独立验证和回退，不提高结构预算，不让新旧实现同时驱动设备。

## 01　设备会话生命周期

**现状。** `UsbAccessoriesWorkspace.RefreshChromaAsync` 先同步支架和 PWM，再更新列表；`SelectChromaAsync` 也会取用这些对象。两个字典按路径复用，各有创建门，但 `DisposeAsync` 直接遍历清空。`GetOrCreatePwmSessionCoreAsync` 先建运行时，再等设备标识；此时取消尚未进入已有的清理分支。支架则在初始化前就登记，取消后可能留下半初始化对象。

**首批：PWM。** 从 `UsbAccessoriesWorkspace.cs` 抽出 PWM 会话管理，复用 `RazerPwmThermalSession` 和 `RazerPwmThermalRuntime.DisposeAsync`。发现、页面取用、移除和退出共用现有串行边界。退出先禁止新建，再排空；从连接成功到移交完成，创建方负责释放，覆盖标识读取和初始化取消。相同连接复用，同路径换实例先退旧再建新。工作区保留可观察列表、选择版本、配置回放入口；不改设备键回退、曲线策略和写入失败恢复。

**后续切片。**

1. 支架独立迁移 `SyncMonitorStandsAsync` 和创建、释放逻辑。保留宏输入注册与按键消费；退出先解绑。两个同型号支架有明确实例时不能串发，未知来源不能触发两次。
2. 耳机迁移发现差分、无线电源跟踪、重连与销毁。复用 `HeadsetAudioSession.RunAsync/StopAsync`，保留 `UpsertHeadsetAsync` 的灯光端点比较、`SameHeadset` 的重选规则及 THX 唤醒恢复。同步调整显示灯效调用和依赖旧字典的本机 QA；关机限时关灯不能等 UI 线程。

**失败、回退与验收。** 枚举异常保留上次会话，成功后只清退缺席或被替换的连接；无线电源未知不当作已关机。单设备初始化失败隔离处理，保留现有可恢复降级。按设备族回退到工作区原入口。用模拟连接阻塞标识读取、取消、并发退出、再放行：未移交对象只释放一次，退出后无新增会话。重复扫描及切页不重启风扇循环；同路径换实例后旧回调不更新新行。验证支架单次触发、耳机加载中拔出及接收器留在线时关机再唤醒。

## 02　HID 端点调度

**现状。** `HidEndpointGate.For` 按路径、不分大小写串行化；`TrackPendingCall` 在原生任务结束后才归还维护租约。`HidFeatureExchange.ExchangeAsync` 取门后才申请租约，`HidOutputTransport.ExchangeAsync` 在等门前申请，两者等待上限和报错也不同。`HidFeaturePipeline.Endpoint.RunAsync` 还允许指定读请求按旧任务剩余时限等待。App 的可重入 `DeviceOperationGate` 管上层操作，不能代替端点门。

**首批：短交换。** 在 `HidEndpointGate.cs` 收拢上述两个短交换的限时等门、检查未完成调用和异常释放。先固定现有时序，保留各自租约申请点、超时错误及取消语义。只有取得门才释放；若底层仍在运行，先登记任务并移交租约再放门。一次交换的发送、轮询和已有重试不拆开，不新增自动重发。

**后续切片。** 先迁移持久 Feature，再迁移 Duplex，逐一保留句柄失效与延迟关闭。同步多路径占用和 OLED 独立操作锁另核对顺序，不在首批替换。后台轮询由 05 在上层忙时让路，不抢占已发出的读写。

**失败、回退与验收。** 用可控阻塞传输交叉发 Feature 与 Output：同路径含大小写变体最大并发 1，不同路径能前进。等门取消或超时应零发包；原生超时后同路径不得开新传输，维护仍被挡住，放行后下一笔成功且门计数为 1。核对忙应答和错帧的发送次数不变。任一时序不符，单独撤回该传输的接入，保留原门和未完成任务跟踪。

## 05　遥测订阅与暂停

**现状。** `MainWindow.UpdatePerformanceSamplingState` 汇总主页、设备、诊断、曲线窗及浮层需求。`TelemetryWorkspace.RunPerformanceLoopAsync` 独立采系统性能；`RefreshWorkspace.RunDeviceWatchPassAsync` 还管发现、保活和耳机恢复。`DeviceReadoutSchedule.TryEnterPoll` 忙时跳过，`BeginRead` 决定跳过、实时读或全读。`ReadTelemetryAsync` 入读前检查可读性，但异步返回后直接发布，快速熄屏再亮屏时只看当前开关不足以识别旧结果。

**首批：拦截过期轮询。** 在 `RefreshWorkspace.Watch.cs` 的周期读取中复用 `_deviceIoWakeEpoch` 识别锁屏和熄屏切换；它不跟踪页面订阅，需另在 `DeviceReadoutSchedule` 记录需求变化。成功和异常分支均先核对读前代次、`CanReadTelemetry` 与订阅，再更新缓存、错误与 UI。暂停期间不启动新周期读；若丢弃的读已取走诊断快照请求，恢复后合并补一次。保留显式发现、配置回读和在途新请求，不取消整个 watch。

**后续切片。** 将窗口需求一次汇总给调度，区分系统性能、设备读数、Blade 设置和诊断快照；复用现有信号，不加定时器。对齐锁屏、熄屏、空闲暂停及页面卸载的取消和恢复。隐藏窗口仍保留慢速维护与 THX 恢复；不把系统性能、温控或鼠标灯光超时绑到设备页开关。

**失败、回退与验收。** 模拟读到一半锁屏、快速熄亮屏及切走诊断页，分别返回旧值和异常：不得覆盖新值或新增失败横幅；恢复只补所需读取，真实错误仍按 10 秒重试全读。普通/Lite 活跃周期 1/3 秒，诊断全读在 0/30/60 秒；前台事件风暴不增读、不饿死。仅电池浮层不启性能或设备采样，仅风扇读数不读设置，曲线窗独立存活。异常时按切片恢复原订阅判断或发布路径，保留忙时跳过和暂停保护。

## 定向检查（实施时）

从仓库根目录按批次选跑。以下为本机已有入口；上文的竞态场景随对应切片补断言，不能用现有协议测试代替。需要本机测试源和设备数据，缺少时标明未验证，不向发布项目添加测试依赖。

```powershell
# 01 按本次设备族保留对应筛选项
dotnet test tests/OpenSynapse.Core.Tests -c Debug --filter 'FullyQualifiedName~PwmThermalParityTests|FullyQualifiedName~MonitorStandParityTests|FullyQualifiedName~HeadsetAudioSessionTests|FullyQualifiedName~RazerHeadsetPowerSignalTests'
# 05
dotnet run --project tools/DiagnosticsReadoutQa -c Debug
dotnet test tests/OpenSynapse.Core.Tests -c Debug --filter 'FullyQualifiedName~BackgroundSamplingStateTests|FullyQualifiedName~DeviceIoIdlePolicyTests'
```

**02** 复用本机 Debug 的 `HidWireQa.RunAsync`，重点是 FeatureExchange、OutputTransport、FeatureEndpoint 和 Duplex。现有自动入口经 `DevicesPage.VerifyDpiRegressionAsync` 调用：给独立 App 进程设置唯一 `OPENSSYNAPSE_UI_TEST_INSTANCE`、`OPENSSYNAPSE_DPI_STAGES_QA=1` 和指向新结果文件的 `OPENSSYNAPSE_DPI_QA_RESULT`。要求结果以 `PASS DPI stages` 开头且进程退出码为 0；只借用入口，不修改 DPI。

## 实施记录

### 01 后续：排空耳机会话发现（2027-01-01）

- 首批 `8bf45807` 已迁移 PWM、支架和耳机会话，`f59e3645` 已消除多支架未知来源的重复触发；本批不再建立第二套所有者。
- 剩余缺口是耳机退出直接清 registry，而发现/无线电源检查仍能持有旧字典。现在 `HeadsetAudioSessions` 同时拥有发现门和寿命取消：退出先拒绝新会话、取消发现及会话操作，再等待已准入工作排空，最后清接收器并释放运行时。排队发现可取消；周期电源检查仍忙时跳过；被拒绝接收的候选 VM 由创建方释放。
- 保留灯光端点比较、`SameHeadset` 重选、无线未知状态、THX 唤醒恢复、后台灯效和关机限时关灯。PWM/支架已覆盖同路径换实例、初始化取消及单次释放，本批仅核对，不重复迁移。
- 隔离 `HardwareTests` 的 PWM、支架、耳机会话、无线电源和 registry 定向测试 68 项通过。新增断言覆盖发现中退出、重复退出等待同一排空边界、被取消发现不再改字典、忙时不排队，以及调用者取消后仍能重新发现。App Debug 与关闭私有 QA 的 Release 集成构建均通过；真机插拔仍待验收。

### 02 后续：持久通道（2027-01-01）

- 首批 `13b97420` 已接短交换及 pending 租约，本批不重复实现。持久 Feature pipeline、Feature session 与 Duplex 现共用 `HidEndpointGate.RunAsync` 的等门、取消、准入与租约移交；pipeline 保留排队预约及读请求剩余等待，其他 session 仍在准入后预约。同步打开持久句柄也在同一路径门内检查 pending。
- Duplex 的写入已完成但中断读者尚未关闭时，pending 覆盖整个 `StopCompletion`，维护不能提前进入；关闭任务最终失败也会归还租约，清理聚合观察异常以避免未观察故障。保留 Feature 句柄失效、延迟关闭、原报文与重试次数。
- 多路径 `UsbPackMouse` 已按忽略大小写的固定顺序加锁、反序释放，原生任务实际结束才退出；OLED 仍按独立 upload 锁 → 维护预约 → 每包端点门进入，没有反向取锁路径，不合并 upload 与 endpoint 锁。
- 定向验证：`tools/HardwareLifecycleQa` 及私有 `HidWireQa` 在 `.isolated-build/hardware-followup` 独立 obj/bin 运行，退出 0。覆盖跨通道竞争、排队取消/超时零发包、pending 期间维护阻塞、句柄延迟关闭、协议发送次数，以及新增“写已完成、读者仍关闭中”的维护阻塞断言。测试源和设备数据保留本机。

### 05 后续：统一需求与取消（2027-01-01）

- 首批 `5a6d636f` 已拦截旧设备轮询。本批窗口只提交一次 `HardwareSamplingDemand`，工作区分别交给系统性能、设备读数、Blade 设置和诊断调度，慢速 watch 仍独立保活。
- 页面退订、锁屏、熄屏和 HID 空闲暂停取消当前周期读，不取消显式发现或配置回读，也不结束整个 watch。读者忽略取消时，原有订阅/唤醒代次继续拦截旧值和错误，诊断请求仍合并补读。暂停线程只取消，原读取负责释放 CTS。
- 系统性能独立使用订阅/可用性代次，锁屏与熄屏即时取消且丢弃迟到样本和错误；快速恢复后照常采样。HID 空闲只影响设备周期读，不停止 CPU/GPU 或温控采样。
- 隔离定向验证：`HardwareTests` 的窗口订阅、设备空闲策略及新增系统性能暂停/退订测试共 33 项通过（新增风扇专用浮层用例包含在最后 18 项定向检查中）；`DiagnosticsReadoutQa` 退出 0，保留普通/Lite 1/3 秒、诊断 0/30/60 秒、错误 10 秒重试和事件风暴断言。App 集成构建及 DPI、设置、导航三条离屏入口通过，退出码均为 0。
