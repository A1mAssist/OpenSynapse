namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Verified exports of Razer's RzASRock.dll client. This DLL talks to the installed
/// RzDLLService named pipe; it is not the same binary as RzASRockDLL.dll.
/// </summary>
public interface IRazerASRockNative : IDisposable
{
    bool IsLoaded { get; }

    string? DllPath { get; }

    string? DllVersion { get; }

    string? LoadFailure { get; }

    bool SupportsAllChannelBlackout { get; }

    bool IsServerRunning();

    bool Initialize();

    bool DeviceInit();

    bool DeviceTerminate();

    bool Terminate();

    int GetEdition();

    bool SetBrightness(int channel, int brightnessPercent);

    bool SetStaticEffect(int channel, int effect, int red, int green, int blue, int speed);

    bool SetDefaultEffect();

    bool SetCustomizedEffect(int channel, int columns, ReadOnlySpan<byte> frame);

    bool SetAllChannelEffectToBlack();
}
