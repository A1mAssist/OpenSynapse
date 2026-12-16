using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Owns one DXGI adapter reference chosen for Windows Graphics Capture.
/// WGC copies the captured display on the adapter that drives it; using the
/// process's minimum-power preference instead can force a cross-GPU copy on
/// every frame when the panel is connected to another adapter.
/// </summary>
internal sealed class DisplayAdapterSelection(nint adapter, string description, string outputDeviceName, bool matchedDisplay)
    : IDisposable
{
    private int _disposed;

    internal nint Adapter { get; } = adapter;

    internal string Description { get; } = description;

    internal string OutputDeviceName { get; } = outputDeviceName;

    internal bool MatchedDisplay { get; } = matchedDisplay;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && Adapter != 0)
            _ = Marshal.Release(Adapter);
    }
}

internal static class DisplayAdapterSelector
{
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    private static readonly Guid Factory1Id = new("770AAE78-F26F-4DBA-A829-253C83D1B387");

    /// <summary>
    /// Finds the DXGI adapter whose desktop output owns <paramref name="sourceName"/>.
    /// If topology reporting cannot provide an exact name match, the first adapter
    /// with an attached output is used instead of an output-less power-saving GPU.
    /// </summary>
    internal static DisplayAdapterSelection? FindForDisplay(string sourceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        var requested = NormalizeDeviceName(sourceName);
        if (requested.Length == 0) return null;

        var factoryId = Factory1Id;
        var status = CreateDXGIFactory1(ref factoryId, out var factory);
        if (status < 0) return null;

        nint fallbackAdapter = 0;
        var fallbackDescription = string.Empty;
        var fallbackOutput = string.Empty;
        DisplayAdapterSelection? result = null;
        try
        {
            var factoryVtable = Marshal.ReadIntPtr(factory);
            var enumAdapters = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                Marshal.ReadIntPtr(factoryVtable, IntPtr.Size * 12));
            for (uint index = 0; ; index++)
            {
                status = enumAdapters(factory, index, out var adapter);
                if (status == DxgiErrorNotFound) break;
                if (status < 0) break;

                var adapterOwned = true;
                try
                {
                    var adapterVtable = Marshal.ReadIntPtr(adapter);
                    var getDescription = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                        Marshal.ReadIntPtr(adapterVtable, IntPtr.Size * 10));
                    var adapterDescription = string.Empty;
                    if (getDescription(adapter, out var description) >= 0)
                        adapterDescription = description.Description.TrimEnd('\0');

                    var enumOutputs = Marshal.GetDelegateForFunctionPointer<EnumOutputsDelegate>(
                        Marshal.ReadIntPtr(adapterVtable, IntPtr.Size * 7));
                    var matchedOutput = string.Empty;
                    for (uint outputIndex = 0; ; outputIndex++)
                    {
                        status = enumOutputs(adapter, outputIndex, out var output);
                        if (status < 0) break;
                        try
                        {
                            var outputVtable = Marshal.ReadIntPtr(output);
                            var getOutputDescription = Marshal.GetDelegateForFunctionPointer<GetOutputDescDelegate>(
                                Marshal.ReadIntPtr(outputVtable, IntPtr.Size * 7));
                            if (getOutputDescription(output, out var outputDescription) < 0) continue;

                            var candidate = NormalizeDeviceName(outputDescription.DeviceName);
                            if (candidate.Length == 0) continue;
                            if (outputDescription.AttachedToDesktop && outputDescription.Monitor != 0 &&
                                IsSameDisplayDevice(candidate, requested))
                            {
                                matchedOutput = candidate;
                                break;
                            }

                            if (fallbackAdapter == 0 && outputDescription.AttachedToDesktop &&
                                outputDescription.Monitor != 0)
                            {
                                fallbackAdapter = adapter;
                                fallbackDescription = adapterDescription;
                                fallbackOutput = candidate;
                                adapterOwned = false;
                            }
                        }
                        finally
                        {
                            _ = Marshal.Release(output);
                        }
                    }

                    if (matchedOutput.Length != 0)
                    {
                        result = new DisplayAdapterSelection(
                            adapter, adapterDescription, matchedOutput, matchedDisplay: true);
                        adapterOwned = false;
                        if (fallbackAdapter == adapter)
                        {
                            fallbackAdapter = 0;
                        }
                        else if (fallbackAdapter != 0)
                        {
                            _ = Marshal.Release(fallbackAdapter);
                            fallbackAdapter = 0;
                        }
                        break;
                    }
                }
                finally
                {
                    if (adapterOwned) _ = Marshal.Release(adapter);
                }
            }

            if (result is null && fallbackAdapter != 0)
            {
                result = new DisplayAdapterSelection(
                    fallbackAdapter, fallbackDescription, fallbackOutput, matchedDisplay: false);
                fallbackAdapter = 0;
            }
            return result;
        }
        catch (Exception exception) when (
            exception is ExternalException or DllNotFoundException or EntryPointNotFoundException or
                BadImageFormatException or PlatformNotSupportedException)
        {
            return null;
        }
        finally
        {
            if (fallbackAdapter != 0) _ = Marshal.Release(fallbackAdapter);
            if (factory != 0) _ = Marshal.Release(factory);
        }
    }

    internal static bool IsSameDisplayDevice(string? candidate, string? sourceName)
    {
        var left = NormalizeDeviceName(candidate);
        var right = NormalizeDeviceName(sourceName);
        return left.Length != 0 && StringComparer.OrdinalIgnoreCase.Equals(left, right);
    }

    private static string NormalizeDeviceName(string? value) =>
        value is null ? string.Empty : value.Trim().TrimEnd('\0');

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid factoryId, out nint factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(nint factory, uint index, out nint adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(nint adapter, out DxgiAdapterDescription1 description);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumOutputsDelegate(nint adapter, uint index, out nint output);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetOutputDescDelegate(nint output, out DxgiOutputDescription description);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDescription1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSystemId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public Luid AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiOutputDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public Rect DesktopCoordinates;
        [MarshalAs(UnmanagedType.Bool)]
        public bool AttachedToDesktop;
        public int Rotation;
        public nint Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
