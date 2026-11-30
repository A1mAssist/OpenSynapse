using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Host mapping for a mouse that a private-key macro put into driver mode. The
/// firmware stops applying the onboard table there, so the profile's rows are
/// reproduced on the device's own RZCONTROL endpoint: the filter reports the
/// press and accepts the replacement. No global hook, so no device guessing and
/// no UIPI hole.
/// <para>
/// Only buttons with a row the host can reproduce are hooked; every other
/// button keeps its native behaviour, so the worst case for a row this build
/// cannot express is that its button goes untouched rather than dead.
/// </para>
/// <para>
/// shortcut: a hard kill while a mapped modifier is held leaves that modifier
/// down until it is tapped. The keypad repairs this with
/// OpenSynapse.RecoveryHost; wire the same host here once this path has been
/// verified on 00B9.
/// </para>
/// </summary>
internal sealed class RazerMouseHostMappingSession : IAsyncDisposable
{
    // Paired button edges, per RazerFilterInputProtocol.WriteMouseHook.
    private const uint BackPair = 0x0000_00C0;
    private const uint ForwardPair = 0x0000_0300;
    private const uint WheelUp = 0x0078_0400;
    private const uint WheelDown = 0xFF88_0400;

    // Grayscale: a product only enters host mapping after its side buttons have
    // been verified on real hardware.
    private static readonly HashSet<ushort> EnabledProducts = [0x00B9];

    private readonly RazerFilterInputHost _host;
    private readonly RazerKeypadMappingRuntime _runtime;
    private readonly RazerFilterMacroInputSink _sink;
    private readonly Action<string>? _log;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;

    private RazerMouseHostMappingSession(
        RazerFilterInputHost host,
        RazerKeypadMappingRuntime runtime,
        RazerFilterMacroInputSink sink,
        Action<string>? log)
    {
        _host = host;
        _runtime = runtime;
        _sink = sink;
        _log = log;
    }

    internal static bool IsEnabled(ushort productId) =>
        EnabledProducts.Contains(RazerProductAliases.Canonical(productId));

    internal static async Task<RazerMouseHostMappingSession?> StartAsync(
        string featurePath,
        ushort productId,
        string instanceId,
        IReadOnlyList<ButtonMappingProfile> mappings,
        Action<MacroInput, bool, bool>? onInput,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled(productId))
        {
            return null;
        }

        var assignments = RazerKeypadMappingRuntime.ToMouseAssignments(mappings, out var unsupported);
        if (unsupported.Count > 0)
        {
            log?.Invoke(
                $"1532:{productId:X4} host mapping leaves button(s) with the firmware: " +
                string.Join(", ", unsupported));
        }

        var hooks = BuildHooks(assignments.Keys);
        if (hooks.Count == 0)
        {
            return null;
        }

        var endpoint = await RazerFilterEndpointDiscovery
            .DiscoverProduct710ForFeatureAsync(featurePath, productId, cancellationToken)
            .ConfigureAwait(false);
        if (endpoint is null)
        {
            log?.Invoke($"1532:{productId:X4} has no RZCONTROL endpoint; the onboard table stays in charge");
            return null;
        }

        RazerFilterMacroInputSink? sink = null;
        RazerKeypadMappingRuntime? runtime = null;
        RazerFilterInputHost? host = null;
        try
        {
            sink = RazerFilterMacroInputSink.CreateForKeypad(endpoint, log);
            runtime = RazerKeypadMappingRuntime.CreateForMouse(
                instanceId, productId, assignments, sink, onInput);
            host = new RazerFilterInputHost(
                endpoint,
                [],
                input => Dispatch(runtime, input, log),
                mouseHooks: hooks);
            await host.StartAsync(cancellationToken).ConfigureAwait(false);
            log?.Invoke(
                $"1532:{productId:X4} host mapping active on {hooks.Count} hook(s): " +
                string.Join(", ", assignments.Keys.Select(key => $"0x{key.Button:X2}")));
            return new RazerMouseHostMappingSession(host, runtime, sink, log);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log?.Invoke($"1532:{productId:X4} host mapping did not start: {exception.Message}");
            if (host is not null) await host.DisposeAsync().ConfigureAwait(false);
            if (runtime is not null) await runtime.DisposeAsync().ConfigureAwait(false);
            if (sink is not null) await sink.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>Blocks the reader thread so a press and its release stay ordered.</summary>
    private static void Dispatch(
        RazerKeypadMappingRuntime runtime,
        BladeMappingInputEvent input,
        Action<string>? log)
    {
        var button = input.Kind switch
        {
            BladeMappingInputKind.MouseButton when input.Code is >= 1 and <= 5 => (byte)input.Code,
            BladeMappingInputKind.MouseWheel when input.Code > 0 => (byte)0x09,
            BladeMappingInputKind.MouseWheel when input.Code < 0 => (byte)0x0A,
            _ => (byte)0,
        };
        if (button == 0)
        {
            return;
        }

        try
        {
            runtime.ProcessButtonAsync(button, input.IsDown).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            // The machine already released its held outputs; the press is lost
            // once, which is visible to the user but never leaves a stuck key.
            log?.Invoke($"1532 mouse host mapping failed for button 0x{button:X2}: {exception.Message}");
        }
    }

    private static List<uint> BuildHooks(IEnumerable<(byte Button, byte Mode)> assignments)
    {
        var hooks = new List<uint>();
        foreach (var (button, _) in assignments)
        {
            var hook = button switch
            {
                4 => BackPair,
                5 => ForwardPair,
                0x09 => WheelUp,
                0x0A => WheelDown,
                _ => 0u,
            };
            if (hook != 0 && !hooks.Contains(hook)) hooks.Add(hook);
        }

        return hooks;
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        var errors = new List<Exception>();
        try
        {
            await _host.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) { errors.Add(exception); }
        try
        {
            await _runtime.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) { errors.Add(exception); }
        try
        {
            await _sink.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) { errors.Add(exception); }
        _log?.Invoke("1532 mouse host mapping stopped");
        if (errors.Count > 0) throw new AggregateException("Mouse host mapping cleanup failed.", errors);
    }
}
