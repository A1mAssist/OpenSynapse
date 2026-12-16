namespace OpenSynapse.Windows.Lighting;

public enum RazerIotReadiness
{
    NotInitialized,
    Ready,
    NativeMissing,
    NativeLoadFailed,
    InitializationFailed,
    CallbackRegistrationFailed,
}

public sealed record RazerIotAvailability(
    RazerIotReadiness Readiness,
    string? Message = null,
    string? DllPath = null,
    string? DllVersion = null)
{
    public bool IsReady => Readiness == RazerIotReadiness.Ready;

    public static readonly RazerIotAvailability NotInitialized = new(RazerIotReadiness.NotInitialized);
}

public sealed record RazerIotDevice(
    ushort VendorId,
    ushort ProductId,
    string Host,
    string? HostName,
    string? MacAddress,
    ulong? Eid,
    RazerIotProduct Product)
{
    public string DisplayName => string.IsNullOrWhiteSpace(HostName) ? Product.Name : HostName!;

    public string IdentityKey => string.IsNullOrWhiteSpace(MacAddress) ? Host : MacAddress!;
}

public sealed record RazerIotRegionInfo(byte RegionId, byte UpdateRate, byte DataType);

public sealed record RazerIotEffectIdInfo(byte RegionId, IReadOnlyList<byte> EffectIds);

public sealed record RazerIotBrightnessState(byte ProfileId, byte RegionId, byte RawBrightness, int Percent);

public sealed record RazerIotEffectState(
    byte ProfileId,
    byte RegionId,
    byte EffectId,
    byte Flags,
    byte Rate,
    IReadOnlyList<byte> Colors);

public sealed record RazerIotEffectRequest(
    byte ProfileId,
    byte RegionId,
    byte EffectId,
    byte Flags,
    byte Rate,
    IReadOnlyList<byte> Colors);

/// <summary>
/// A frame for one region. Non-Key-Light products require the rectangle dimensions to
/// exactly cover the supplied RGB bytes. Key Light Chroma (030C) uses its official
/// single-row SetChromaFrame path instead of SetChromaFrameV2.
/// </summary>
public sealed record RazerIotFrame(
    byte RegionId,
    int RowStart,
    int RowEnd,
    int ColumnStart,
    int ColumnEnd,
    IReadOnlyList<byte> Colors,
    byte? WhiteLedBrightness = null);

public enum RazerIotFailureKind
{
    NativeUnavailable,
    InvalidArgument,
    TransportRejected,
    Timeout,
    ConnectionFailed,
    CommandFailed,
    MalformedResponse,
    VerificationFailed,
    RollbackFailed,
}

public sealed class RazerIotException : Exception
{
    public RazerIotException(
        string message,
        RazerIotFailureKind kind,
        Exception? innerException = null,
        int? nativeStatus = null,
        bool rollbackAttempted = false,
        bool rollbackSucceeded = false)
        : base(message, innerException)
    {
        Kind = kind;
        NativeStatus = nativeStatus;
        RollbackAttempted = rollbackAttempted;
        RollbackSucceeded = rollbackSucceeded;
    }

    public RazerIotFailureKind Kind { get; }

    public int? NativeStatus { get; }

    public bool RollbackAttempted { get; }

    public bool RollbackSucceeded { get; }

    internal RazerIotException WithRollback(bool attempted, bool succeeded) =>
        new(
            Message + (attempted
                ? succeeded
                    ? " The previous state was restored."
                    : " Restoring the previous state failed."
                : " The previous state could not be restored by this command."),
            Kind,
            InnerException,
            NativeStatus,
            attempted,
            succeeded);
}

public enum RazerIotNativeEventKind
{
    Unknown,
    Mdns,
    Net,
    Esp32,
    Ble,
}

/// <summary>
/// A decoded NodeFFI callback. The native wrapper has three known callback shapes:
/// MDNSEvent discovery, NET_COMM connect/status events, and NET_V25 command responses.
/// </summary>
public sealed record RazerIotNativeEvent(
    RazerIotNativeEventKind EventKind,
    string? EventName,
    int? CommandType,
    string? Host,
    string? HostName,
    string? Mac,
    string? Eid,
    string? VendorId,
    string? ProductId,
    string? CommandName,
    int? StatusCode,
    string? StatusName,
    string? CommandDataJson);
