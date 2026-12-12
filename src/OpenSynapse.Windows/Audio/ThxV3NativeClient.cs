using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OpenSynapse.Windows.Audio;

/// <summary>
/// The V3 THX client is a flat C API keyed by the audio endpoint container ID.
/// It is only loaded inside OpenSynapse.ThxHelper; the WinUI process never maps it.
/// </summary>
internal sealed class ThxV3NativeClient : IDisposable
{
    private const uint LoadLibrarySearchSystem32 = 0x00000800;
    private const int MaximumJsonBytes = 64 * 1024;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool ContainerBoolCall(nint containerId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool ContainerSetBoolCall(nint containerId, [MarshalAs(UnmanagedType.I1)] bool value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ContainerPointerCall(nint containerId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool ContainerSetStringCall(nint containerId, nint value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ContainerIntCall(nint containerId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool ContainerSetIntCall(nint containerId, int value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate float ContainerFloatCall(nint containerId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool ContainerSetFloatCall(nint containerId, float value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint EmptyPointerCall();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeMallocCall(nint value);

    private readonly nint _library;
    private readonly ContainerBoolCall _deviceInitialize;
    private readonly ContainerBoolCall _getSpatial;
    private readonly ContainerSetBoolCall _setSpatial;
    private readonly ContainerPointerCall _getPresetList;
    private readonly ContainerPointerCall _getPreset;
    private readonly ContainerSetStringCall _setPreset;
    private readonly ContainerPointerCall _getEqGains;
    private readonly ContainerSetStringCall _setEqGains;
    private readonly ContainerBoolCall _resetEqGains;
    private readonly ContainerPointerCall? _getCaptureEqGains;
    private readonly ContainerSetStringCall? _setCaptureEqGains;
    private readonly ContainerBoolCall? _getCaptureEqEnabled;
    private readonly ContainerSetBoolCall? _setCaptureEqEnabled;
    private readonly ContainerBoolCall? _getNormalization;
    private readonly ContainerSetBoolCall? _setNormalization;
    private readonly ContainerIntCall? _getNormalizationLevel;
    private readonly ContainerSetIntCall? _setNormalizationLevel;
    private readonly ContainerBoolCall? _getBassBoost;
    private readonly ContainerSetBoolCall? _setBassBoost;
    private readonly ContainerIntCall? _getBassBoostLevel;
    private readonly ContainerSetIntCall? _setBassBoostLevel;
    private readonly ContainerBoolCall? _getVocalClarity;
    private readonly ContainerSetBoolCall? _setVocalClarity;
    private readonly ContainerIntCall? _getVocalClarityLevel;
    private readonly ContainerSetIntCall? _setVocalClarityLevel;
    private readonly ContainerBoolCall _getSidetone;
    private readonly ContainerSetBoolCall _setSidetone;
    private readonly ContainerIntCall _getSidetoneLevel;
    private readonly ContainerSetIntCall _setSidetoneLevel;
    private readonly ContainerBoolCall? _getCaptureNormalization;
    private readonly ContainerSetBoolCall? _setCaptureNormalization;
    private readonly ContainerIntCall? _getCaptureNormalizationLevel;
    private readonly ContainerSetIntCall? _setCaptureNormalizationLevel;
    private readonly ContainerBoolCall? _getCaptureVocalClarity;
    private readonly ContainerSetBoolCall? _setCaptureVocalClarity;
    private readonly ContainerIntCall? _getCaptureVocalClarityLevel;
    private readonly ContainerSetIntCall? _setCaptureVocalClarityLevel;
    private readonly ContainerBoolCall? _getCaptureNoiseReduction;
    private readonly ContainerSetBoolCall? _setCaptureNoiseReduction;
    private readonly ContainerIntCall? _getCaptureNoiseReductionLevel;
    private readonly ContainerSetIntCall? _setCaptureNoiseReductionLevel;
    private readonly ContainerBoolCall? _getCaptureVoiceGate;
    private readonly ContainerSetBoolCall? _setCaptureVoiceGate;
    private readonly ContainerFloatCall? _getCaptureVoiceGateLevel;
    private readonly ContainerSetFloatCall? _setCaptureVoiceGateLevel;
    private readonly EmptyPointerCall _getVersion;
    private readonly FreeMallocCall _freeMalloc;
    private bool _initialized;

    internal ThxV3NativeClient(string path, long expectedLength, string expectedSha256)
    {
        if (!VerifyFile(path, expectedLength, expectedSha256))
        {
            throw new InvalidOperationException("The THX V3 native component is missing or changed.");
        }

        _library = LoadLibraryExW(path, nint.Zero, LoadLibrarySearchSystem32);
        if (_library == nint.Zero)
        {
            throw new InvalidOperationException(
                $"The THX V3 native component could not be loaded (0x{Marshal.GetLastPInvokeError():X8}).");
        }

        _deviceInitialize = GetExport<ContainerBoolCall>("DeviceInitialize");
        _getSpatial = GetExport<ContainerBoolCall>("GetRenderSpatialProcessing");
        _setSpatial = GetExport<ContainerSetBoolCall>("SetRenderSpatialProcessing");
        _getPresetList = GetExport<ContainerPointerCall>("GetRenderPresetList");
        _getPreset = GetExport<ContainerPointerCall>("GetRenderPreset");
        _setPreset = GetExport<ContainerSetStringCall>("SetRenderPreset");
        _getEqGains = GetExport<ContainerPointerCall>("GetRenderEQGains");
        _setEqGains = GetExport<ContainerSetStringCall>("SetRenderEQGains");
        _resetEqGains = GetExport<ContainerBoolCall>("ResetRenderEQGains");
        _getCaptureEqGains = TryGetExport<ContainerPointerCall>("GetCaptureEQGains");
        _setCaptureEqGains = TryGetExport<ContainerSetStringCall>("SetCaptureEQGains");
        _getCaptureEqEnabled = TryGetExport<ContainerBoolCall>("GetCaptureEQ");
        _setCaptureEqEnabled = TryGetExport<ContainerSetBoolCall>("SetCaptureEQ");
        _getNormalization = TryGetExport<ContainerBoolCall>("GetRenderNormalization");
        _setNormalization = TryGetExport<ContainerSetBoolCall>("SetRenderNormalization");
        _getNormalizationLevel = TryGetExport<ContainerIntCall>("GetRenderNormalizationLevel");
        _setNormalizationLevel = TryGetExport<ContainerSetIntCall>("SetRenderNormalizationLevel");
        _getBassBoost = TryGetExport<ContainerBoolCall>("GetRenderBassBoost");
        _setBassBoost = TryGetExport<ContainerSetBoolCall>("SetRenderBassBoost");
        _getBassBoostLevel = TryGetExport<ContainerIntCall>("GetRenderBassBoostLevel");
        _setBassBoostLevel = TryGetExport<ContainerSetIntCall>("SetRenderBassBoostLevel");
        _getVocalClarity = TryGetExport<ContainerBoolCall>("GetRenderVocalClarity");
        _setVocalClarity = TryGetExport<ContainerSetBoolCall>("SetRenderVocalClarity");
        _getVocalClarityLevel = TryGetExport<ContainerIntCall>("GetRenderVocalClarityLevel");
        _setVocalClarityLevel = TryGetExport<ContainerSetIntCall>("SetRenderVocalClarityLevel");
        _getSidetone = GetExport<ContainerBoolCall>("GetCaptureSidetone");
        _setSidetone = GetExport<ContainerSetBoolCall>("SetCaptureSidetone");
        _getSidetoneLevel = GetExport<ContainerIntCall>("GetCaptureSidetoneLevel");
        _setSidetoneLevel = GetExport<ContainerSetIntCall>("SetCaptureSidetoneLevel");
        _getCaptureNormalization = TryGetExport<ContainerBoolCall>("GetCaptureNormalization");
        _setCaptureNormalization = TryGetExport<ContainerSetBoolCall>("SetCaptureNormalization");
        _getCaptureNormalizationLevel = TryGetExport<ContainerIntCall>("GetCaptureNormalizationLevel");
        _setCaptureNormalizationLevel = TryGetExport<ContainerSetIntCall>("SetCaptureNormalizationLevel");
        _getCaptureVocalClarity = TryGetExport<ContainerBoolCall>("GetCaptureVocalClarity");
        _setCaptureVocalClarity = TryGetExport<ContainerSetBoolCall>("SetCaptureVocalClarity");
        _getCaptureVocalClarityLevel = TryGetExport<ContainerIntCall>("GetCaptureVocalClarityLevel");
        _setCaptureVocalClarityLevel = TryGetExport<ContainerSetIntCall>("SetCaptureVocalClarityLevel");
        _getCaptureNoiseReduction = TryGetExport<ContainerBoolCall>("GetCaptureNoiseReduction");
        _setCaptureNoiseReduction = TryGetExport<ContainerSetBoolCall>("SetCaptureNoiseReduction");
        _getCaptureNoiseReductionLevel = TryGetExport<ContainerIntCall>("GetCaptureNoiseReductionLevel");
        _setCaptureNoiseReductionLevel = TryGetExport<ContainerSetIntCall>("SetCaptureNoiseReductionLevel");
        _getCaptureVoiceGate = TryGetExport<ContainerBoolCall>("GetCaptureVoiceGate");
        _setCaptureVoiceGate = TryGetExport<ContainerSetBoolCall>("SetCaptureVoiceGate");
        _getCaptureVoiceGateLevel = TryGetExport<ContainerFloatCall>("GetCaptureVoiceGateLevel");
        _setCaptureVoiceGateLevel = TryGetExport<ContainerSetFloatCall>("SetCaptureVoiceGateLevel");
        _getVersion = GetExport<EmptyPointerCall>("GetDLLVersion");
        _freeMalloc = GetExport<FreeMallocCall>("FreeMalloc");
    }

    internal string Version => ReadAndFree(_getVersion());

    internal void Initialize(string containerId)
    {
        if (_initialized)
        {
            return;
        }
        using var container = new Utf8Argument(containerId);
        if (!_deviceInitialize(container.Pointer))
        {
            throw new InvalidOperationException("The THX V3 device could not be initialized.");
        }
        _initialized = true;
    }

    internal bool GetSpatial(string containerId) => CallBool(containerId, _getSpatial);
    internal bool SetSpatial(string containerId, bool enabled) => CallSetBool(containerId, _setSpatial, enabled);
    internal string GetPresetList(string containerId) => GetJson(containerId, _getPresetList);
    internal string GetPreset(string containerId) => GetJson(containerId, _getPreset);
    internal string GetEqGains(string containerId) => GetJson(containerId, _getEqGains);

    internal bool SetPreset(string containerId, string preset) => CallSetString(containerId, _setPreset, preset);
    internal bool SetEqGains(string containerId, string gainsJson) => CallSetString(containerId, _setEqGains, gainsJson);
    internal bool ResetEqGains(string containerId) => CallBool(containerId, _resetEqGains);
    internal bool HasCaptureEq => _getCaptureEqGains is not null && _setCaptureEqGains is not null;
    internal string? GetCaptureEqGains(string containerId) =>
        _getCaptureEqGains is { } call ? GetJson(containerId, call) : null;
    internal bool SetCaptureEqGains(string containerId, string gainsJson) =>
        _setCaptureEqGains is { } call && CallSetString(containerId, call, gainsJson);
    internal bool GetCaptureEqEnabled(string containerId) =>
        _getCaptureEqEnabled is not { } call || CallBool(containerId, call);
    internal bool SetCaptureEqEnabled(string containerId, bool enabled) =>
        _setCaptureEqEnabled is not { } call || CallSetBool(containerId, call, enabled);
    internal bool GetNormalization(string containerId) =>
        CallBool(containerId, Required(_getNormalization, "GetRenderNormalization"));
    internal bool SetNormalization(string containerId, bool enabled) =>
        CallSetBool(containerId, Required(_setNormalization, "SetRenderNormalization"), enabled);
    internal int GetNormalizationLevel(string containerId) =>
        CallInt(containerId, Required(_getNormalizationLevel, "GetRenderNormalizationLevel"));
    internal bool SetNormalizationLevel(string containerId, int level) =>
        CallSetInt(containerId, Required(_setNormalizationLevel, "SetRenderNormalizationLevel"), level);
    internal bool GetBassBoost(string containerId) =>
        CallBool(containerId, Required(_getBassBoost, "GetRenderBassBoost"));
    internal bool SetBassBoost(string containerId, bool enabled) =>
        CallSetBool(containerId, Required(_setBassBoost, "SetRenderBassBoost"), enabled);
    internal int GetBassBoostLevel(string containerId) =>
        CallInt(containerId, Required(_getBassBoostLevel, "GetRenderBassBoostLevel"));
    internal bool SetBassBoostLevel(string containerId, int level) =>
        CallSetInt(containerId, Required(_setBassBoostLevel, "SetRenderBassBoostLevel"), level);
    internal bool GetVocalClarity(string containerId) =>
        CallBool(containerId, Required(_getVocalClarity, "GetRenderVocalClarity"));
    internal bool SetVocalClarity(string containerId, bool enabled) =>
        CallSetBool(containerId, Required(_setVocalClarity, "SetRenderVocalClarity"), enabled);
    internal int GetVocalClarityLevel(string containerId) =>
        CallInt(containerId, Required(_getVocalClarityLevel, "GetRenderVocalClarityLevel"));
    internal bool SetVocalClarityLevel(string containerId, int level) =>
        CallSetInt(containerId, Required(_setVocalClarityLevel, "SetRenderVocalClarityLevel"), level);
    internal bool GetSidetone(string containerId) => CallBool(containerId, _getSidetone);
    internal bool SetSidetone(string containerId, bool enabled) => CallSetBool(containerId, _setSidetone, enabled);
    internal int GetSidetoneLevel(string containerId) => CallInt(containerId, _getSidetoneLevel);
    internal bool SetSidetoneLevel(string containerId, int level) => CallSetInt(containerId, _setSidetoneLevel, level);
    internal bool GetCaptureNormalization(string containerId) =>
        CallBool(containerId, Required(_getCaptureNormalization, "GetCaptureNormalization"));
    internal bool SetCaptureNormalization(string containerId, bool enabled) =>
        CallSetBool(containerId, Required(_setCaptureNormalization, "SetCaptureNormalization"), enabled);
    internal int GetCaptureNormalizationLevel(string containerId) =>
        CallInt(containerId, Required(_getCaptureNormalizationLevel, "GetCaptureNormalizationLevel"));
    internal bool SetCaptureNormalizationLevel(string containerId, int level) =>
        CallSetInt(containerId, Required(_setCaptureNormalizationLevel, "SetCaptureNormalizationLevel"), level);
    internal bool GetCaptureVocalClarity(string containerId) =>
        CallBool(containerId, Required(_getCaptureVocalClarity, "GetCaptureVocalClarity"));
    internal bool SetCaptureVocalClarity(string containerId, bool enabled) =>
        CallSetBool(containerId, Required(_setCaptureVocalClarity, "SetCaptureVocalClarity"), enabled);
    internal int GetCaptureVocalClarityLevel(string containerId) =>
        CallInt(containerId, Required(_getCaptureVocalClarityLevel, "GetCaptureVocalClarityLevel"));
    internal bool SetCaptureVocalClarityLevel(string containerId, int level) =>
        CallSetInt(containerId, Required(_setCaptureVocalClarityLevel, "SetCaptureVocalClarityLevel"), level);
    internal bool GetCaptureNoiseReduction(string containerId) =>
        CallBool(containerId, Required(_getCaptureNoiseReduction, "GetCaptureNoiseReduction"));
    internal bool SetCaptureNoiseReduction(string containerId, bool enabled) =>
        CallSetBool(containerId, Required(_setCaptureNoiseReduction, "SetCaptureNoiseReduction"), enabled);
    internal int GetCaptureNoiseReductionLevel(string containerId) =>
        CallInt(containerId, Required(_getCaptureNoiseReductionLevel, "GetCaptureNoiseReductionLevel"));
    internal bool SetCaptureNoiseReductionLevel(string containerId, int level) =>
        CallSetInt(containerId, Required(_setCaptureNoiseReductionLevel, "SetCaptureNoiseReductionLevel"), level);
    internal bool GetCaptureVoiceGate(string containerId) =>
        CallBool(containerId, Required(_getCaptureVoiceGate, "GetCaptureVoiceGate"));
    internal bool SetCaptureVoiceGate(string containerId, bool enabled) =>
        CallSetBool(containerId, Required(_setCaptureVoiceGate, "SetCaptureVoiceGate"), enabled);
    internal float GetCaptureVoiceGateLevel(string containerId) =>
        CallFloat(containerId, Required(_getCaptureVoiceGateLevel, "GetCaptureVoiceGateLevel"));
    internal bool SetCaptureVoiceGateLevel(string containerId, float level) =>
        CallSetFloat(containerId, Required(_setCaptureVoiceGateLevel, "SetCaptureVoiceGateLevel"), level);

    public void Dispose()
    {
        // The helper exits immediately after the request; terminating the device
        // here can race the DLL's worker threads.
    }

    private static bool CallBool(string containerId, ContainerBoolCall call)
    {
        using var container = new Utf8Argument(containerId);
        return call(container.Pointer);
    }

    private static bool CallSetBool(string containerId, ContainerSetBoolCall call, bool value)
    {
        using var container = new Utf8Argument(containerId);
        return call(container.Pointer, value);
    }

    private static bool CallSetString(string containerId, ContainerSetStringCall call, string value)
    {
        using var container = new Utf8Argument(containerId);
        using var argument = new Utf8Argument(value);
        return call(container.Pointer, argument.Pointer);
    }

    private static int CallInt(string containerId, ContainerIntCall call)
    {
        using var container = new Utf8Argument(containerId);
        return call(container.Pointer);
    }

    private static bool CallSetInt(string containerId, ContainerSetIntCall call, int value)
    {
        using var container = new Utf8Argument(containerId);
        return call(container.Pointer, value);
    }

    private static float CallFloat(string containerId, ContainerFloatCall call)
    {
        using var container = new Utf8Argument(containerId);
        return call(container.Pointer);
    }

    private static bool CallSetFloat(string containerId, ContainerSetFloatCall call, float value)
    {
        using var container = new Utf8Argument(containerId);
        return call(container.Pointer, value);
    }

    private string GetJson(string containerId, ContainerPointerCall call)
    {
        using var container = new Utf8Argument(containerId);
        return ReadAndFree(call(container.Pointer));
    }

    private string ReadAndFree(nint pointer)
    {
        if (pointer == nint.Zero)
        {
            throw new InvalidDataException("The THX V3 component returned no value.");
        }

        try
        {
            var length = 0;
            while (length < MaximumJsonBytes && Marshal.ReadByte(pointer, length) != 0)
            {
                length++;
            }
            if (length == MaximumJsonBytes)
            {
                throw new InvalidDataException("The THX V3 value exceeds 64 KiB.");
            }

            var bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, length);
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        finally
        {
            _freeMalloc(pointer);
        }
    }

    private static bool VerifyFile(string path, long expectedLength, string expectedSha256)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length == expectedLength &&
                CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(expectedSha256),
                    SHA256.HashData(stream));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    private T GetExport<T>(string name) where T : Delegate =>
        TryGetExport<T>(name) ??
            throw new EntryPointNotFoundException($"The THX V3 component does not export {name}.");

    // The three enhancement readers are optional: an older component that lacks one
    // must only lose that control, not the whole headset card.
    private T? TryGetExport<T>(string name) where T : Delegate
    {
        var address = GetProcAddress(_library, name);
        return address == nint.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    private static T Required<T>(T? export, string name) where T : Delegate =>
        export ?? throw new EntryPointNotFoundException($"The THX V3 component does not export {name}.");

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint LoadLibraryExW(string fileName, nint file, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetProcAddress", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern nint GetProcAddress(nint module, string procedureName);

    private sealed class Utf8Argument : IDisposable
    {
        private nint _pointer;

        internal Utf8Argument(string value)
        {
            ArgumentNullException.ThrowIfNull(value);
            _pointer = Marshal.StringToCoTaskMemUTF8(value);
        }

        internal nint Pointer => _pointer;

        public void Dispose()
        {
            var pointer = _pointer;
            _pointer = nint.Zero;
            if (pointer != nint.Zero)
            {
                Marshal.FreeCoTaskMem(pointer);
            }
        }
    }
}
