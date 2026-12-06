using System.Globalization;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Displays;

namespace OpenSynapse.Windows.Displays;

internal sealed record PortraitColorResult(
    BladeDisplayColorState State,
    IReadOnlyList<DisplayColorProfile> Profiles,
    string? CurrentProfileId = null,
    string? Error = null);

internal sealed class PortraitDisplayColor : IDisposable
{
    private readonly nint _library;
    private readonly NoArgs _stop;
    private readonly IntOutput _status;
    private readonly IntOutput _current;
    private readonly IntInput _setMode;
    private readonly BoolOutput _hdr;
    private readonly StringOutput _modes;
    private readonly StringOutput _names;
    private readonly int _startResult;

    internal PortraitDisplayColor(string path)
    {
        using var lockedFile = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        BladeColorComponent.VerifyLibrary(path);
        _library = NativeLibrary.Load(path, typeof(PortraitDisplayColor).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
        _stop = Export<NoArgs>("Stop");
        _status = Export<IntOutput>("GetCTRStatus");
        _current = Export<IntOutput>("GetCurrentDisplayMode");
        _setMode = Export<IntInput>("SetDisplayMode");
        _hdr = Export<BoolOutput>("GetHDRStatus");
        _modes = Export<StringOutput>("GetSupportedDisplayModes");
        _names = Export<StringOutput>("GetProfileNames");
        _startResult = Export<NoArgs>("Start")();
    }

    internal PortraitColorResult Read()
    {
        if (_startResult == -1) return new(BladeDisplayColorState.Unsupported, []);
        if (_startResult == -11) return new(BladeDisplayColorState.HdrEnabled, []);
        if (_startResult != 0) throw new IOException($"Portrait Start failed ({_startResult}).");
        var statusResult = _status(out var state);
        if (statusResult != 0 || state != 2)
            throw new IOException($"Portrait is not ready (result={statusResult}, state={state}).");
        var hdrResult = _hdr(out var hdr);
        if (hdrResult != 0) throw new IOException($"Portrait HDR query failed ({hdrResult}).");
        if (hdr) return new(BladeDisplayColorState.HdrEnabled, []);
        var modes = ReadString(_modes, out var modesError);
        var names = ReadString(_names, out var namesError);
        if (modesError == -12 || namesError == -12) return new(BladeDisplayColorState.HdrEnabled, []);
        if (modesError != 0 || namesError != 0)
            throw new IOException($"Portrait mode query failed ({modesError}, {namesError}).");
        var profiles = ParseProfiles(modes, names);
        if (profiles.Count == 0) throw new IOException("Portrait returned no supported color modes.");
        var currentResult = _current(out var current);
        // -6/-10 mean a Windows ICC or custom mode is active instead of a Portrait preset.
        if (currentResult is not (0 or -6 or -10))
            throw new IOException($"Portrait current-mode query failed ({currentResult}).");
        return new(BladeDisplayColorState.Ready, profiles,
            currentResult == 0 ? $"portrait:{current}" : null);
    }

    internal PortraitColorResult Apply(int mode, Action validate, Action<DisplayColorProfile> applyIcc)
    {
        var before = Read();
        var id = $"portrait:{mode}";
        if (before.State != BladeDisplayColorState.Ready || !before.Profiles.Any(item => item.Id == id))
            throw new InvalidOperationException("This Portrait color mode is unavailable on the current panel.");
        var changed = false;
        try
        {
            changed = true;
            validate();
            var result = _setMode(mode);
            if (result != 0) throw new IOException($"Portrait SetDisplayMode failed ({result}).");
            validate();
            applyIcc(before.Profiles.Single(profile => profile.Id == id));
            var after = Read();
            if (after.CurrentProfileId != id) throw new IOException("Portrait did not confirm the requested color mode.");
            return after;
        }
        catch (Exception failure)
        {
            if (changed && before.CurrentProfileId is { } previous &&
                int.TryParse(previous.AsSpan(9), out var oldMode))
            {
                validate();
                if (_setMode(oldMode) != 0 || Read().CurrentProfileId != previous)
                    throw new IOException("The color change failed and the previous Portrait mode could not be restored.", failure);
            }
            throw;
        }
    }

    internal static IReadOnlyList<DisplayColorProfile> ParseProfiles(string modes, string names)
    {
        var supported = Split(modes).Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToHashSet();
        var profiles = new List<DisplayColorProfile>();
        foreach (var entry in Split(names))
        {
            var parts = entry.Split(':', 2);
            if (parts.Length != 2 || !int.TryParse(parts[0], out var mode) || mode < 0 ||
                Path.GetFileName(parts[1]) != parts[1] || parts[1].Contains(':') ||
                !IsFactoryProfileFile(parts[1]) || profiles.Any(item => item.Id == $"portrait:{mode}" ||
                    string.Equals(item.FileName, parts[1], StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Portrait returned invalid or duplicate factory modes.");
            if (!supported.Contains(mode)) continue;
            var name = Path.GetFileNameWithoutExtension(parts[1]).Replace("_CTR", "", StringComparison.OrdinalIgnoreCase);
            if (name.Equals("DisplayP3", StringComparison.OrdinalIgnoreCase)) name = "Display P3";
            profiles.Add(new($"portrait:{mode}", name, true, Path.GetFileName(parts[1])));
        }
        return profiles;
    }

    internal static bool IsFactoryProfileFile(string? fileName) =>
        fileName?.EndsWith("_CTR.icm", StringComparison.OrdinalIgnoreCase) == true;

    private static string[] Split(string value) => value.Split(
        [',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string ReadString(StringOutput function, out int error)
    {
        error = 0;
        var value = function(ref error);
        // CTR owns these constant strings. They must not be passed to FreeMalloc.
        return value == 0 ? string.Empty : Marshal.PtrToStringUTF8(value) ?? string.Empty;
    }

    private T Export<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

    public void Dispose()
    {
        _stop();
        // NativeLibrary.Free is left to process exit: CTR owns worker threads.
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NoArgs();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IntOutput(out int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IntInput(int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int BoolOutput([MarshalAs(UnmanagedType.I1)] out bool value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint StringOutput(ref int error);
}
