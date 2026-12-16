using System.ComponentModel;
using System.IO;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using ViGEmAxis = Nefarius.ViGEm.Client.Targets.Xbox360.Xbox360Axis;
using ViGEmButton = Nefarius.ViGEm.Client.Targets.Xbox360.Xbox360Button;
using ViGEmSlider = Nefarius.ViGEm.Client.Targets.Xbox360.Xbox360Slider;

namespace OpenSynapse.Windows.Devices;

public enum RazerVirtualGamepadAxis
{
    LeftTrigger = 0,
    RightTrigger = 1,
    LeftStickX = 2,
    LeftStickY = 3,
    RightStickX = 4,
    RightStickY = 5,
}

public enum RazerAnalogAxisDirection
{
    Positive = 0,
    Negative = 1,
}

/// <summary>
/// Single virtual Xbox 360 buttons. Values are the XInput bit masks used by Synapse's
/// controller preset and by ViGEm's Xbox 360 target.
/// </summary>
public enum RazerVirtualGamepadButton : ushort
{
    DpadUp = 0x0001,
    DpadDown = 0x0002,
    DpadLeft = 0x0004,
    DpadRight = 0x0008,
    Menu = 0x0010,
    View = 0x0020,
    LeftStick = 0x0040,
    RightStick = 0x0080,
    LeftBumper = 0x0100,
    RightBumper = 0x0200,
    Guide = 0x0400,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
}

public readonly record struct RazerVirtualGamepadState(
    byte LeftTrigger,
    byte RightTrigger,
    short LeftThumbX,
    short LeftThumbY,
    short RightThumbX,
    short RightThumbY,
    ushort Buttons)
{
    public static RazerVirtualGamepadState Neutral => default;

    public bool IsNeutral =>
        LeftTrigger == 0 && RightTrigger == 0 &&
        LeftThumbX == 0 && LeftThumbY == 0 &&
        RightThumbX == 0 && RightThumbY == 0 &&
        Buttons == 0;
}

public enum RazerVirtualGamepadUnavailableReason
{
    NoBackend,
    DriverMissing,
    AccessDenied,
    UnsupportedPlatform,
    NativeLoadFailed,
    NoFreeSlot,
    ConnectFailed,
    OutputFailed,
}

public sealed class RazerVirtualGamepadUnavailableException(
    RazerVirtualGamepadUnavailableReason reason,
    string message,
    Exception? innerException = null) : Exception(message, innerException)
{
    public RazerVirtualGamepadUnavailableReason Reason { get; } = reason;
}

public enum RazerVirtualGamepadStatusKind
{
    Unsupported,
    Idle,
    Available,
    Unavailable,
}

public sealed record RazerVirtualGamepadStatus(
    RazerVirtualGamepadStatusKind Kind,
    RazerVirtualGamepadUnavailableReason? Reason = null,
    string? Detail = null)
{
    public static RazerVirtualGamepadStatus Unsupported =>
        new(RazerVirtualGamepadStatusKind.Unsupported, null, "This device does not expose a virtual gamepad output.");

    public static RazerVirtualGamepadStatus Idle(string backend) =>
        new(RazerVirtualGamepadStatusKind.Idle, null, backend);

    public static RazerVirtualGamepadStatus Available(string backend) =>
        new(RazerVirtualGamepadStatusKind.Available, null, backend);

    public static RazerVirtualGamepadStatus Unavailable(
        RazerVirtualGamepadUnavailableReason reason,
        string detail) =>
        new(RazerVirtualGamepadStatusKind.Unavailable, reason, detail);

    public bool IsUsable => Kind is RazerVirtualGamepadStatusKind.Idle or RazerVirtualGamepadStatusKind.Available;
}

/// <summary>
/// Minimal, synchronous virtual-controller boundary. The runtime owns serialization,
/// coalescing and rate limiting; a backend only performs one connect/submit/disconnect
/// operation at a time and never installs drivers or requires elevation.
/// </summary>
public interface IRazerVirtualGamepadOutput : IDisposable
{
    string BackendName { get; }

