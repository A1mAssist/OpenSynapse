using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Optional P/Invoke bridge to the official RzASRock.dll client. The client only
/// forwards commands to a running RzDLLService (verified from the client's embedded
/// named-pipe requests and IsAPPServerRunning export); this adapter intentionally
/// never starts or installs that service. Missing service is reported explicitly.
/// </summary>
public sealed class RazerASRockNative : IRazerASRockNative
{
    public const string DllFileName = "RzASRock.dll";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte BoolDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr PointerDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeMallocDelegate(IntPtr pointer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IntDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte BoolTwoIntDelegate(int first, int second);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte BoolSixIntDelegate(int first, int second, int third, int fourth, int fifth, int sixth);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte BoolCustomizedDelegate(int channel, int columns, int length, IntPtr frame);

    private sealed record Exports(
        BoolDelegate Initialize,
        BoolDelegate Terminate,
        PointerDelegate GetDllVersion,
        FreeMallocDelegate FreeMalloc,
        BoolDelegate DeviceInit,
        BoolDelegate DeviceTerminate,
        BoolDelegate IsAppServerRunning,
        IntDelegate SystemEdition,
        BoolTwoIntDelegate SetBrightness,
        BoolSixIntDelegate SetStaticEffect,
        BoolDelegate SetDefaultEffect,
        BoolCustomizedDelegate SetCustomizedEffect,
        BoolDelegate? SetAllChannelEffectToBlack);

    private static readonly object LoadDirectoryGate = new();

    private readonly IntPtr _handle;
    private readonly Exports? _exports;
    private readonly Action<string>? _diagnostic;
    private bool _disposed;

    private RazerASRockNative(
        IntPtr handle,
        string? path,
        Exports? exports,
        string? loadFailure,
        Action<string>? diagnostic)
    {
        _handle = handle;
        _exports = exports;
        _diagnostic = diagnostic;
        DllPath = path;
        LoadFailure = loadFailure;
        if (exports is not null)
        {
            try
            {
                DllVersion = ReadNativeString(exports.GetDllVersion, exports.FreeMalloc);
            }
            catch (Exception exception)
            {
                diagnostic?.Invoke($"RzASRock GetDLLVersion failed: {exception.Message}");
            }
        }
    }

    public bool IsLoaded => !_disposed && _handle != IntPtr.Zero && _exports is not null;

    public string? DllPath { get; }

    public string? DllVersion { get; }

    public string? LoadFailure { get; }

    public bool SupportsAllChannelBlackout => IsLoaded && _exports?.SetAllChannelEffectToBlack is not null;

    public static RazerASRockNative Load(Action<string>? diagnostic = null) =>
        Load(FindDll(), diagnostic);

    internal static RazerASRockNative Load(string? path, Action<string>? diagnostic = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            diagnostic?.Invoke("RzASRock.dll was not found in OpenSynapse or installed Razer directories.");
            return new RazerASRockNative(IntPtr.Zero, path, null, "RzASRock.dll was not found.", diagnostic);
        }

        IntPtr handle = IntPtr.Zero;
        try
        {
            lock (LoadDirectoryGate)
            {
                var previousError = Marshal.GetLastPInvokeError();
                SetDllDirectoryW(Path.GetDirectoryName(path));
                try
                {
                    handle = NativeLibrary.Load(path);
                }
                finally
                {
                    SetDllDirectoryW(null);
                    Marshal.SetLastPInvokeError(previousError);
                }
            }

            var exports = new Exports(
                LoadRequired<BoolDelegate>(handle, "Initialize"),
                LoadRequired<BoolDelegate>(handle, "Terminate"),
                LoadRequired<PointerDelegate>(handle, "GetDLLVersion"),
                LoadRequired<FreeMallocDelegate>(handle, "FreeMalloc"),
                LoadRequired<BoolDelegate>(handle, "DeviceInit"),
                LoadRequired<BoolDelegate>(handle, "DeviceTerminate"),
                LoadRequired<BoolDelegate>(handle, "IsAPPServerRunning"),
                LoadRequired<IntDelegate>(handle, "systemEdition"),
                LoadRequired<BoolTwoIntDelegate>(handle, "SetBrightness"),
                LoadRequired<BoolSixIntDelegate>(handle, "SetStaticEffect"),
                LoadRequired<BoolDelegate>(handle, "SetDefaultEffect"),
                LoadRequired<BoolCustomizedDelegate>(handle, "SetCustomizedEffect"),
                LoadOptional<BoolDelegate>(handle, "SetAllChannelEffectToBlack"));
            return new RazerASRockNative(handle, path, exports, null, diagnostic);
        }
        catch (Exception exception) when (IsLoadFailure(exception))
        {
            if (handle != IntPtr.Zero)
            {
                NativeLibrary.Free(handle);
            }

            var failure = $"RzASRock.dll could not be loaded from {path}: {exception.Message}";
            diagnostic?.Invoke(failure);
            return new RazerASRockNative(IntPtr.Zero, path, null, failure, diagnostic);
        }
    }

