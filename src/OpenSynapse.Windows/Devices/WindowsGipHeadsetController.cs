using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenSynapse.Windows.Protocols;
using Windows.Gaming.Input;
using Windows.Gaming.Input.Custom;
using WinRT;

namespace OpenSynapse.Windows.Devices;

// WGI requires IAggregableInspectable before it creates its IGameController outer.
// Razer.Audio.Simone.Control.dll uses the same seven-slot ABI in AggregationWrapper.
internal sealed class WindowsGipHeadsetController
{
    internal static readonly Guid AggregableId = new("06E58977-7684-4DC5-BAD1-CDA52A4AA06D");
    private static readonly Guid UnknownId = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid InspectableId = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
    private static readonly Guid AgileId = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");
    private static readonly Guid InputSinkId = typeof(IGameControllerInputSink).GUID;
    private static readonly Guid GipSinkId = typeof(IGipGameControllerInputSink).GUID;
    private static readonly ConcurrentDictionary<nint, WindowsGipHeadsetController> Instances = new();

    private static readonly (nint Address, Delegate[] Roots) InspectableTable = Table(
        (QueryInterface)QueryInner, (ReferenceCount)AddRefInner, (ReferenceCount)ReleaseInner,
        (GetIids)GetInterfaceIds, (GetName)GetRuntimeClassName, (GetTrust)GetTrustLevel,
        (Aggregate)SetOuter);
    private static readonly (nint Address, Delegate[] Roots) InputTable = Table(
        (QueryInterface)QueryOuter, (ReferenceCount)AddRefOuter, (ReferenceCount)ReleaseOuter,
        (GetIids)GetInterfaceIds, (GetName)GetRuntimeClassName, (GetTrust)GetTrustLevel,
        (InputState)IgnoreInputState, (InputState)IgnoreInputState);
    private static readonly (nint Address, Delegate[] Roots) GipTable = Table(
        (QueryInterface)QueryOuter, (ReferenceCount)AddRefOuter, (ReferenceCount)ReleaseOuter,
        (GetIids)GetInterfaceIds, (GetName)GetRuntimeClassName, (GetTrust)GetTrustLevel,
        (KeyReceived)IgnoreKey, (MessageReceived)ReceiveMessage);

    private readonly WindowsGipHeadsetDiscovery.Controller _controller;
    private readonly nint _inner;
    private readonly Action<string>? _diagnostic;
    private nint _outer;
    private int _references = 1;
    private int _received;
    private nint Input => _inner + 2 * nint.Size;
    private nint Gip => _inner + 4 * nint.Size;

    private WindowsGipHeadsetController(WindowsGipHeadsetDiscovery.Controller controller, Action<string>? diagnostic)
    {
        _controller = controller;
        _diagnostic = diagnostic;
        _inner = Marshal.AllocHGlobal(6 * nint.Size);
        Marshal.WriteIntPtr(_inner, InspectableTable.Address);
        Marshal.WriteIntPtr(Input, InputTable.Address);
        Marshal.WriteIntPtr(Gip, GipTable.Address);
        for (var index = 1; index < 6; index += 2)
            Marshal.WriteIntPtr(_inner, index * nint.Size, _inner);
        Instances[_inner] = this;
    }

    internal static IInspectable Create(WindowsGipHeadsetDiscovery.Controller controller, Action<string>? diagnostic = null)
    {
        var native = new WindowsGipHeadsetController(controller, diagnostic);
        var pointer = native._inner;
        // Transfer the initial nondelegating reference to the factory's WinRT return value.
        using var reference = ObjectReference<WinRT.Interop.IUnknownVftbl>.Attach(ref pointer, InspectableId);
        return new IInspectable((IObjectReference)reference);
    }

    internal static WindowsGipHeadsetDiscovery.Controller? Resolve(IGameController value)
    {
        if (value is WindowsGipHeadsetDiscovery.Controller managed) return managed;
        using var reference = MarshalInterface<IGameController>.CreateMarshaler(value);
        if (Marshal.QueryInterface(reference.ThisPtr, in AggregableId, out var inner) < 0) return null;
        try { return Instances.TryGetValue(inner, out var native) ? native._controller : null; }
        finally { Marshal.Release(inner); }
    }

    private static WindowsGipHeadsetController From(nint self) => Instances[Marshal.ReadIntPtr(self, nint.Size)];

