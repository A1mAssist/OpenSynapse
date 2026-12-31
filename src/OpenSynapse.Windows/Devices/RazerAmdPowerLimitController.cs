using System.Runtime.InteropServices;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// The Razer AMD path uses the same Ryzen Master driver and SDK DLLs that Synapse
/// installs. It is preferred over direct SMU writes because Blade firmware can accept
/// the mailbox message and still keep its EC-controlled PPT values.
/// </summary>
internal sealed class RazerAmdPowerLimitController : ICpuPowerLimitController
{
    private const uint PptCapability = 13;
    private const int ParameterBufferSize = 128;
    private const int CapabilityBufferSize = 64;
    private const int LimitOffset = 0x10;
    private const uint CapabilityNotSupported = uint.MaxValue;
    private static readonly string InstallFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Razer", "RazerAMDOverClock");
    private static readonly string DevicePath = Path.Combine(InstallFolder, "Device.dll");
    private static readonly string PlatformPath = Path.Combine(InstallFolder, "Platform.dll");
    internal static bool IsInstalled => File.Exists(DevicePath) && File.Exists(PlatformPath);

    private readonly IntPtr _deviceLibrary;
    private readonly IntPtr _platformLibrary;
    private readonly IntPtr _parameters;
    private readonly IntPtr _capability;
    private readonly GetCpuParametersDelegate _getCpuParameters;
    private readonly SetPptLimitDelegate _setPptLimit;
    private readonly RazerAmdPptControl _control;
    private bool _disposed;

    private RazerAmdPowerLimitController(
        IntPtr deviceLibrary,
        IntPtr platformLibrary,
        IntPtr parameters,
        IntPtr capability,
        GetCpuParametersDelegate getCpuParameters,
        SetPptLimitDelegate setPptLimit,
        CpuPowerLimit firmware,
        double minimumWatts,
        double stepWatts,
        double readCeilingWatts)
    {
        _deviceLibrary = deviceLibrary;
        _platformLibrary = platformLibrary;
        _parameters = parameters;
        _capability = capability;
        _getCpuParameters = getCpuParameters;
        _setPptLimit = setPptLimit;
        _control = new(firmware, minimumWatts, stepWatts, readCeilingWatts,
            () => TryReadParameters(_getCpuParameters, _parameters, readCeilingWatts, out var watts, out var error)
                ? (watts, null) : (null, error),
            (watts, enabled) => _setPptLimit(watts, enabled));
    }

    public static CpuPowerLimitAvailability TryOpen(
        out ICpuPowerLimitController? controller,
        out string? detail)
    {
        controller = null;
        if (!IsInstalled)
        {
            detail = "The Razer AMD OverClock component is not installed.";
            return CpuPowerLimitAvailability.AmdDriverMissing;
        }
        var device = IntPtr.Zero;
        var platform = IntPtr.Zero;
        var parameters = IntPtr.Zero;
        var capability = IntPtr.Zero;
        try
        {
            device = NativeLibrary.Load(DevicePath);
            platform = NativeLibrary.Load(PlatformPath);
            var getPlatform = GetDelegate<GetPlatformDelegate>(platform, "GetPlatform");
            var getCpuParameters = GetDelegate<GetCpuParametersDelegate>(
                platform, "GetRmCpuParameters");
            var getCapabilities = GetDelegate<GetCapabilitiesDelegate>(
                platform, "GetCapabilities");
            var setPptLimit = GetDelegate<SetPptLimitDelegate>(platform, "SetPPTLimit");

            if (getPlatform() == IntPtr.Zero)
            {
                throw new InvalidOperationException("GetPlatform returned no platform.");
            }

            parameters = Marshal.AllocHGlobal(ParameterBufferSize);
            capability = Marshal.AllocHGlobal(CapabilityBufferSize);
            var capabilityStatus = getCapabilities(PptCapability, capability);
            if (capabilityStatus != 0)
            {
                throw new InvalidOperationException(
                    capabilityStatus == CapabilityNotSupported
                        ? "PPT control is not supported."
                        : $"GetCapabilities failed ({capabilityStatus}).");
            }

            var info = Marshal.PtrToStructure<CapabilityInfo>(capability);
            if (info.IsSupported == 0 || !double.IsFinite(info.Minimum) || !double.IsFinite(info.Maximum) ||
                info.Maximum < CpuPowerLimit.MinimumWatts)
            {
                throw new InvalidOperationException("The CPU does not expose a usable PPT range.");
            }

            var minimumWatts = Math.Max(CpuPowerLimit.MinimumWatts, Math.Ceiling(info.Minimum));
            var maximumWatts = Math.Min(CpuPowerLimit.MaximumWatts, Math.Floor(info.Maximum));
            if (maximumWatts < minimumWatts)
            {
                throw new InvalidOperationException("The CPU PPT range is empty.");
            }
            var readCeiling = Math.Max(info.Maximum, maximumWatts);
            var stepWatts = double.IsFinite(info.Step) && info.Step > 0 ? info.Step : 1;
            if (!TryReadParameters(getCpuParameters, parameters, readCeiling, out var current, out var readError))
            {
                throw new InvalidOperationException(readError);
            }

            var firmware = new CpuPowerLimit(
                current,
                current,
                CpuPowerLimit.MinimumTimeSeconds,
                CpuPowerLimit.MaximumTimeSeconds);
            controller = new RazerAmdPowerLimitController(
                device,
                platform,
                parameters,
                capability,
                getCpuParameters,
                setPptLimit,
                firmware,
                minimumWatts,
                stepWatts,
                readCeiling);
            detail = null;
            return CpuPowerLimitAvailability.Available;
        }
        catch (Exception exception) when (
            exception is DllNotFoundException or EntryPointNotFoundException or
                BadImageFormatException or IOException or InvalidOperationException or
                UnauthorizedAccessException)
        {
            // The files exist, so this is a real failure of this path. CpuPowerLimitLocal
            // decides whether the direct SMU path can still serve the same wall.
            detail = $"The Razer AMD OverClock path could not be opened: {exception.Message}";
            return CpuPowerLimitAvailability.Failed;
        }
        finally
        {
            if (controller is null)
            {
                if (parameters != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(parameters);
                }

                if (capability != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(capability);
                }

                if (platform != IntPtr.Zero)
                {
                    NativeLibrary.Free(platform);
                }

                if (device != IntPtr.Zero)
                {
                    NativeLibrary.Free(device);
                }
            }
        }
    }

