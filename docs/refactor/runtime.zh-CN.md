# 运行时：输入释放与灯光控制权

04 按**按下时的来源和层**配对释放，08 按**实际接管的设备**恢复。沿用 01 的连接失效信号、02 的端点互斥和 07 的能力判定。App 负责会话切换，Windows 负责输入输出；03 只提供规则占用状态。这里不改资产、DPI、配置解析或配置回放。

## 04 · 输入、宏与改键

**现状。** `MacroRuntime.HandleInputCore` 处理触发、抑制和松键；`PlayCoreAsync` 与 `RunTurboAsync` 共用 `SendOwnedInputAsync`。输出锁、持有者和松键失败记录分散在主类与播放代码中。`FlushPendingOutputReleasesAsync` 重试失败会调用 `ReleaseAllAsync` 并清空全部持有者；若另一键仍在连发，局部停止可能误放它。

**首批：先固定输出顺序，再收拢释放。**

1. 在本机 `MacroOwnershipTests` 用模拟输出阻塞写入并指定松键失败：连发持有 B，停止宏 A，A 连续两次松键失败。检查 B 未被释放，A 的失败仍可重试。保留 `MacroRuntimeTests.StoppedPlaybackRetriesAFailedReleaseThenReleaseAll` 的单独持有场景。
2. 从 `MacroRuntime.cs` 和 `MacroRuntime.Playback.cs` 提取同一份输出持有与待释放记录，沿用 `KeyOf`、原输出锁和 `IMacroInputSink`。播放、连发、停止和销毁共用，保留现有调用入口。不同持有者共享一次按下，最后一个才松；同一持有者的重复按下和独立抬键步骤不能被去重。
3. 在输出锁内重试失败的键。仍有无关持有者时不全放，保留失败记录，最后一个无关持有者退出时再清理；同键再次按下前必须先补放成功。无其他持有者时保留全放兜底，失败不得清账。取消播放的令牌不能取消清理。结构移动和行为修复分别验证、回退。

**后续切片。**

- **原生键与改键。** 沿 `HostRemapPolicy.Decide`、`RazerMouseHostMappingSession.PrepareAssignments/Dispatch` 核对按下归属。未接管的键留给固件，已接管但未绑定的键保留原生动作；目标已改键时只取其原生动作，不递归。仅既有五个标准鼠标键可走主机注入，私有键沿用原生分配；无法完整复现则拒绝接管。切层、换绑定、拔出时按原实例和原层收尾，不把迟到的松键交给新会话。
- **暂停和退出。** 对照 `SetDeviceIoPaused`、`StopAllTurbo` 和 `Dispose`，先阻止新输入，再取消并等已启动的播放、连发完成释放，最后关闭输出。不能在钩子线程同步等待；恢复只按现有需求重建监听，不重播按下。
- **Blade Fn。** 保留 `BladeFnRuntime.StartAsync` 在重定向前检查 RecoveryHost、`ConsumeAsync` 对普通键直通和动作分流。无映射不接管。收拢 `SuperviseAsync/DisposeAsync` 的故障与退出清理：先停重复动作，过滤器释放按键，再清理执行器、归还模式租约；部分提交或松键失败保留恢复快照。Fn 不改走通用宏注入。

## 08 · 灯光控制权与恢复

**现状。** SDK 和 REST 共用 `ChromaLightingSession`。`ApplyAsync` 在规则占用分支先按通道缓存，之后才判断来源；`SetRuleBlockedAsync(false)` 直接使用该缓存。例：SDK 已接管键盘，规则生效后 REST 发同通道的帧，解除规则时可能显示 REST 的颜色。现有用例分别覆盖来源互斥和单来源规则阻塞，需补交叉场景。

**首批：在会话内限定缓存归属。** 只改 `ChromaLightingSession.cs` 和本机 `ChromaLightingSessionTests`。沿用会话锁，规则占用时仍应答成功、不写灯；只有当前持有者的有效通道能更新末帧。没有持有者时不暗中接管或留下能被下一来源使用的帧。解除规则与唤醒复用同一套重绘判断：输出可用、集成启用、规则已让出、目标仍允许，且完成必要的暂停后才写。释放清除本次缓存；未实际接管不恢复，熄屏期间退出按原策略延迟恢复。

**后续切片。**