    private static int QueryInner(nint self, in Guid iid, out nint result)
    {
        var native = From(self);
        result = 0;
        if (iid == UnknownId || iid == InspectableId || iid == AggregableId)
        {
            result = native._inner;
            AddRefInner(result);
        }
        else if (iid == InputSinkId || iid == GipSinkId || iid == AgileId)
        {
            result = iid == GipSinkId ? native.Gip : native.Input;
            AddRefOuter(result);
        }
        return result == 0 ? unchecked((int)0x80004002) : 0;
    }

    private static int QueryOuter(nint self, in Guid iid, out nint result)
    {
        var outer = Volatile.Read(ref From(self)._outer);
        return outer == 0 ? QueryInner(self, iid, out result) : Marshal.QueryInterface(outer, in iid, out result);
    }

    private static uint AddRefInner(nint self) => (uint)Interlocked.Increment(ref From(self)._references);

    private static uint ReleaseInner(nint self)
    {
        var native = From(self);
        var remaining = Interlocked.Decrement(ref native._references);
        if (remaining == 0)
        {
            Instances.TryRemove(native._inner, out _);
            native._controller.Endpoint.Disconnect();
            Marshal.FreeHGlobal(native._inner);
        }
        return (uint)remaining;
    }

    private static uint AddRefOuter(nint self)
    {
        var outer = Volatile.Read(ref From(self)._outer);
        return outer == 0 ? AddRefInner(self) : (uint)Marshal.AddRef(outer);
    }

    private static uint ReleaseOuter(nint self)
    {
        var outer = Volatile.Read(ref From(self)._outer);
        return outer == 0 ? ReleaseInner(self) : (uint)Marshal.Release(outer);
    }

    private static int SetOuter(nint self, nint outer)
    {
        var native = From(self);
        if (outer == 0 || outer == native._inner || outer == native.Input || outer == native.Gip)
            return unchecked((int)0x80070057);
        // The outer owns the inner; retaining the outer here would create a COM reference cycle.
        if (Interlocked.CompareExchange(ref native._outer, outer, 0) != 0)
            return unchecked((int)0x80040110);
        native._diagnostic?.Invoke($"headset-audio native GIP aggregated pid={native._controller.Endpoint.ProductId:X4}");
        return 0;
    }

    private static int GetInterfaceIds(nint self, out uint count, out nint ids)
    {
        // The input sinks are cloaked, as in the native Razer controller.
        count = 0;
        ids = 0;
        return 0;
    }

    private static int GetRuntimeClassName(nint self, out nint name) { name = 0; return 0; }
    private static int GetTrustLevel(nint self, out int trust) { trust = 0; return 0; }
    private static int IgnoreInputState(nint self, ulong timestamp) => 0;
    private static int IgnoreKey(nint self, ulong timestamp, byte keyCode, byte isPressed) => 0;

    private static int ReceiveMessage(nint self, ulong timestamp, GipMessageClass messageClass,
        byte messageId, byte sequenceId, uint length, nint buffer)
    {
        if (messageId != RazerGipHeadsetProtocol.ResponseMessageId || length != RazerGipHeadsetProtocol.FrameLength)
            return 0;
        if (buffer == 0) return unchecked((int)0x80070057);
        try
        {
            var native = From(self);
            var report = new byte[RazerGipHeadsetProtocol.FrameLength];
            Marshal.Copy(buffer, report, 0, report.Length);
            if (Interlocked.Exchange(ref native._received, 1) == 0)
                native._diagnostic?.Invoke($"headset-audio native GIP first response pid={native._controller.Endpoint.ProductId:X4} message={messageId:X2} length={length}");
            native._controller.OnMessageReceived(timestamp, messageClass, messageId, sequenceId, report);
            return 0;
        }
        catch (Exception exception) { return exception.HResult; }
    }

    private static (nint Address, Delegate[] Roots) Table(params Delegate[] methods)
    {
        var address = RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(WindowsGipHeadsetController), methods.Length * nint.Size);
        for (var index = 0; index < methods.Length; index++)
            Marshal.WriteIntPtr(address, index * nint.Size, Marshal.GetFunctionPointerForDelegate(methods[index]));
        return (address, methods);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterface(nint self, in Guid iid, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReferenceCount(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIids(nint self, out uint count, out nint ids);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetName(nint self, out nint name);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetTrust(nint self, out int trust);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Aggregate(nint self, nint outer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int InputState(nint self, ulong timestamp);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MessageReceived(nint self, ulong timestamp, GipMessageClass messageClass,
        byte messageId, byte sequenceId, uint length, nint buffer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int KeyReceived(nint self, ulong timestamp, byte keyCode, byte isPressed);
}