    public bool IsServerRunning() => Invoke(_exports?.IsAppServerRunning);

    public bool Initialize() => Invoke(_exports?.Initialize);

    public bool DeviceInit() => Invoke(_exports?.DeviceInit);

    public bool DeviceTerminate() => Invoke(_exports?.DeviceTerminate);

    public bool Terminate() => Invoke(_exports?.Terminate);

    public int GetEdition()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsLoaded)
        {
            return -1;
        }

        return _exports!.SystemEdition();
    }

    public bool SetBrightness(int channel, int brightnessPercent) =>
        Invoke(_exports?.SetBrightness, channel, brightnessPercent);

    public bool SetStaticEffect(int channel, int effect, int red, int green, int blue, int speed) =>
        Invoke(_exports?.SetStaticEffect, channel, effect, red, green, blue, speed);

    public bool SetDefaultEffect() => Invoke(_exports?.SetDefaultEffect);

    public bool SetCustomizedEffect(int channel, int columns, ReadOnlySpan<byte> frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsLoaded)
        {
            return false;
        }

        var data = frame.ToArray();
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            return _exports!.SetCustomizedEffect(
                channel,
                columns,
                data.Length,
                pinned.AddrOfPinnedObject()) != 0;
        }
        finally
        {
            pinned.Free();
        }
    }

    public bool SetAllChannelEffectToBlack()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var export = _exports?.SetAllChannelEffectToBlack;
        return export is not null && export() != 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_handle != IntPtr.Zero)
        {
            NativeLibrary.Free(_handle);
        }
    }

    public static string? FindDll() => FindDll(GetSearchRoots());

    internal static string? FindDll(IEnumerable<string> roots) =>
        RazerNativeFileSearch.FindDll(DllFileName, roots);

    internal static IReadOnlyList<string> GetSearchRoots()
    {
        var roots = new List<string> { AppContext.BaseDirectory };
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
        {
            roots.Add(Path.Combine(local, "Razer", "RazerAppEngine", "User Data", "Apps", "Common"));
            roots.Add(Path.Combine(local, "Razer", "RazerAppEngine", "User Data", "Apps", "Synapse"));
            roots.Add(Path.Combine(local, "Razer", "Synapse3", "Apps", "Common"));
            roots.Add(Path.Combine(local, "Razer", "Synapse3", "Apps", "Synapse"));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            roots.Add(Path.Combine(programFiles, "Razer", "Synapse3", "Apps", "Common"));
            roots.Add(Path.Combine(programFiles, "Razer", "Synapse3", "Apps", "Synapse"));
        }

        return roots;
    }

    private bool Invoke(BoolDelegate? export)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (export is null)
        {
            return false;
        }

        try
        {
            return export() != 0;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"RzASRock native call failed: {exception.Message}");
            return false;
        }
    }

    private bool Invoke(BoolTwoIntDelegate? export, int first, int second)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (export is null)
        {
            return false;
        }

        try
        {
            return export(first, second) != 0;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"RzASRock native call failed: {exception.Message}");
            return false;
        }
    }

    private bool Invoke(BoolSixIntDelegate? export, int first, int second, int third, int fourth, int fifth, int sixth)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (export is null)
        {
            return false;
        }

        try
        {
            return export(first, second, third, fourth, fifth, sixth) != 0;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"RzASRock native call failed: {exception.Message}");
            return false;
        }
    }

    private static string? ReadNativeString(PointerDelegate read, FreeMallocDelegate free)
    {
        var pointer = read();
        if (pointer == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringAnsi(pointer);
        }
        finally
        {
            free(pointer);
        }
    }

    private static T LoadRequired<T>(IntPtr handle, string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(handle, name, out var address) || address == IntPtr.Zero)
        {
            throw new EntryPointNotFoundException($"RzASRock export '{name}' was not found.");
        }

        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    private static T? LoadOptional<T>(IntPtr handle, string name) where T : Delegate =>
        NativeLibrary.TryGetExport(handle, name, out var address) && address != IntPtr.Zero
            ? Marshal.GetDelegateForFunctionPointer<T>(address)
            : null;

    private static bool IsLoadFailure(Exception exception) =>
        exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or
            IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or
            MarshalDirectiveException;

    [DllImport("kernel32.dll", EntryPoint = "SetDllDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string? directory);
}
