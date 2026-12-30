using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>Device-scoped mouse mappings installed before entering driver mode.</summary>
internal sealed class RazerMouseHostMappingSession : IAsyncDisposable
{
    // The 0086 bundle maps RepeatScrollLeft/Right switches to *vertical* scroll by default.
    // A tilt-only macro needs the device channel even without a private key or HyperShift.
    internal static bool IsBasiliskUltimate(ushort productId) => RazerProductAliases.Canonical(productId) == 0x0086;
    internal static bool RequiresTiltHost(ushort productId, MacroInput input) =>
        input is { Kind: MacroInputKind.MouseWheel, WheelHorizontal: true } && IsBasiliskUltimate(productId);

    private static bool HasTiltSwitches(ushort productId) => productId == 0x00B4 || IsBasiliskUltimate(productId);
    private static readonly uint[] DefaultMouseHooks =
        [0x0003, 0x000C, 0x0030, 0x00C0, 0x0300, 0x00780400, 0xFF880400];
    private static readonly uint[] HorizontalWheelMouseHooks =
        [.. DefaultMouseHooks, 0x00780800, 0xFF880800];
    // RzCommon searches in reverse order. Register the switch pairs last so
    // the high word of a signed wheel delta cannot match a tilt edge first.
    private static readonly uint[] TiltMouseHooks =
        [.. HorizontalWheelMouseHooks, RazerFilterInputProtocol.MouseTiltLeftHook, RazerFilterInputProtocol.MouseTiltRightHook];

    internal static uint[] MouseHooksFor(ushort productId,
        IReadOnlyDictionary<(byte Button, byte Mode), RazerHidButtonAssignment> assignments)
    {
        if (!assignments.Keys.Any(key => key.Button is 0x34 or 0x35)) return DefaultMouseHooks;
        return HasTiltSwitches(productId) ? TiltMouseHooks : HorizontalWheelMouseHooks;
    }

    private readonly RazerFilterInputHost _host;
    private readonly RazerKeypadMappingRuntime _runtime;
    private readonly RazerFilterMacroInputSink _sink;
    private readonly BladeRecoveryClient _recovery;
    private readonly Task? _privateInputCompletion;
    private readonly Action<string>? _log;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
    private readonly IReadOnlyList<ButtonMappingProfile> _mappings;
    private readonly IReadOnlyDictionary<(byte Button, byte Mode), RazerHidButtonAssignment> _assignments;
    private MacroInputHook? _horizontalWheelHook;
    private long _lastHorizontalTick;

    private RazerMouseHostMappingSession(string featurePath, ushort productId,
        IReadOnlyList<ButtonMappingProfile> mappings,
        IReadOnlyDictionary<(byte Button, byte Mode), RazerHidButtonAssignment> assignments,
        RazerFilterInputHost host, RazerKeypadMappingRuntime runtime,
        RazerFilterMacroInputSink sink, BladeRecoveryClient recovery, Task? privateInputCompletion, Action<string>? log)
    {
        FeaturePath = featurePath;
        ProductId = productId;
        _mappings = mappings.Select(row => new ButtonMappingProfile
        {
            ButtonId = row.ButtonId, Mode = row.Mode, FunctionId = row.FunctionId,
            FunctionData = row.FunctionData?.ToList(),
        }).ToArray();
        _assignments = assignments;
        _host = host;
        _runtime = runtime;
        _sink = sink;
        _recovery = recovery;
        _privateInputCompletion = privateInputCompletion;
        _log = log;
    }

    internal string FeaturePath { get; }
    internal ushort ProductId { get; }
    internal bool IsRunning => _disposeTask is null && !_host.Completion.IsCompleted &&
        !_recovery.Completion.IsCompleted && !_runtime.Completion.IsCompleted && _privateInputCompletion?.IsCompleted != true;
    // 00B5 shares configuration identity with 00B4, but not its USB filter channel.
    internal static bool IsEnabled(ushort productId) =>
        productId != 0x00B5 && !RazerMousePrivateKeyRuntime.RequiresFirmwareDpiPower(productId) &&
        RazerHidDeviceCatalog.BuiltIn.Find(0x1532, RazerProductAliases.Canonical(productId))?.Category == DeviceCategory.Mouse &&
        (RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(productId) ||
         RazerSpecialKeyMap.TryGetEmbeddedSource(productId, out _));