    public CpuPowerLimitReport Read()
    {
        ThrowIfDisposed();
        return _control.Read();
    }

    public CpuPowerLimitReport Apply(CpuPowerLimit limit)
    {
        ThrowIfDisposed();
        return _control.Apply(limit);
    }

    public CpuPowerLimitReport RestoreTo(double pl1Watts, double pl2Watts)
    {
        ThrowIfDisposed();
        return _control.RestoreTo(pl1Watts, pl2Watts);
    }

    public CpuPowerLimitReport RestoreFirmware()
    {
        ThrowIfDisposed();
        return _control.RestoreFirmware();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Marshal.FreeHGlobal(_parameters);
        Marshal.FreeHGlobal(_capability);
        NativeLibrary.Free(_platformLibrary);
        NativeLibrary.Free(_deviceLibrary);
    }

    private static bool TryReadParameters(
        GetCpuParametersDelegate read,
        IntPtr buffer,
        double maximumWatts,
        out double watts,
        out string? error)
    {
        watts = 0;
        if (read(buffer) != 0)
        {
            error = "The AMD Ryzen Master driver did not return CPU power data.";
            return false;
        }

        return TryDecodeWatts(BitConverter.Int32BitsToSingle(
            Marshal.ReadInt32(buffer, LimitOffset)), maximumWatts, out watts, out error);
    }

    internal static bool TryDecodeWatts(float raw, double maximumWatts, out double watts, out string? error)
    {
        watts = 0;
        if (!float.IsFinite(raw) || raw <= 0)
        {
            error = $"The AMD CPU power data is not usable ({raw}).";
            return false;
        }

        if (!(raw >= CpuPowerLimit.MinimumWatts && raw <= maximumWatts))
        {
            error = $"The AMD CPU power data is not plausible ({raw} W).";
            return false;
        }

        watts = raw;
        error = null;
        return true;
    }

    private static TDelegate GetDelegate<TDelegate>(IntPtr library, string name)
        where TDelegate : Delegate =>
        Marshal.GetDelegateForFunctionPointer<TDelegate>(
            NativeLibrary.GetExport(library, name));

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    [StructLayout(LayoutKind.Sequential)]
    private struct CapabilityInfo
    {
        public double Minimum;
        public double Maximum;
        public double Step;
        public short IsSupported;
        public short IsEnabled;
        public int Padding;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetPlatformDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetCpuParametersDelegate(IntPtr buffer);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint GetCapabilitiesDelegate(uint capability, IntPtr information);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetPptLimitDelegate(uint watts, byte enabled);
}
