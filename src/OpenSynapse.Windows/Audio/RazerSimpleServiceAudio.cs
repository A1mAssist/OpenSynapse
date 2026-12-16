using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Audio;

public sealed record RazerSimpleServiceMicrophoneState(bool Muted, byte VolumePercent);

public sealed record RazerSimpleServiceSidetoneState(bool Muted, byte VolumePercent);

/// <summary>
/// The audio state exposed by Razer's Simple Service for the 059F endpoints.
/// A component is null when its endpoint or topology node is not present.
/// </summary>
public sealed record RazerSimpleServiceAudioState(
    RazerSimpleServiceMicrophoneState? Microphone,
    RazerSimpleServiceSidetoneState? Sidetone);

public interface IRazerSimpleServiceAudioController : IAsyncDisposable
{
    Task<RazerSimpleServiceAudioState> ReadAsync(CancellationToken cancellationToken = default);

    Task WriteMicrophoneVolumeAsync(byte volumePercent, CancellationToken cancellationToken = default);

    Task WriteSidetoneAsync(bool muted, byte volumePercent, CancellationToken cancellationToken = default);
}

/// <summary>
/// Pure endpoint-selection and dB/percent rules extracted from Razer's Simple Service
/// so they can be exercised without real audio hardware.
/// </summary>
internal static class RazerSimpleServiceAudioRules
{
    internal const string CaptureMarker = "- Chat";
    internal const string RenderMarker = "- Game";

    internal static string? SelectEndpointName(IEnumerable<string> names, bool capture)
    {
        var marker = capture ? CaptureMarker : RenderMarker;
        var matches = names
            .Where(name => !string.IsNullOrWhiteSpace(name) &&
                name.Contains(marker, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidOperationException(
                $"More than one {marker} endpoint belongs to this audio device."),
        };
    }

    internal static byte PercentFromDb(float level, float minimum, float maximum)
    {
        if (float.IsNaN(level) || float.IsNaN(minimum) || float.IsNaN(maximum) || minimum >= maximum)
            throw new InvalidDataException("The audio volume node reported an invalid dB range.");
        if (level <= minimum) return 0;
        if (level >= maximum) return 100;
        var percent = (int)(100 * Math.Pow(10, (level - maximum) / 20d) + 0.5);
        return (byte)Math.Clamp(percent, 0, 100);
    }

    internal static float DbFromPercent(byte percent, float minimum, float maximum)
    {
        if (float.IsNaN(minimum) || float.IsNaN(maximum) || minimum >= maximum)
            throw new InvalidDataException("The audio volume node reported an invalid dB range.");
        var clamped = Math.Clamp(percent, (byte)0, (byte)100);
        if (clamped == 0) return minimum;
        if (clamped > 99) return maximum;
        var db = maximum + 20 * Math.Log10(clamped / 100d);
        return (float)Math.Clamp(db, minimum, maximum);
    }
}

/// <summary>
/// Container-bound Windows audio controls. The 059F Simple Service contract uses
/// "- Chat" capture and "- Game" render endpoints. The separate system microphone
/// mute contract uses the unique capture endpoint in the same device container.
/// </summary>
public sealed partial class WindowsRazerSimpleServiceAudio : IRazerSimpleServiceAudioController
{
    private const uint ClsCtxAll = 23;
    private const uint StateActive = 1;
    private const int RenderFlow = 0;
    private const int CaptureFlow = 1;
    private const uint SidetoneMutePartId = 0x20009;
    private const uint SidetoneVolumePartId = 0x2000A;

    private static readonly Guid EnumeratorClassId = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static Guid EndpointVolumeIid = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static Guid DeviceTopologyIid = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
    private static Guid AudioMuteIid = new("DF45AEEA-B74A-4B6B-AFAD-2366B6AA012E");
    private static Guid AudioVolumeLevelIid = new("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC");
    private static PropertyKey DeviceContainerKey = new(
        new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
    private static PropertyKey FriendlyNameKey = new(
        new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    private readonly Guid _containerId;
    private readonly Action<string>? _diagnostic;

    public WindowsRazerSimpleServiceAudio(string? containerId, Action<string>? diagnostic = null)
    {
        _containerId = Guid.TryParse(containerId, out var parsed) ? parsed : Guid.Empty;
        _diagnostic = diagnostic;
    }

    public Task<RazerSimpleServiceAudioState> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadCore(cancellationToken), cancellationToken);

    public Task WriteMicrophoneVolumeAsync(
        byte volumePercent,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => WriteMicrophoneCore(volumePercent, cancellationToken), cancellationToken);

    public Task WriteSidetoneAsync(
        bool muted,
        byte volumePercent,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => WriteSidetoneCore(muted, volumePercent, cancellationToken), cancellationToken);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private RazerSimpleServiceAudioState ReadCore(CancellationToken cancellationToken)
    {
        var initialized = CoInitializeEx(0, 0);
        if (initialized < 0 && initialized != unchecked((int)0x80010106))
            Marshal.ThrowExceptionForHR(initialized);
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            RequireContainer();
            enumerator = CreateEnumerator();
            return new RazerSimpleServiceAudioState(
                TryReadMicrophone(enumerator, cancellationToken),
                TryReadSidetone(enumerator, cancellationToken));
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            throw new InvalidOperationException(
                $"The headset audio endpoints could not be read: {exception.Message}", exception);
        }
        finally
        {
            Release(enumerator);
            if (initialized >= 0) CoUninitialize();
        }
    }

