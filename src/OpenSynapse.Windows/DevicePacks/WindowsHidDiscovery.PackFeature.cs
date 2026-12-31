using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenSynapse.Windows.Devices;

public sealed partial class WindowsHidDiscovery
{
    // A cached discovery record is not authority to send a query on a newly opened handle.
    internal static SafeFileHandle OpenPackFeature(HidInterfaceDescriptor endpoint, ushort revision, bool sendQuery)
    {
        var access = NativeMethods.GENERIC_READ | (sendQuery ? NativeMethods.GENERIC_WRITE : 0);
        var handle = NativeMethods.CreateFile(endpoint.DevicePath, access,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE, IntPtr.Zero,
            NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle == NativeMethods.INVALID_HANDLE_VALUE)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "feature.open");
        try
        {
            var attributes = new NativeMethods.HidAttributes { Size = (uint)Marshal.SizeOf<NativeMethods.HidAttributes>() };
            if (!NativeMethods.HidD_GetAttributes(handle, ref attributes) || attributes.VersionNumber != revision ||
                attributes.VendorId != endpoint.VendorId || attributes.ProductId != endpoint.ProductId)
                throw new InvalidDataException("feature.identity");
            if (!NativeMethods.HidD_GetPreparsedData(handle, out var preparsed))
                throw new InvalidDataException("feature.descriptor");
            try
            {
                if (NativeMethods.HidP_GetCaps(preparsed, out var caps) < 0 ||
                    caps.UsagePage != endpoint.UsagePage || caps.Usage != endpoint.Usage ||
                    caps.FeatureReportByteLength != endpoint.FeatureReportByteLength ||
                    endpoint.FeatureReportIds is null || ReadFeatureReportIds(preparsed,
                        caps.NumberFeatureValueCaps, caps.NumberFeatureButtonCaps,
                        NativeMethods.HidP_GetValueCaps, NativeMethods.HidP_GetButtonCaps,
                        caps.FeatureReportByteLength, NativeMethods.HidP_InitializeReportForID)
                        ?.SetEquals(endpoint.FeatureReportIds) != true)
                    throw new InvalidDataException("feature.collection");
            }
            finally { NativeMethods.HidD_FreePreparsedData(preparsed); }
            return new SafeFileHandle(handle, ownsHandle: true);
        }
        catch
        {
            NativeMethods.CloseHandle(handle);
            throw;
        }
    }
}