    internal bool Matches(string featurePath, IReadOnlyList<ButtonMappingProfile> mappings, Task? privateInputCompletion) =>
        IsRunning && (_privateInputCompletion is null || ReferenceEquals(_privateInputCompletion, privateInputCompletion)) &&
        StringComparer.OrdinalIgnoreCase.Equals(FeaturePath, featurePath) &&
        _mappings.Count == mappings.Count && _mappings.All(row => mappings.Any(other =>
            row.ButtonId == other.ButtonId && row.Mode == other.Mode && row.FunctionId == other.FunctionId &&
            (row.FunctionData ?? []).SequenceEqual(other.FunctionData ?? [])));

    internal static IReadOnlyDictionary<(byte Button, byte Mode), RazerHidButtonAssignment> PrepareAssignments(
        ushort productId, IReadOnlyList<ButtonMappingProfile> mappings)
    {
        var hostRows = new List<ButtonMappingProfile>();
        var nativeRows = new Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>();
        var isNaga = RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(productId);
        foreach (var source in mappings)
        {
            var row = source;
            var input = RazerMouseMacroTriggerResolver.Resolve(productId, source.ButtonId, isNaga);
            var button = input?.Kind == MacroInputKind.MouseButton ? (byte)input.MouseButton :
                input?.Kind == MacroInputKind.MouseWheel && input.WheelHorizontal ? input.WheelDelta > 0 ? (byte)0x35 : (byte)0x34 :
                input?.Kind == MacroInputKind.RazerKey && RazerSpecialKeyMap.TryResolveButtonId(productId, (byte)input.RazerKeyCode, out var canonical)
                    ? canonical : source.ButtonId;
            if (button != source.ButtonId) row = new ButtonMappingProfile
            {
                ButtonId = button, Mode = source.Mode, FunctionId = source.FunctionId, FunctionData = source.FunctionData,
            };
            if (row.FunctionId is null) continue;
            if (row.Mode > 1) throw new NotSupportedException("Unknown mouse mapping layer.");
            if (row.FunctionId == RazerHidMappingFunctions.RazerKey &&
                row.FunctionData is { Count: 1 } && row.FunctionData[0] == 89)
            {
                // RazerKey/HyperShift is an action, not a private input code.
                // Older profiles and the shared action editor can select it on
                // an ordinary mouse button; the host must track the same layer
                // ownership as the firmware ModeButtonkey action.
                row = new ButtonMappingProfile
                {
                    ButtonId = row.ButtonId, Mode = row.Mode,
                    FunctionId = RazerHidMappingFunctions.ModeButtonkey, FunctionData = [1],
                };
            }
            var isPrivate = RazerSpecialKeyMap.TryResolve(productId, row.ButtonId, out _);
            var isNagaButton = isNaga && input is not null;
            if (!isPrivate && !isNagaButton &&
                row.ButtonId is not (>= 1 and <= 5) && !RazerKeypadMappingRuntime.IsMouseWheelButton(row.ButtonId))
                throw new NotSupportedException($"Mouse host mapping cannot identify button 0x{row.ButtonId:X2}.");
            if (IsNativeAssignment(row.FunctionId.Value, row.FunctionData ?? []))
            {
                nativeRows[(row.ButtonId, row.Mode ?? 0)] = new(row.ButtonId, row.Mode ?? 0,
                    row.FunctionId.Value, row.FunctionData?.ToArray() ?? []);
                continue;
            }
            hostRows.Add(row);
        }
        var assignments = RazerKeypadMappingRuntime.ToMouseAssignments(hostRows, out var unsupported);
        if (unsupported.Count > 0)
        {
            var details = hostRows.Where(row => unsupported.Contains(row.ButtonId))
                .Select(row => $"button=0x{row.ButtonId:X2} layer={row.Mode ?? 0} " +
                    $"function=0x{row.FunctionId:X2} data={Convert.ToHexString(row.FunctionData?.ToArray() ?? [])}");
            var error = new NotSupportedException("Mouse host mapping cannot reproduce button(s): " +
                string.Join(", ", unsupported));
            error.Data["MouseHostMappingAssignments"] = string.Join("; ", details);
            throw error;
        }
        var result = new Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>(nativeRows);
        foreach (var pair in assignments) result[pair.Key] = pair.Value;
        return result;
    }

    // The assigned action, not the physical key's factory purpose, selects the native handler.
    private static bool IsNativeAssignment(byte function, IReadOnlyList<byte> data) =>
        function == RazerHidMappingFunctions.RazerKey && data.Count == 1 && data[0] is 32 or 33 or 80 or 82 or 84 ||
        function == RazerHidMappingFunctions.Profile && data.Count > 0 ||
        function == RazerHidMappingFunctions.Dpi && data.Count == 1 && data[0] is 1 or 2 or 6 or 7 ||
        function == RazerHidMappingFunctions.Dpi && data.Count == 5 && data[0] == 5 ||
        function == RazerHidMappingFunctions.ScrollWheelMode && data.Count == 1 && data[0] == 1;

