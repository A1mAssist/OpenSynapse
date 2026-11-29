using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using OpenSynapse.Core.Audio;

namespace OpenSynapse.Windows.Audio;

internal interface ISeirenMiniNativeClient : IDisposable
{
    SeirenMiniAudioState Read();
    bool SetVolume(int percent);
    bool SetMuted(bool muted);
    bool SetSampleRate(int rate);
}

// ABI: 056A/9354 module 69354; rate readback from PID056ADrv 5.59.3.0's TUSBAUDIO API.
// The 056A DLL has no HPF/limiter exports and its HID class has no advanced-gain methods.
internal sealed class SeirenMiniNativeClient : ISeirenMiniNativeClient
{
    private const int MicDeviceId = 262145;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool DeviceCall([MarshalAs(UnmanagedType.LPUTF8Str)] string container);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ReadCall([MarshalAs(UnmanagedType.LPUTF8Str)] string container, int flow);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool SetVolumeCall([MarshalAs(UnmanagedType.LPUTF8Str)] string container, int deviceId, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool SetMuteCall([MarshalAs(UnmanagedType.LPUTF8Str)] string container, int deviceId, [MarshalAs(UnmanagedType.I1)] bool value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool SetRateCall([MarshalAs(UnmanagedType.LPUTF8Str)] string container, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeCall(nint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint EnumerateCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint OpenCall(uint index, out uint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint ContainerCall(uint handle, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder container, uint characters);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint RateCall(uint handle, out uint rate);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint CloseCall(uint handle);

    private readonly string _container;
    private readonly FileStream _nativeFile;
    private readonly FileStream _driverFile;
    private nint _native;
    private nint _driver;
    private bool _initialized;

    internal SeirenMiniNativeClient(string container)
    {
        if (!Guid.TryParse(container, out var id) || id == Guid.Empty)
            throw new ArgumentException("SeirenMiniContainerMissing", nameof(container));
        _container = id.ToString("B");
        _nativeFile = SeirenMiniComponents.OpenVerified(SeirenMiniComponents.NativePath,
            SeirenMiniComponents.NativeLength, SeirenMiniComponents.NativeHash);
        try
        {
            var driverPath = SeirenMiniComponents.DriverPath();
            _driverFile = SeirenMiniComponents.OpenVerified(driverPath,
                SeirenMiniComponents.DriverLength, SeirenMiniComponents.DriverHash);
            try
            {
                _driver = Load(driverPath!);
                ReadSampleRate();
                _native = Load(SeirenMiniComponents.NativePath);
                if (!Export<DeviceCall>(_native, "DeviceInitialize")(_container))
                    throw new IOException("SeirenMiniDeviceUnavailable");
                _initialized = true;
            }
            catch { Dispose(); throw; }
        }
        catch { _nativeFile.Dispose(); throw; }
    }

    public SeirenMiniAudioState Read()
    {
        var pointer = Export<ReadCall>(_native, "GetAudioDeviceListBySystem")(_container, 1);
        if (pointer == 0) throw new IOException("SeirenMiniDeviceUnavailable");
        try
        {
            var count = 0;
            while (count < 65536 && Marshal.ReadByte(pointer, count) != 0) count++;
            if (count == 65536) throw new InvalidDataException("SeirenMiniInvalidReadback");
            var json = Marshal.PtrToStringUTF8(pointer, count)!;
            var (volume, muted) = ParseMicrophone(json, Guid.Parse(_container));
            return new(volume, muted, ReadSampleRate());
        }
        finally { Export<FreeCall>(_native, "FreeMalloc")(pointer); }
    }

    internal static (int Volume, bool Muted) ParseMicrophone(string json, Guid container)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("result", out var success) || success.ValueKind != JsonValueKind.True ||
            !document.RootElement.TryGetProperty("devices", out var devices) || devices.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("SeirenMiniInvalidReadback");
        (int, bool)? result = null;
        foreach (var device in devices.EnumerateArray())
        {
            if (device.ValueKind != JsonValueKind.Object || !device.TryGetProperty("deviceContainerId", out var id) ||
                id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out var parsed) || parsed != container)
                continue;
            if (result is not null) throw new InvalidDataException("SeirenMiniAmbiguousDevice");
            if (!device.TryGetProperty("volume", out var volume) || volume.ValueKind != JsonValueKind.Number ||
                !volume.TryGetInt32(out var percent) || percent is < 0 or > 100 ||
                !device.TryGetProperty("muted", out var mute))
                throw new InvalidDataException("SeirenMiniInvalidReadback");
            var muted = mute.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number when mute.TryGetInt32(out var value) && value is 0 or 1 => value == 1,
                _ => throw new InvalidDataException("SeirenMiniInvalidReadback"),
            };
            result = (percent, muted);
        }
        return result ?? throw new IOException("SeirenMiniDeviceUnavailable");
    }

    private int ReadSampleRate()
    {
        if (Export<EnumerateCall>(_driver, "TUSBAUDIO_EnumerateDevices")() != 0 ||
            Export<OpenCall>(_driver, "TUSBAUDIO_OpenDeviceByIndex")(0, out var handle) != 0)
            throw new IOException("SeirenMiniDeviceUnavailable");
        try
        {
            var actual = new StringBuilder(40);
            if (Export<ContainerCall>(_driver, "TUSBAUDIO_GetDeviceContainerIdString")(handle, actual, 40) != 0 ||
                !Guid.TryParse(actual.ToString(), out var id) || id != Guid.Parse(_container))
                // The vendor DLL opens driver index zero even when given another container.
                throw new IOException("SeirenMiniAmbiguousDevice");
            if (Export<RateCall>(_driver, "TUSBAUDIO_GetCurrentSampleRate")(handle, out var rate) != 0 ||
                !SeirenMiniAudioChange.IsSupportedSampleRate((int)rate))
                throw new IOException("SeirenMiniInvalidReadback");
            return (int)rate;
        }
        finally { Export<CloseCall>(_driver, "TUSBAUDIO_CloseDevice")(handle); }
    }

    public bool SetVolume(int percent) => Export<SetVolumeCall>(_native, "SetDeviceVolume")(_container, MicDeviceId, percent);
    public bool SetMuted(bool muted) => Export<SetMuteCall>(_native, "SetDeviceMute")(_container, MicDeviceId, muted);
    public bool SetSampleRate(int rate)
    {
        ReadSampleRate();
        return Export<SetRateCall>(_native, "SetMasterSampleRate")(_container, rate);
    }

    private static T Export<T>(nint library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    private static nint Load(string path)
    {
        var library = LoadLibraryExW(path, 0, 0x00000800);
        return library != 0 ? library : throw new IOException("SeirenMiniLoadFailed");
    }

    public void Dispose()
    {
        try
        {
            if (_initialized) Export<DeviceCall>(_native, "DeviceTerminate")(_container);
        }
        finally
        {
            _initialized = false;
            if (_native != 0) { NativeLibrary.Free(_native); _native = 0; }
            if (_driver != 0) { NativeLibrary.Free(_driver); _driver = 0; }
            _nativeFile.Dispose();
            _driverFile.Dispose();
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryExW(string fileName, nint file, uint flags);
}