    private void WriteMicrophoneCore(byte volumePercent, CancellationToken cancellationToken)
    {
        var initialized = CoInitializeEx(0, 0);
        if (initialized < 0 && initialized != unchecked((int)0x80010106))
            Marshal.ThrowExceptionForHR(initialized);
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? endpoint = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            RequireContainer();
            enumerator = CreateEnumerator();
            endpoint = SelectEndpoint(enumerator, CaptureFlow, capture: true, cancellationToken)
                ?? throw new InvalidOperationException(
                    "The headset microphone endpoint (- Chat) is unavailable.");
            Marshal.ThrowExceptionForHR(endpoint.Activate(ref EndpointVolumeIid, ClsCtxAll, 0, out var instance));
            volume = (IAudioEndpointVolume)instance;
            var target = Math.Clamp((int)volumePercent, 0, 100);
            Marshal.ThrowExceptionForHR(volume.SetMasterVolumeLevelScalar(target / 100f, 0));
            Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out var actualScalar));
            var actualPercent = (int)Math.Round(actualScalar * 100);
            if (Math.Abs(actualPercent - target) > 1)
                throw new InvalidOperationException(
                    "The headset microphone endpoint did not retain the requested volume.");
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            throw new InvalidOperationException(
                $"The headset microphone endpoint could not be updated: {exception.Message}", exception);
        }
        finally
        {
            Release(volume);
            Release(endpoint);
            Release(enumerator);
            if (initialized >= 0) CoUninitialize();
        }
    }

    private void WriteSidetoneCore(bool muted, byte volumePercent, CancellationToken cancellationToken)
    {
        var initialized = CoInitializeEx(0, 0);
        if (initialized < 0 && initialized != unchecked((int)0x80010106))
            Marshal.ThrowExceptionForHR(initialized);
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? endpoint = null;
        IDeviceTopology? topology = null;
        IPart? mutePart = null;
        IPart? volumePart = null;
        IAudioMute? muteNode = null;
        IAudioVolumeLevel? volumeNode = null;
        try
        {
            RequireContainer();
            enumerator = CreateEnumerator();
            endpoint = SelectEndpoint(enumerator, RenderFlow, capture: false, cancellationToken)
                ?? throw new InvalidOperationException(
                    "The headset playback endpoint (- Game) is unavailable.");
            Marshal.ThrowExceptionForHR(endpoint.Activate(ref DeviceTopologyIid, ClsCtxAll, 0, out var topologyInstance));
            topology = (IDeviceTopology)topologyInstance;
            Marshal.ThrowExceptionForHR(topology.GetPartById(SidetoneMutePartId, out mutePart));
            Marshal.ThrowExceptionForHR(topology.GetPartById(SidetoneVolumePartId, out volumePart));
            Marshal.ThrowExceptionForHR(mutePart.Activate(ClsCtxAll, ref AudioMuteIid, out var muteInstance));
            muteNode = (IAudioMute)muteInstance;
            Marshal.ThrowExceptionForHR(volumePart.Activate(ClsCtxAll, ref AudioVolumeLevelIid, out var volumeInstance));
            volumeNode = (IAudioVolumeLevel)volumeInstance;

            Marshal.ThrowExceptionForHR(volumeNode.GetChannelCount(out var channels));
            Marshal.ThrowExceptionForHR(volumeNode.GetLevelRange(0, out var minimum, out var maximum, out _));
            var targetDb = RazerSimpleServiceAudioRules.DbFromPercent(volumePercent, minimum, maximum);
            for (uint channel = 0; channel < Math.Max(channels, 1u); channel++)
                Marshal.ThrowExceptionForHR(volumeNode.SetLevel(channel, targetDb, 0));
            Marshal.ThrowExceptionForHR(muteNode.SetMute(muted, 0));

            Marshal.ThrowExceptionForHR(muteNode.GetMute(out var actualMuted));
            Marshal.ThrowExceptionForHR(volumeNode.GetLevel(0, out var actualDb));
            var actualPercent = RazerSimpleServiceAudioRules.PercentFromDb(actualDb, minimum, maximum);
            var requested = Math.Clamp((int)volumePercent, 0, 100);
            if (actualMuted != muted || Math.Abs(actualPercent - requested) > 1)
                throw new InvalidOperationException(
                    "The headset sidetone node did not retain the requested volume or mute.");
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            throw new InvalidOperationException(
                $"The headset sidetone node could not be updated: {exception.Message}", exception);
        }
        finally
        {
            Release(volumeNode);
            Release(muteNode);
            Release(volumePart);
            Release(mutePart);
            Release(topology);
            Release(endpoint);
            Release(enumerator);
            if (initialized >= 0) CoUninitialize();
        }
    }

    private RazerSimpleServiceMicrophoneState? TryReadMicrophone(
        IMMDeviceEnumerator enumerator,
        CancellationToken cancellationToken)
    {
        IMMDevice? endpoint = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            endpoint = SelectEndpoint(enumerator, CaptureFlow, capture: true, cancellationToken);
            if (endpoint is null) return null;
            Marshal.ThrowExceptionForHR(endpoint.Activate(ref EndpointVolumeIid, ClsCtxAll, 0, out var instance));
            volume = (IAudioEndpointVolume)instance;
            Marshal.ThrowExceptionForHR(volume.GetMute(out var muted));
            Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out var scalar));
            var percent = (byte)Math.Clamp((int)Math.Round(scalar * 100), 0, 100);
            return new RazerSimpleServiceMicrophoneState(muted, percent);
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or InvalidOperationException)
        {
            _diagnostic?.Invoke($"simpleService microphone read failed: {exception.Message}");
            return null;
        }
        finally
        {
            Release(volume);
            Release(endpoint);
        }
    }

    private RazerSimpleServiceSidetoneState? TryReadSidetone(
        IMMDeviceEnumerator enumerator,
        CancellationToken cancellationToken)
    {
        IMMDevice? endpoint = null;
        IDeviceTopology? topology = null;
        IPart? mutePart = null;
        IPart? volumePart = null;
        IAudioMute? muteNode = null;
        IAudioVolumeLevel? volumeNode = null;
        try
        {
            endpoint = SelectEndpoint(enumerator, RenderFlow, capture: false, cancellationToken);
            if (endpoint is null) return null;
            Marshal.ThrowExceptionForHR(endpoint.Activate(ref DeviceTopologyIid, ClsCtxAll, 0, out var topologyInstance));
            topology = (IDeviceTopology)topologyInstance;
            if (topology.GetPartById(SidetoneMutePartId, out mutePart) < 0 ||
                topology.GetPartById(SidetoneVolumePartId, out volumePart) < 0)
            {
                return null;
            }

            Marshal.ThrowExceptionForHR(mutePart.Activate(ClsCtxAll, ref AudioMuteIid, out var muteInstance));
            muteNode = (IAudioMute)muteInstance;
            Marshal.ThrowExceptionForHR(volumePart.Activate(ClsCtxAll, ref AudioVolumeLevelIid, out var volumeInstance));
            volumeNode = (IAudioVolumeLevel)volumeInstance;
            Marshal.ThrowExceptionForHR(muteNode.GetMute(out var muted));
            Marshal.ThrowExceptionForHR(volumeNode.GetLevelRange(0, out var minimum, out var maximum, out _));
            Marshal.ThrowExceptionForHR(volumeNode.GetLevel(0, out var level));
            return new RazerSimpleServiceSidetoneState(
                muted,
                RazerSimpleServiceAudioRules.PercentFromDb(level, minimum, maximum));
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or InvalidOperationException)
        {
            _diagnostic?.Invoke($"simpleService sidetone read failed: {exception.Message}");
            return null;
        }
        finally
        {
            Release(volumeNode);
            Release(muteNode);
            Release(volumePart);
            Release(mutePart);
            Release(topology);
            Release(endpoint);
        }
    }

    private IMMDevice? SelectEndpoint(
        IMMDeviceEnumerator enumerator,
        int flow,
        bool capture,
        CancellationToken cancellationToken,
        bool requireNameMarker = true)
    {
        IMMDeviceCollection? devices = null;
        IMMDevice? selected = null;
        var endpointKind = requireNameMarker
            ? capture ? RazerSimpleServiceAudioRules.CaptureMarker : RazerSimpleServiceAudioRules.RenderMarker
            : capture ? "capture" : "render";
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(flow, StateActive, out devices));
            Marshal.ThrowExceptionForHR(devices.GetCount(out var count));
            for (uint index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Marshal.ThrowExceptionForHR(devices.Item(index, out var device));
                var keep = false;
                try
                {
                    if (ReadContainer(device) != _containerId) continue;
                    if (requireNameMarker)
                    {
                        var name = ReadFriendlyName(device);
                        if (name is null || !ContainsMarker(name, capture)) continue;
                    }
                    if (selected is not null)
                        throw new InvalidOperationException(
                            $"More than one {endpointKind} endpoint belongs to this audio device.");
                    selected = device;
                    keep = true;
                }
                finally
                {
                    if (!keep) Release(device);
                }
            }

            var result = selected;
            selected = null;
            return result;
        }
        finally
        {
            Release(selected);
            Release(devices);
        }
    }

    private static bool ContainsMarker(string name, bool capture) =>
        name.Contains(capture ? RazerSimpleServiceAudioRules.CaptureMarker : RazerSimpleServiceAudioRules.RenderMarker,
            StringComparison.OrdinalIgnoreCase);

    private void RequireContainer()
    {
        if (_containerId == Guid.Empty)
            throw new InvalidOperationException("The headset container ID is unavailable.");
    }

    private static IMMDeviceEnumerator CreateEnumerator() =>
        (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClassId, true)!)!;

    private static Guid ReadContainer(IMMDevice device)
    {
        IPropertyStore? properties = null;
        var value = new PropVariant();
        try
        {
            Marshal.ThrowExceptionForHR(device.OpenPropertyStore(0, out properties));
            if (properties.GetValue(ref DeviceContainerKey, out value) < 0 ||
                value.Type != 72 || value.Pointer == 0)
                return Guid.Empty;
            return Marshal.PtrToStructure<Guid>(value.Pointer);
        }
        finally
        {
            PropVariantClear(ref value);
            Release(properties);
        }
    }

    private static string? ReadFriendlyName(IMMDevice device)
    {
        IPropertyStore? properties = null;
        var value = new PropVariant();
        try
        {
            Marshal.ThrowExceptionForHR(device.OpenPropertyStore(0, out properties));
            if (properties.GetValue(ref FriendlyNameKey, out value) < 0 ||
                value.Type is not (31 or 30) || value.Pointer == 0)
                return null;
            return Marshal.PtrToStringUni(value.Pointer);
        }
        finally
        {
            PropVariantClear(ref value);
            Release(properties);
        }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid formatId, uint id)
    {
        public Guid FormatId = formatId;
        public uint Id = id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Pointer;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, nint parameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object value);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint notify);
        [PreserveSig] int UnregisterControlChangeNotify(nint notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float level, nint context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, nint context);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, nint context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, nint context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out nint connector);
        [PreserveSig] int GetSubunitCount(out uint count);
        [PreserveSig] int GetSubunit(uint index, out nint subunit);
        [PreserveSig] int GetPartById(uint id, out IPart part);
        [PreserveSig] int GetDeviceId(out nint deviceId);
        [PreserveSig] int GetSignalPath(nint input, nint output, int reuse, out nint parts);
    }

    [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPart
    {
        [PreserveSig] int GetName(out nint name);
        [PreserveSig] int GetLocalId(out uint id);
        [PreserveSig] int GetGlobalId(out nint id);
        [PreserveSig] int GetPartType(out int type);
        [PreserveSig] int GetSubType(out Guid subType);
        [PreserveSig] int GetControlInterfaceCount(out uint count);
        [PreserveSig] int GetControlInterface(uint index, out nint description);
        [PreserveSig] int EnumPartsIncoming(out nint parts);
        [PreserveSig] int EnumPartsOutgoing(out nint parts);
        [PreserveSig] int GetTopologyObject(out nint topology);
        [PreserveSig] int Activate(uint context, ref Guid iid,
            [MarshalAs(UnmanagedType.IUnknown)] out object value);
        [PreserveSig] int RegisterControlChangeCallback(ref Guid iid, nint notify);
        [PreserveSig] int UnregisterControlChangeCallback(nint notify);
    }

    [ComImport, Guid("DF45AEEA-B74A-4B6B-AFAD-2366B6AA012E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMute
    {
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioVolumeLevel
    {
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int GetLevelRange(uint channel, out float minimum, out float maximum, out float increment);
        [PreserveSig] int GetLevel(uint channel, out float level);
        [PreserveSig] int SetLevel(uint channel, float level, nint context);
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
}