    // Called before the ordinary macro input path; the callback below re-enters
    // with an explicit layer and must not route through this method again.
    internal bool TryProcessPrivateInput(MacroInput input, bool isDown)
    {
        if (!IsRunning || input.Kind != MacroInputKind.RazerKey || input.DeviceId != ProductId) return false;
        if (input.RazerKeyCode is < 0 or > byte.MaxValue ||
            !RazerSpecialKeyMap.TryResolveButtonId(ProductId, (byte)input.RazerKeyCode, out var button) ||
            !_assignments.Keys.Any(key => key.Button == button)) return false;
        if (button is 0x34 or 0x35)
            _log?.Invoke(
                $"horizontal wheel received: source=private-key, key={input.RazerKeyCode}, " +
                $"direction={(button == 0x34 ? "left" : "right")}, down={isDown}");
        try { _runtime.ProcessButtonAsync(button, isDown).GetAwaiter().GetResult(); }
        catch (NotSupportedException exception)
        {
            // ProcessButtonAsync has already released any partial outputs. A
            // reassigned action this mouse cannot express must not tear down the
            // whole host-mapping session and force every button through a resync.
            _log?.Invoke($"private input action not supported: {exception.Message}");
            return true;
        }
        catch
        {
            _ = StopAfterInputFailureAsync();
            throw;
        }
        return true;
    }

    private async Task StopAfterInputFailureAsync()
    {
        try { await DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception) { _log?.Invoke($"mouse private-input cleanup failed: {exception.Message}"); }
    }

