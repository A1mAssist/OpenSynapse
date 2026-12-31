#if DEBUG
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.DevicePacks;
using HidCollection = OpenSynapse.Windows.Devices.WindowsHidDiscovery.HidInterfaceDescriptor;

namespace OpenSynapse.App;

internal static class UsbPackMouseQa
{
    internal static IReadOnlyList<PackEndpoint> OfflineEndpoints(DevicePack pack) =>
        UsbPackMouse.MatchEndpoints(pack, pack.Matches.Single(), [Collection("A", 5, 6), Collection("A", 4, 520)])
            .Select(endpoint => endpoint with
            {
                Device = endpoint.Device with { Name = pack.Name + " · 模拟响应" },
                Open = () => new SampleReader(pack),
            }).ToArray();

    private sealed class SampleReader(DevicePack pack) : IPackMouseReader
    {
        public Task<PackMouseState> ReadAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var profile = UsbFeatureProfile.Find(pack, pack.Matches.Single())!;
            profile.Identify((_, _) => [5, 1, 86, 49, 48, 50]);
            var step = 0;
            return Task.FromResult(profile.ReadState(pack.Capabilities, (request, reportId) =>
                (++step, reportId, request) switch
                {
                    (1, 5, [5, 2, 0, 0, 0, 0]) => [5, 2, 1, 0, 0, 0],
                    (2, 4, [5, 17, 0, 0, 0, 0]) => GloriousModelDProtocolQa.Baseline(),
                    _ => throw new InvalidOperationException("Unexpected Model D feature exchange"),
                }));
        }
        public void Dispose() { }
    }

    internal static void Run()
    {
        var target = GloriousModelDProtocolQa.Target;
        var pack = new DevicePack("qa", "Model D", new(1, 0, 0), "sinowealth.model-d", 1, [target],
            new(PackBatteryUnit.None, GloriousModelDProtocolQa.DpiRange, PackStageSwitch.None, true, []));
        var command = Collection("A", 5, 6);
        var data = Collection("A", 4, 520);
        var second = Collection("B", 4, 520);
        var inputs = Collection("A", 7, 0) with { InputReportByteLength = 8 };
        var pair = Match(command, data, inputs, second, Collection("B", 5, 6));
        Check(pair.Count == 2 && pair[0].EndpointKey != pair[1].EndpointKey && pair[0].Device.Id != pair[1].Device.Id);
        foreach (var endpoint in pair)
        {
            Check(endpoint.ReadConstraint == "required-slot=1");
            using var reader = endpoint.Open(); // No native handles until the session explicitly reads.
            Check(reader is not (IPackTableWriter or IPackStageSelector or IPackPollingWriter) && endpoint.Device.InstanceId is null &&
                endpoint.Device.ProtocolFamily == DeviceProtocolFamilies.DevicePack &&
                !endpoint.Device.Id.Contains('#') && endpoint.Device.Access == DeviceAccessState.Available);
        }
        Check(Match(command, data with { RequiresRestart = true }).Single().Device.Access == DeviceAccessState.BusyOrUnavailable);
        Check(Match(command, data, data with { DevicePath = data.DevicePath + "-ambiguous" }).Count == 0);
        Check(Match(command, second).Count == 0);
        Check(Match(command, data with { DevicePath = command.DevicePath }).Count == 0);
        Check(Match(command with { FeatureReportByteLength = 5 }, data).Count == 0);
        Check(Match(command, data with { UsbParentDeviceId = @"USB\VID_258A&PID_0036\A" }).Count == 0);
        Check(Match(inputs, data).Count == 0);
        foreach (var wrong in new[] { data with { Usage = 2 }, data with { VendorId = 0x1532 },
                     data with { DevicePath = "qa#VID_258A&PID_0033&MI_00#A" }, data with { FeatureReportIds = null },
                     data with { DevicePath = "qa#BTHENUM&MI_01#A" }, data with { FeatureReportIds = new HashSet<byte> { 5 } },
                     data with { UsbParentDeviceId = null }, data with { PhysicalDeviceKey = "B" } })
            Check(Match(command, wrong).Count == 0);
        var denied = pack with { Capabilities = pack.Capabilities with { StageSwitch = PackStageSwitch.WriteTable } };
        Check(UsbPackMouse.MatchEndpoints(denied, target, [command, data]).Count == 0);

        IReadOnlyList<PackEndpoint> Match(params HidCollection[] items) => UsbPackMouse.MatchEndpoints(pack, target, items);
    }

    private static HidCollection Collection(string instance, byte reportId, ushort length) => new(
        $"qa#VID_258A&PID_0033&MI_01&COL{reportId}#{instance}", instance, 0x258A, 0x0033,
        0, 0, length, 0xFF00, 1, DeviceAccessState.Available, "Synthetic",
        UsbParentDeviceId: $@"USB\VID_258A&PID_0033\{instance}", FeatureReportIds: new HashSet<byte> { reportId });

    private static void Check(bool result)
    {
        if (!result) throw new InvalidOperationException("USB pack collection admission regression");
    }
}
#endif