- **Studio 范围。** `LightingStudioViewModel.SetRouterTargetsAsync` 下发已应用范围；`StudioHidOutputRouter.SetTargetsAsync/RestoreOutputsAsync` 先停离开设备的队列，再按实例和产品核对当前连接。保留全选与空选之别，未写过不恢复，留下的设备时间轴不断。优先走已有设备卡恢复；无配置用接管前基线，缺基线才按能力走退出效果。离线、策略暂停或恢复失败保留原基线；拒写不能伪装成无配置。
- **Chroma 交还。** 沿 `ChromaDeviceRouter.ApplyHidLightingSettingsAsync/RestoreAsync` 区分单设备退出与整场结束，保留队列排空和会话版本检查。`App.RestoreChromaAsync` 负责恢复设备设置和先前暂停的 Studio；单设备失败要报告但不能阻断其他设备。关闭“会话后恢复灯光”时只停输出并取消 Studio 续播，不补写默认灯效。
- **固件优先。** 普通效果沿 `BladeLightingController.ApplyAsync/TryCreateNativeEffectRequest` 先选当前方言能准确表达的固件效果；保留显式软件模式、自定义调色板及外部帧。只按现有明确拒绝条件降级，超时不改能力。04 和 08 继续共用 `BladeSoftwareModeCoordinator`，停灯不能撤销 Fn 租约。合盖照常熄灯，唤醒先核实 Fn 会话，禁用灯光时也要恢复 Fn。

## 定向验收与回退

实施时在有本机测试源的仓库根目录按切片选跑，确认命中用例且退出码为 0。竞态用可控的写入闸门和事件顺序断言，不靠固定延时。

```powershell
# 04 首批；后续原生键与 Fn
dotnet test tests/OpenSynapse.Core.Tests -c Debug --filter 'FullyQualifiedName~MacroOwnershipTests|FullyQualifiedName~MacroRuntimeTests|FullyQualifiedName~RazerFilterMacroInputSinkTests'
dotnet test tests/OpenSynapse.Core.Tests -c Debug --filter 'FullyQualifiedName~HostRemapPolicyTests|FullyQualifiedName~RazerMouseHostMappingTests|FullyQualifiedName~BladeFnOutputTests|FullyQualifiedName~BladeFnDisplayLifecycleTests'
# 08 首批；后续路由与固件
dotnet test tests/OpenSynapse.Core.Tests -c Debug --filter 'FullyQualifiedName~ChromaLightingSessionTests'
dotnet test tests/OpenSynapse.Core.Tests -c Debug --filter 'FullyQualifiedName~StudioHidOutputRouterTests|FullyQualifiedName~ChromaDeviceRouterLifecycleTests|FullyQualifiedName~BladeLightingRuntimeDialectTests|FullyQualifiedName~BladeSoftwareModeCoordinatorTests'
```

- **04：** 按住改键切 HyperShift、锁屏或断开，再接入同型号设备。原键只释放一次，新实例不收到旧事件。实机对照普通 F1、Fn 媒体键长按及松开，关灯后仍可用，退出后固件快捷键正常。
- **08：** SDK 与 REST 交换先后顺序，用不同颜色验证阻塞期间零写入，解除后只出现持有者末帧；再测阻塞期间退出、熄屏与目标撤销。Studio 三台改一台，只恢复离开的两台；故意让一台失败，重试不覆盖已恢复设备。实机核对固件效果不启动软件帧泵、合盖不反亮、开盖静态帧可恢复。
- **回退：** 出现卡键、重复动作、串设备写或旧帧回灌时停止迁移。先走原有释放或停帧路径，保留未完成的恢复记录，再撤回对应切片；不清用户设置、不扩大设备准入、不并跑两套输出。

## 实施记录

### 2027-01-01 · 04 原实例匹配、暂停与退出

- 显式设备输入在普通层也核对绑定的产品与实例；不再让另一只鼠标触发本机的普通层宏。鼠标会话已有的按下实例、按下层、原生动作和单层改键策略保留，未接管的键不新增注入。
- 暂停使已排队的按下失效，先阻止新输入，再取消播放与连发；保留完成任务直到输出释放完毕。恢复后的新输出等待旧释放，不重播暂停前的按下。应用退出先暂停宏，异步等待清理后才允许关闭输出 sink，不在钩子线程同步等待。
- 使用本机 `.work/runtime/Runtime.Tests.csproj`：宏所有权、宏运行时、单层改键、鼠标映射、Fn 输出/显示及新增回归共 173 项通过，退出码 0；新增闸门用例覆盖播放/连发退出等待、快速暂停恢复和另一实例的普通层输入。测试与设备数据留在本机。
- App Debug 与关闭私有 QA 的 Release 集成构建均通过；锁屏、热拔插与实际按键仍需实机验收。

### 2027-01-01 · 04 Blade Fn 故障清理

- 故障监督和正常退出共用同一份输入停止任务：停止重复动作，释放过滤器按键，等待输入消费者，再完成执行器清理；退出随后归还模式租约和恢复进程。并发退出等待同一任务，观察者异常不再中断后续清理。
- 第一次清理失败保留在共享任务中，后续 Dispose 不会把它误判为正常退出并删除恢复记录。普通键直通、独立 Fn 动作路径、启动前映射/RecoveryHost 检查与按下前快照维持原样。
- 上述 173 项验收包含实际链接 `BladeFnRuntime` 的新增模拟：层观察者抛错后执行器仍释放原键，重复退出共用任务且继续报告第一次失败；既有部分提交、松键失败快照及熄屏唤醒用例同时通过。RecoveryHost 与固件快捷键仍需实机核对。