    internal static async Task<RazerMouseHostMappingSession> StartAsync(
        string featurePath, ushort productId, string instanceId,
        IReadOnlyList<ButtonMappingProfile> mappings,
        IReadOnlyList<ButtonMappingProfile> profileMappings,
        Task? privateInputCompletion,
        Func<MacroInput, bool, bool, bool> onInput,
        Func<RazerHidButtonAssignment, bool, CancellationToken, Task> nativeAction,
        Action<string>? log, CancellationToken cancellationToken,
        IMacroInputSink? keyboardFallback = null)
    {
        if (!IsEnabled(productId)) throw new NotSupportedException("Host mapping is not enabled for this mouse.");
        var assignments = PrepareAssignments(productId, mappings);
        var needsPrivateInput = !RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(productId) ||
            assignments.Keys.Any(key => RazerSpecialKeyMap.TryResolve(productId, key.Button, out _));
        if (needsPrivateInput && (privateInputCompletion is null || privateInputCompletion.IsCompleted))
            throw new IOException("The mouse private-key input reader has stopped.");
        // A side-only channel must not depend on a reader it never uses.
        if (!needsPrivateInput) privateInputCompletion = null;
        var keyboardHooks = RazerNagaSideButtonResolver.GetKeyboardHooks(productId);
        var mouseHooks = MouseHooksFor(productId, assignments);
        var endpoint = await RazerFilterEndpointDiscovery.DiscoverProduct710ForFeatureAsync(
            featurePath, productId, cancellationToken).ConfigureAwait(false)
            ?? throw new IOException("No RZCONTROL endpoint matched this mouse instance. Install its Razer filter driver.");
        var recoveryPath = Path.Combine(AppContext.BaseDirectory, "OpenSynapse.RecoveryHost.exe");
        if (!File.Exists(recoveryPath)) throw new IOException("OpenSynapse.RecoveryHost.exe is missing. Repair the installation.");
        var marker = "mouse-" + string.Concat(instanceId.Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_')) + ".json";
        var recovery = await BladeRecoveryClient.StartAsync(recoveryPath, AppDataPaths.Combine(marker),
            featurePath, endpoint, keyboardHooks, TimeSpan.FromSeconds(5), cancellationToken,
            mouseHooks: mouseHooks, restoreDeviceMode: false).ConfigureAwait(false);
        RazerFilterMacroInputSink? sink = null;
        RazerKeypadMappingRuntime? runtime = null;
        RazerFilterInputHost? host = null;
        RazerMouseHostMappingSession? session = null;
        try
        {
            sink = RazerFilterMacroInputSink.CreateForMouse(endpoint, log, keyboardFallback);
            runtime = RazerKeypadMappingRuntime.CreateForMouse(instanceId, productId, assignments, sink,
                tryHandleInput: onInput,
                heldOutputsChanged: keys => recovery.UpdateSyntheticKeys(keys.Select(RazerKeypadMappingSession.ToRecoveryKey).ToArray()),
                nativeAction: nativeAction);
            var tiltSwitches = HasTiltSwitches(productId);
            host = new RazerFilterInputHost(endpoint, keyboardHooks, input =>
            {
                if (!tiltSwitches && input.Kind == BladeMappingInputKind.MouseWheel && input.Extended)
                {
                    if (session?.TryDispatchHorizontal(input.Code, "filter") == true) return;
                }
                Dispatch(runtime, input, log);
            }, mouseHooks: mouseHooks);
            if (recovery.Completion.IsCompleted) throw new IOException("Mouse recovery host stopped before input hooks were enabled.");
            await host.StartAsync(cancellationToken).ConfigureAwait(false);
            session = new RazerMouseHostMappingSession(featurePath, productId, profileMappings, assignments, host, runtime, sink, recovery, privateInputCompletion, log);
            if (!session.IsRunning) throw new IOException("Mouse input channel stopped during startup.");
            // A global fallback would also consume another mouse's horizontal scroll.
            if (!tiltSwitches) session.StartHorizontalWheelFallback();
            _ = session.SuperviseAsync();
            log?.Invoke(
                $"1532:{productId:X4} mouse host mapping ready for {instanceId}; " +
                $"mouse hooks={string.Join(", ", mouseHooks.Select(static hook => $"0x{hook:X8}"))}; " +
                $"horizontal wheel fallback={(session.HorizontalWheelFallbackActive ? "enabled" : "disabled")}");
            return session;
        }
        catch
        {
            if (session is not null) await session.DisposeAsync().ConfigureAwait(false);
            else
            {
                try { if (host is not null) await host.DisposeAsync().ConfigureAwait(false); }
                finally
                {
                    try { if (runtime is not null) await runtime.DisposeAsync().ConfigureAwait(false); }
                    finally
                    {
                        try { if (sink is not null) await sink.DisposeAsync().ConfigureAwait(false); }
                        finally
                        {
                            try { await recovery.RecoverAndShutdownAsync().ConfigureAwait(false); }
                            finally { await recovery.DisposeAsync().ConfigureAwait(false); }
                        }
                    }
                }
            }
            throw;
        }
    }

    internal static byte ResolveInputButton(ushort productId, BladeMappingInputEvent input) => input.Kind switch
    {
        BladeMappingInputKind.Keyboard when input.Code is >= 0 and <= ushort.MaxValue &&
            RazerNagaSideButtonResolver.TryResolveKeyboardInput(productId, (ushort)input.Code, input.Extended, out var side) => side,
        BladeMappingInputKind.MouseButton when input.Code is >= 1 and <= 5 => (byte)input.Code,
        BladeMappingInputKind.MouseTilt when HasTiltSwitches(productId) && input.Code is -1 or 1 =>
            input.Code > 0 ? (byte)0x35 : (byte)0x34,
        BladeMappingInputKind.MouseWheel when input.Extended => input.Code > 0 ? (byte)0x35 : (byte)0x34,
        BladeMappingInputKind.MouseWheel when input.Code > 0 => 0x09,
        BladeMappingInputKind.MouseWheel when input.Code < 0 => 0x0A,
        BladeMappingInputKind.RazerKey => ResolveRazerKeyButton(productId, input.Code),
        _ => 0,
    };

    // The filter driver forwards report 4 key bytes as RazerKey frames. The
    // mapping page ids are derived from the same private-key table.
    private static byte ResolveRazerKeyButton(ushort productId, int code) =>
        code is >= 0 and <= byte.MaxValue &&
        RazerSpecialKeyMap.TryResolveButtonId(productId, (byte)code, out var button)
            ? button
            : (byte)0;

    // Only sessions with the low-level fallback need cross-source deduplication.
    internal bool TryDispatchHorizontal(int delta, string source)
    {
        if (!IsRunning || delta == 0) return false;
        var button = delta > 0 ? (byte)0x35 : (byte)0x34;
        if (!_assignments.Keys.Any(key => key.Button == button)) return false;

        var now = Environment.TickCount64;
        var previous = Interlocked.Read(ref _lastHorizontalTick);
        var dispatched = now - previous >= 150 &&
            Interlocked.CompareExchange(ref _lastHorizontalTick, now, previous) == previous;
        var mode = _runtime.IsHyperShiftHeld ? (byte)1 : (byte)0;
        var assignment = _assignments.GetValueOrDefault((button, mode));
        _log?.Invoke(
            $"horizontal wheel received: source={source}, direction={(button == 0x34 ? "left" : "right")}, " +
            $"delta={delta}, dispatched={dispatched}, action=0x{assignment?.FunctionId ?? 0:X2}, " +
            $"data={Convert.ToHexString(assignment?.Data.ToArray() ?? [])}");
        if (!dispatched) return true;

        _runtime.ProcessButtonAsync(button, isDown: true).GetAwaiter().GetResult();
        return true;
    }

    internal bool HorizontalWheelFallbackActive => _horizontalWheelHook is not null;

    private void StartHorizontalWheelFallback()
    {
        if (!_assignments.Keys.Any(key => key.Button is 0x34 or 0x35))
        {
            _log?.Invoke("horizontal wheel fallback not required: no 0x34/0x35 assignment");
            return;
        }

        try
        {
            _horizontalWheelHook = new MacroInputHook(evt =>
            {
                if (evt.Input.Kind != MacroInputKind.MouseWheel ||
                    !evt.Input.WheelHorizontal) return false;
                return TryDispatchHorizontal(evt.Input.WheelDelta, "low-level");
            }, _log)
            {
                SkipRazerDeviceReaders = true,
            };
            _horizontalWheelHook.SetLowLevelHooks(MacroLowLevelHooks.Mouse);
            _horizontalWheelHook.Start();
            _log?.Invoke("horizontal wheel fallback active (low-level; Razer HID readers skipped)");
        }
        catch (Exception exception)
        {
            _log?.Invoke($"horizontal wheel fallback unavailable: {exception.Message}");
            _horizontalWheelHook?.Dispose();
            _horizontalWheelHook = null;
        }
    }

    internal static void Dispatch(
        RazerKeypadMappingRuntime runtime,
        BladeMappingInputEvent input,
        Action<string>? log)
    {
        var button = ResolveInputButton(runtime.ProductId, input);
        if (button == 0)
        {
            if (input.Kind == BladeMappingInputKind.RazerKey && input.Code != 0)
                log?.Invoke($"unmapped razer key: source=filter, code={input.Code}, down={input.IsDown}");
            return;
        }
        if (input.Kind == BladeMappingInputKind.MouseTilt)
        {
            log?.Invoke($"horizontal wheel received: source=filter-tilt, direction={(button == 0x34 ? "left" : "right")}, down={input.IsDown}");
            runtime.ProcessTiltEdgeAsync(button, input.IsDown).GetAwaiter().GetResult();
            return;
        }
        if (input.Kind == BladeMappingInputKind.RazerKey && button is 0x34 or 0x35)
            log?.Invoke(
                $"horizontal wheel received: source=filter, key={input.Code}, " +
                $"direction={(button == 0x34 ? "left" : "right")}, down={input.IsDown}");
        var count = input.Kind == BladeMappingInputKind.MouseWheel ? Math.Max(1, Math.Abs((long)input.Code) / 120) : 1;
        for (long tick = 0; tick < count; tick++)
            runtime.ProcessButtonAsync(button, input.IsDown).GetAwaiter().GetResult();
    }

    private async Task SuperviseAsync()
    {
        var completions = new List<Task> { _host.Completion, _recovery.Completion, _runtime.Completion };
        if (_privateInputCompletion is not null) completions.Add(_privateInputCompletion);
        var completed = await Task.WhenAny(completions).ConfigureAwait(false);
        if (_disposeTask is not null) return;
        _log?.Invoke($"1532:{ProductId:X4} mouse mapping stopped; releasing held outputs: {completed.Exception?.GetBaseException().Message}");
        try { await DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception) { _log?.Invoke($"mouse cleanup failed: {exception.Message}"); }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate) return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        var errors = new List<Exception>();
        _horizontalWheelHook?.Dispose();
        _horizontalWheelHook = null;
        try { await _host.DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception) { errors.Add(exception); }
        try { await _runtime.DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception) { errors.Add(exception); }
        try { await _sink.DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception) { errors.Add(exception); }
        try
        {
            if (errors.Count == 0) await _recovery.CompleteNormalShutdownAsync().ConfigureAwait(false);
            else await _recovery.RecoverAndShutdownAsync().ConfigureAwait(false);
        }
        catch (Exception exception) { errors.Add(exception); }
        finally { await _recovery.DisposeAsync().ConfigureAwait(false); }
        if (errors.Count > 0) throw new AggregateException("Mouse host mapping cleanup failed.", errors);
    }
}
