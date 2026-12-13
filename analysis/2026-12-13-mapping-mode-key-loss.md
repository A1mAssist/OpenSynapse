# 键盘映射模式周期性切换导致丢键

采集：`D:\Downloads\OpenSynapse-logs-20261212-233511-015-03c115062ada4912b88c491d7fdef3ce.zip`
（OpenSynapse 1.7.7，23:19:52 启动，23:35 导出）
设备：Razer Huntsman V3 Pro Mini（1532:02B0，1000 Hz），同机还有 Blade 18 (2025) 02C7、Viper V2 Pro 00A6。

## 结论

周期性丢键不是设备固件或 USB 链路问题，而是 OpenSynapse 在每次 `device-watch` 重新发现设备后，
通过“选中设备的基础状态刷新”自动读取键盘映射表。02B0 的映射表并不支持，读取失败后
`Mapping.IsLoaded` 一直为 false，于是下一次刷新再次读取；每次读取都会把键盘切进
**映射设备模式 0x03** 约 2.2–2.6 秒，再切回 0x00。这 2–3 秒内按键不进入系统。

23:35 日志中的完整循环：

```
23:31:31.912  [device-watch] discovery requested (power-status)
23:31:33.054  [razer-hid-02B0] mapping probe failed: NotSupportedException ... status=0x05
23:31:33.300  [razer-hid-02B0] mapping device mode 0x03 requested, now 0x03
23:31:35.879  [razer-hid-02B0] mapping device mode 0x00 requested, now 0x00
```

同一模式在 23:24、23:28、23:29、23:30、23:31 反复出现，间隔 26–60 秒，全部紧跟
`discovery requested (power-status)`。这与 `D:\Downloads\映射模式切换导致丢键.md` 的探针记录一致：
0x03 区间内 RAW 与低层钩子两路都没有按键事件，退出 OpenSynapse 后不再复现。

## 根因调用链

1. `src\OpenSynapse.App\ViewModels\RefreshWorkspace.cs` 的 discovery/refresh 调用
   `_razerHid.RefreshSelectedStateAsync`。
2. `src\OpenSynapse.App\ViewModels\RazerHidWorkspace.cs` 调
   `selectedDevice.LoadBasicStateAsync`。
3. `src\OpenSynapse.App\ViewModels\RazerHidDeviceViewModel.Basic.cs` 的
   `LoadBasicStateCoreAsync` 末尾原先无条件调用 `LoadMappingIfNeededAsync`。
   02B0 的映射读取失败后 `Mapping.IsLoaded` 仍为 false，所以每次刷新都会重读。
4. `RazerHidDeviceViewModel.Mapping.cs` → `RazerHidMappingViewModel.Read.cs` →
   `RazerMappingTransport.cs` → `RazerHidDeviceService.Mapping.Mode.cs`。
5. 键盘在 `RunMappingModeSessionAsync` 的 `!normalModeRead` 分支进入
   `WithMappingModeAsync` → `EnterMappingDriverModeAsync` 发 0x03；
   `finally` 的 `RestoreMappingDeviceModeAsync` 发 0x00。2–3 秒的静默就来自这里。

## 修复

- **周期刷新不再自动读映射**：删除 `LoadBasicStateCoreAsync` 末尾的
  `LoadMappingIfNeededAsync`；映射只在用户打开映射页、点击“读取”、真实切换板载配置
  或显式应用映射时读取。
- **板载配置刷新只对真实换槽重读映射**：`OnboardProfileRefresh` 比较
  `active != ActiveOnboardProfileId`，活动配置读取抖动不再触发 0x03。
- **映射不可用会话缓存**：`RazerHidMappingViewModel` 增加 `_readUnavailable`；
  `RazerHidDeviceService` 增加按 instanceId 的 `_mappingReadUnavailable`。
  自动读取命中缓存时直接抛 `NotSupportedException`，不进入 `WithMappingModeAsync`；
  显式 `ReadAsync(force: true)` 会清除缓存并允许重试一次。
- **探测负缓存**：`RazerHidDeviceService.Probe.cs` 增加按
  `(devicePath, productId)` 的 `_mappingProbeUnavailable`；只有按钮表、键表和
  assignment 三个探测都返回 `NotSupportedException` 时才缓存，后续 discovery 跳过。
- **映射页自动加载尊重负缓存**：`RazerMappingView` 在控件进入可见树或
  `DataContext` 变化时触发 `EnsureLoadedAsync()`，不会清掉会话负缓存；
  只有点击“读取”才走 `ReadAsync(force: true)` 显式重试。
- **传输层双重保护**：`RazerHidMappingTransport` 在服务级
  `IsMappingUnavailable` 命中时直接执行读取动作，不再先进入 `0x03`；
  即使设备刷新重建了映射 ViewModel，也不会周期性切模式。
- **恢复保证**：`RazerHidDeviceService.Mapping.Mode.cs` 的进入/退出和 finally 恢复逻辑
  未改动，02CF、盲切和私有密钥运行时持有的既有分支保持原样。

## 验证

- `dotnet build OpenSynapse.slnx -c Debug --no-restore`：通过，0 警告 0 错误。
- `MappingModeRefreshTests`：标记不可用后 `GetMappingButtonIdsAsync` 抛
  `NotSupportedException` 且零模式写入；清除后写入序列为 `0x03, 0x00`，最终停在 `0x00`。
- `RazerMappingModeSessionTests | KeyboardMappingStartupTests`：58 项通过。
- `RazerHidMappingTests | KeyboardMediaMappingTests | RazerBleMappingModeTests |
  RazerBleMappingServiceTests`：212 项通过。
- `MappingReadCacheTests`：设备刷新重新绑定映射控件后不重复读取；只有显式
  `allowRetry: true` 才再次进入读取。
- 映射相关定向回归：`MappingModeRefreshTests`、`KeyboardMappingStartupTests`、
  `RazerHidMappingRefreshTests`、`RazerMappingModeSessionTests`、
  `RazerKeypadMappingSessionTests` 共 71 项通过。
- `MappingReadCacheTests`：覆盖同实例自动加载不重试，以及服务级负缓存命中时
  `RunInMappingModeAsync` 不触碰 HID 传输。

## 剩余风险

- 未做真实 02B0 复测；需要观察 refresh/discovery 时不再出现
  `mapping device mode 0x03`。开盖或真实切换板载配置后仍会切一次 0x03 并恢复 0x00。
- 02B0 的 `02:84` 按钮表探测仍会返回一次 `NotSupportedException`（键表探测成功，
  不能把整个映射判为不可用）；该探测走裸 transport，不切 0x03。
- 负缓存是会话级的；设备重连到同一路径且固件状态变化时，可能需要重启应用或显式读取。
