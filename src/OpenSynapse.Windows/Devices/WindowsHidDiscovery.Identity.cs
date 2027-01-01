using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Devices;

public sealed partial class WindowsHidDiscovery
{
    private static readonly Guid SystemContainerId =
        new("00000000-0000-0000-FFFF-FFFFFFFFFFFF");

    internal static string? TryGetHidRegistryInstanceId(string devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return null;
        var parts = devicePath.Split('#');
        for (var index = 0; index + 2 < parts.Length; index++)
            if (parts[index].EndsWith("hid", StringComparison.OrdinalIgnoreCase))
                return $@"HID\{parts[index + 1]}\{parts[index + 2]}";
        return null;
    }

    internal static string ResolveInputDeviceKey(string devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return string.Empty;
        try
        {
            var identity = TryGetHidRegistryInstanceId(devicePath) is { } instanceId
                ? GetDeviceIdentity(instanceId) : default;
            return GetPhysicalDeviceKey(devicePath,
                Guid.TryParse(identity.ContainerId, out var container) ? container : null, identity.UsbParentDeviceId);
        }
        catch { return string.Empty; }
    }

    internal static string GetPhysicalDeviceKey(string devicePath)
    {
        return GetPhysicalDeviceKey(devicePath, null, null);
    }

    internal static string GetPhysicalDeviceKey(string devicePath, Guid? containerId)
    {
        return GetPhysicalDeviceKey(devicePath, containerId, null);
    }

    internal static string GetPhysicalDeviceKey(
        string devicePath,
        Guid? containerId,
        string? usbParentDeviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        if (containerId is { } value && value != Guid.Empty && value != SystemContainerId)
        {
            return $"container:{value:D}";
        }

        // The system container is shared by unrelated devices, and a HID path alone
        // identifies an interface. The USB parent is the physical device when present.
        if (!string.IsNullOrWhiteSpace(usbParentDeviceId) && !IsBluetoothHidPath(devicePath))
        {
            return $"usb-parent:{usbParentDeviceId}";
        }

        var collection = devicePath.LastIndexOf("&col", StringComparison.OrdinalIgnoreCase);
        if (collection < 0)
        {
            return devicePath;
        }
        var instance = devicePath.IndexOf('#', collection);
        return instance >= 0 ? devicePath.Remove(collection, instance - collection) : devicePath;
    }

    internal static (string? ContainerId, string? UsbParentDeviceId) GetDeviceIdentity(string instanceId)
    {
        if (NativeMethods.CM_Locate_DevNodeW(out var devInst, instanceId, 0) != 0)
            return (null, null);

        var propertyKey = NativeMethods.DevpkeyDeviceContainerId;
        var buffer = new byte[16];
        var size = (uint)buffer.Length;
        var container = NativeMethods.CM_Get_DevNode_PropertyW(devInst, ref propertyKey,
            out var propertyType, buffer, ref size, 0) == 0 &&
            propertyType == NativeMethods.DevpropTypeGuid && size == buffer.Length
                ? ToContainerId(new Guid(buffer)) : null;
        var usbParent = instanceId.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) &&
            !instanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase)
                ? instanceId : TryGetUsbParentDeviceId(devInst);
        return (container, usbParent);
    }

    internal static string? GetParentInstanceId(string instanceId) =>
        NativeMethods.CM_Locate_DevNodeW(out var node, instanceId, 0) == 0 &&
        TryGetParentDevice(node, out var parent) && TryGetDeviceInstanceId(parent, out var id) ? id : null;

    private static string? TryGetUsbParentDeviceId(uint devInst)
    {
        if (devInst == 0 ||
            !TryGetParentDevice(devInst, out var parentDevInst) ||
            !TryGetDeviceInstanceId(parentDevInst, out var parentId))
        {
            return null;
        }

        if (parentId.Contains("&MI_", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryGetParentDevice(parentDevInst, out var compositeDevInst) ||
                !TryGetDeviceInstanceId(compositeDevInst, out var compositeId))
            {
                return null;
            }
            parentId = compositeId;
        }

        return parentId.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) ? parentId : null;
    }

    private static bool TryGetParentDevice(uint devInst, out uint parentDevInst) =>
        NativeMethods.CM_Get_Parent(out parentDevInst, devInst, 0) == 0;

    private static bool TryGetDeviceInstanceId(uint devInst, out string instanceId)
    {
        var buffer = new char[256];
        if (NativeMethods.CM_Get_Device_IDW(devInst, buffer, buffer.Length, 0) != 0)
        {
            instanceId = string.Empty;
            return false;
        }

        var terminator = Array.IndexOf(buffer, '\0');
        instanceId = new string(buffer, 0, terminator >= 0 ? terminator : buffer.Length);
        return instanceId.Length > 0;
    }

    internal static bool RequiresDeviceRestart(string? instanceId) =>
        !string.IsNullOrWhiteSpace(instanceId) &&
        NativeMethods.CM_Locate_DevNodeW(out var devInst, instanceId, 0) == 0 && RequiresDeviceRestart(devInst);

    private static bool RequiresDeviceRestart(uint devInst) =>
        NativeMethods.CM_Get_DevNode_Status(out _, out var problem, devInst, 0) == 0 && problem == 14;

    private static partial class NativeMethods
    {
        [DllImport("cfgmgr32.dll")]
        internal static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint CM_Locate_DevNodeW(out uint devInst, string instanceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint CM_Get_DevNode_PropertyW(uint devInst, ref Devpropkey propertyKey,
            out uint propertyType, [Out] byte[] buffer, ref uint bufferSize, uint flags);

        [DllImport("cfgmgr32.dll")]
        internal static extern uint CM_Get_Parent(out uint parentDevInst, uint devInst, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint CM_Get_Device_IDW(uint devInst, [Out] char[] buffer, int bufferLen, uint flags);
    }
}
