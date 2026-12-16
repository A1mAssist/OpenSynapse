namespace OpenSynapse.Windows.Lighting;

public sealed record RazerIotNativeInitResult(
    bool Success,
    int NativeCode,
    string? Message = null)
{
    public static RazerIotNativeInitResult NotLoaded(string? reason) =>
        new(false, int.MinValue, reason ?? "IoTNative.dll is not loaded.");
}

/// <summary>
/// Low-level seam around Razer's IoTNative.dll. Methods mirror the verified
/// ConfigureFFI table; no SDK calls are synthesized above what the DLL exports.
/// </summary>
public interface IRazerIotNative : IDisposable
{
    bool IsLoaded { get; }

    string? DllPath { get; }

    string? DllVersion { get; }

    string? LoadFailure { get; }

    event Action<string>? RawEvent;

    RazerIotNativeInitResult Initialize();

    bool StartMdnsScan(int durationMs);

    bool StopMdnsScan();

    bool IsNetDeviceConnected(string host);

    int ConnectNetDevice(string host, int timeoutMs);

    int DisconnectNetDevice(string host);

    int RunCmdFw25(string host, string commandName, string payloadJson, int payloadLength, bool isUdp);

    int RunCmdEsp32(string host, string commandName, string payloadJson, int payloadLength);
}