### 2027-01-01 · 08 接管复核、交还失败与固件优先

- 核对并沿用首批 Studio 范围及基线恢复实现：按已应用范围停队列，按实例、产品和当前端点恢复；全选与空选不同，留下的设备不重启时间轴。接管准备回调完成后再次检查端点、范围和暂停状态，确认可以提交才记录已触碰；准备期间被暂停或撤销、尚未提交的设备不补写恢复效果。离线、策略暂停和恢复失败继续保留 Studio 原基线。
- Chroma 单设备交还失败现在保留设备错误并写诊断，继续恢复其他设备；成功才清本设备错误。共享交还入口独立尝试 Blade、HID 和配件三组，最后汇总失败，前一组异常不再阻断后组。保留会话版本、队列排空和关闭会话后恢复时不补写灯效的行为。
- Blade 各方言的自定义调色板 Wave/Spectrum 均走软件渲染，不再由 LedMatrixBlade 固件效果静默丢色；无自定义调色板的普通效果仍固件优先。核对并保留明确拒绝才降级、超时不改能力、Fn 模式租约独立，以及熄屏关灯、唤醒核实 Fn、禁灯仍恢复 Fn 的路径。
- 使用本机 `.work/runtime/Runtime.Tests.csproj`，04/08 合集 317 项通过，退出码 0；最后的宏输入代次与 Fn 停止任务发布修改另跑受影响组 173 项，通过且退出码 0。新增模拟覆盖接管回调期间暂停后零写入且不误恢复、单设备恢复失败后继续其他设备、四种方言保留自定义调色板；测试与设备数据留在本机。
- 共享交还入口已通过统一 Windows/App 集成构建。实际合盖、热拔插、Fn 长按及固件快捷键仍待实机验收。

### 2027-01-01 · 04/08 结构预算收尾

- 合并 Studio 软件亮度的相同分支、宏错误的状态更新与重复选中通知；宏保持阶段改为等待取消，不再为单纯等待释放周期唤醒，并简化快捷键代次判定。Fn 诊断直接统计非零表项，释放顺序和失败记录不变。
- 主线程最终收紧预算后：`BladeFnRuntime.cs` 626/626、`MacroWorkspace.cs` 1041/1041、其族 4047/4047、`MacroRuntime.Playback.cs` 874/874、`StudioHidOutputRouter.cs` 706/706，整体结构检查通过，没有提高上限。
- 复用本机 runtime 测试项目，将全部项目的中间及最终产物隔离到 `.work/runtime/budget-artifacts`，未占用生产 Windows/App 输出。宏运行时/所有权、Fn 输出/显示、Studio 路由与本组新增回归共 182 项通过，退出码 0；MacroWorkspace 的 UI 编译已通过统一 App 构建。

### 2027-01-01 · 08 关机终态的异步边界补验

- 在 `e10c7821` 已停 Studio 帧队列后，沿亮度、显示恢复和 Chroma 首帧继续检查晚到写入，复现五个既有验收未覆盖的反例：等待帧的亮度操作在队列停止后仍直接写亮度；显示恢复在基线、UI 调度和配置恢复之后分别继续恢复下一设备、启动配置灯光或写回旧的开灯状态；Chroma 基线读取完成后仍提交关机前的首帧。五例均先在模拟传输或可控调度上得到失败，再补修。
- Studio 亮度的直接写入兜底重新检查关机标记；显示恢复在逐设备、UI 回调和末尾状态重放处检查同一标记。Chroma 在基线读取及 Custom 选择之后，按当前会话代次、灯光/联动权限、Fn 和端点重新核验；不改变逐设备恢复、基线清理或普通会话结束后可再次接管的契约。
- 复用 `.work/runtime/Runtime.Tests.csproj`，只跑本次相关的显示恢复、Chroma 生命周期、Studio 关机及亮度组：32 项通过，退出码 0。五个新增回归及模拟依赖保留在本机私有测试中；最终证据为 `.work/runtime/shutdown-boundary-final.log` 与 `.work/runtime/boundary-results/shutdown-boundary-final.trx`，全部项目产物仍隔离到 `.work/runtime/shutdown-artifacts`。没有重跑上一轮已有效的 97 项及离屏 shutdown；最终 App/Release 集成由主线程统一执行。
- 本轮未操作真实硬件。设备实际断电/重启后的 LED 行为，以及 Windows 结束会话时驱动阻塞超过关灯预算的情况，仍需实机验收。