    int MaxOutputRateHz { get; }

    void Connect();

    void Submit(RazerVirtualGamepadState state);

    void Disconnect();
}

/// <summary>
/// Optional ViGEm backend. ViGEmBus is a separately installed kernel driver; the client
/// library is managed and embeds its native SDK. When the driver is missing this adapter
/// throws <see cref="RazerVirtualGamepadUnavailableException"/> so the keypad keeps its
/// ordinary keyboard/mouse mappings and reports the gamepad output as unavailable.
/// </summary>
public sealed class RazerViGEmVirtualGamepadOutput : IRazerVirtualGamepadOutput
{
    public const int DefaultOutputRateHz = 250;
    private const string Name = "ViGEmBus (Xbox 360)";

    private static readonly (RazerVirtualGamepadButton Mask, ViGEmButton Target)[] ButtonTable =
    [
        (RazerVirtualGamepadButton.A, ViGEmButton.A),
        (RazerVirtualGamepadButton.B, ViGEmButton.B),
        (RazerVirtualGamepadButton.X, ViGEmButton.X),
        (RazerVirtualGamepadButton.Y, ViGEmButton.Y),
        (RazerVirtualGamepadButton.LeftBumper, ViGEmButton.LeftShoulder),
        (RazerVirtualGamepadButton.RightBumper, ViGEmButton.RightShoulder),
        (RazerVirtualGamepadButton.View, ViGEmButton.Back),
        (RazerVirtualGamepadButton.Menu, ViGEmButton.Start),
        (RazerVirtualGamepadButton.LeftStick, ViGEmButton.LeftThumb),
        (RazerVirtualGamepadButton.RightStick, ViGEmButton.RightThumb),
        (RazerVirtualGamepadButton.DpadUp, ViGEmButton.Up),
        (RazerVirtualGamepadButton.DpadDown, ViGEmButton.Down),
        (RazerVirtualGamepadButton.DpadLeft, ViGEmButton.Left),
        (RazerVirtualGamepadButton.DpadRight, ViGEmButton.Right),
        (RazerVirtualGamepadButton.Guide, ViGEmButton.Guide),
    ];

    private ViGEmClient? _client;
    private IXbox360Controller? _controller;
    private bool _connected;
    private bool _disposed;

    public string BackendName => Name;

    public int MaxOutputRateHz => DefaultOutputRateHz;

    /// <summary>
    /// Opens the ViGEm bus handle once and closes it again. No controller is created
    /// or connected and nothing is installed, so this only reports whether the driver
    /// is usable before a mapping session exists.
    /// </summary>
    public static RazerVirtualGamepadStatus Probe()
    {
        try
        {
            using var client = new ViGEmClient();
            return RazerVirtualGamepadStatus.Idle(Name);
        }
        catch (Exception exception)
        {
            var translated = Translate(exception, RazerVirtualGamepadUnavailableReason.ConnectFailed);
            return RazerVirtualGamepadStatus.Unavailable(translated.Reason, translated.Message);
        }
    }

    public void Connect()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_connected) return;
        try
        {
            _client ??= new ViGEmClient();
            if (_controller is null)
            {
                _controller = _client.CreateXbox360Controller();
                _controller.AutoSubmitReport = false;
            }

            _controller.Connect();
            _connected = true;
            ApplyStateCore(RazerVirtualGamepadState.Neutral);
            _controller.SubmitReport();
        }
        catch (Exception exception)
        {
            _connected = false;
            DisposeNative();
            throw Translate(exception, RazerVirtualGamepadUnavailableReason.ConnectFailed);
        }
    }

    public void Submit(RazerVirtualGamepadState state)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_connected || _controller is null)
            throw new RazerVirtualGamepadUnavailableException(
                RazerVirtualGamepadUnavailableReason.OutputFailed,
                "The virtual gamepad is not connected.");
        try
        {
            ApplyStateCore(state);
            _controller.SubmitReport();
        }
        catch (Exception exception)
        {
            throw Translate(exception, RazerVirtualGamepadUnavailableReason.OutputFailed);
        }
    }

    public void Disconnect()
    {
        if (_disposed || _controller is null)
        {
            _connected = false;
            return;
        }

        try
        {
            if (_connected)
            {
                ApplyStateCore(RazerVirtualGamepadState.Neutral);
                _controller.SubmitReport();
            }

            _controller.Disconnect();
        }
        finally
        {
            _connected = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        try
        {
            if (_connected)
            {
                try
                {
                    ApplyStateCore(RazerVirtualGamepadState.Neutral);
                    _controller?.SubmitReport();
                    _controller?.Disconnect();
                }
                catch
                {
                    // Best-effort cleanup during process/session shutdown.
                }
            }
            else
            {
                _controller?.Disconnect();
            }
        }
        finally
        {
            _connected = false;
            DisposeNative();
            _disposed = true;
        }
    }

    private void ApplyStateCore(RazerVirtualGamepadState state)
    {
        var controller = _controller ?? throw new InvalidOperationException("The virtual gamepad has not been created.");
        controller.SetSliderValue(ViGEmSlider.LeftTrigger, state.LeftTrigger);
        controller.SetSliderValue(ViGEmSlider.RightTrigger, state.RightTrigger);
        controller.SetAxisValue(ViGEmAxis.LeftThumbX, state.LeftThumbX);
        controller.SetAxisValue(ViGEmAxis.LeftThumbY, state.LeftThumbY);
        controller.SetAxisValue(ViGEmAxis.RightThumbX, state.RightThumbX);
        controller.SetAxisValue(ViGEmAxis.RightThumbY, state.RightThumbY);
        foreach (var (mask, target) in ButtonTable)
        {
            controller.SetButtonState(target, (state.Buttons & (ushort)mask) != 0);
        }
    }

    private void DisposeNative()
    {
        try { _controller?.Disconnect(); }
        catch { /* The bus may already have removed the virtual target. */ }
        _controller = null;
        try { _client?.Dispose(); }
        catch { /* Disposal is best-effort after a failed connect or at shutdown. */ }
        _client = null;
    }

    private static RazerVirtualGamepadUnavailableException Translate(
        Exception exception,
        RazerVirtualGamepadUnavailableReason fallback)
    {
        if (exception is RazerVirtualGamepadUnavailableException unavailable)
            return unavailable;

        var unwrapped = exception is TypeInitializationException { InnerException: { } inner } ? inner : exception;
        var reason = unwrapped switch
        {
            VigemBusNotFoundException or VigemBusInvalidHandleException or VigemBusVersionMismatchException =>
                RazerVirtualGamepadUnavailableReason.DriverMissing,
            VigemBusAccessFailedException => RazerVirtualGamepadUnavailableReason.AccessDenied,
            VigemNoFreeSlotException => RazerVirtualGamepadUnavailableReason.NoFreeSlot,
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException =>
                RazerVirtualGamepadUnavailableReason.NativeLoadFailed,
            UnauthorizedAccessException => RazerVirtualGamepadUnavailableReason.AccessDenied,
            Win32Exception or IOException when unwrapped is not VigemTargetNotPluggedInException =>
                fallback,
            _ => fallback,
        };
        var message = unwrapped switch
        {
            VigemBusNotFoundException =>
                "ViGEmBus is not installed or its service is not running.",
            VigemBusAccessFailedException =>
                "Access to ViGEmBus was denied.",
            VigemBusVersionMismatchException =>
                "The installed ViGEmBus version is not compatible with this client.",
            VigemNoFreeSlotException =>
                "ViGEmBus has no free virtual controller slot.",
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException =>
                "The ViGEm client native library could not be loaded.",
            _ => string.IsNullOrWhiteSpace(unwrapped.Message) ? fallback.ToString() : unwrapped.Message,
        };
        return new RazerVirtualGamepadUnavailableException(reason, message, exception);
    }
}
