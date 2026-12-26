#if DEBUG
using System.Reflection;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task<string> VerifyKeyboardReplayAsync()
    {
        foreach (var pid in new ushort[] { 0x02B0, 0x02A7 })
        {
            byte mode = 0, usage = 41;
            var busy = false;
            var startTyping = false;
            var corrupt = true;
            var rejectWrite = false;
            var rejectProbe = false;
            var writes = 0;
            var switches = new List<byte>();
            var hid = new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(report =>
            {
                report[1] = 2;
                switch (report[7], report[8])
                {
                    case (5, 0x88):
                        report[13] = RazerOnboardProfileProtocol.ProfileNameStructureLength;
                        report[14] = report[9] == 1 ? (byte)4 : report[9];
                        break;
                    case (5, 0x81): new byte[] { 4, 1, 2, 3, 4 }.CopyTo(report, 9); break;
                    case (0, 0x84):
                        if (startTyping) busy = true;
                        report[9] = mode;
                        break;
                    case (0, 4): switches.Add(mode = report[9]); break;
                    case (2, 0x99):
                        if (corrupt) report[11] = 0;
                        report[12] = 2;
                        report[14] = 4;
                        break;
                    case (2, 0x9E):
                        if (mode == 0 && rejectProbe) throw new NotSupportedException("Driver mode required");
                        report[12] = 2;
                        report[13] = 2;
                        report[15] = report[11] == 0 ? usage : (byte)44;
                        break;
                    case (2, 0x0D) when mode == 3 && report[9] == 4:
                        writes++;
                        usage = report[15];
                        if (rejectWrite && usage == 6) throw new IOException("QA lost assignment acknowledgement");
                        break;
                    default: throw new InvalidOperationException($"Unexpected command {report[7]:X2}/{report[8]:X2}");
                }
                report[89] = RazerFeatureReport.CalculateCrc(report);
                return report;
            });
            var connection = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, pid)!,
                "replay-qa", "replay-qa", RazerHidEndpointState.Resolved, new HashSet<RazerHidBackendCapability>
                {
                    RazerHidBackendCapability.OnboardProfileRead, RazerHidBackendCapability.OnboardProfileWrite,
                    RazerHidBackendCapability.MappingRead, RazerHidBackendCapability.MappingWrite,
                    RazerHidBackendCapability.AnalogKeyRead, RazerHidBackendCapability.AnalogKeyWrite,
                }, new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
            var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, hid);
            var applier = new RazerHidProfileApplier(service, _ => connection) { KeyboardBusy = () => busy };
            var document = ProfileDocument.CreateDefault();
            var keyboard = document.Profiles[document.ActiveProfileName].Global.Keyboard;
            keyboard.MappingOnboardProfileId = 4;
            var esc = new ButtonMappingProfile { ButtonId = 41, Mode = 0, FunctionId = 2, FunctionData = [0, 41],
                AnalogActuationThreshold = 1024, AnalogReleaseThreshold = 512 };
            keyboard.ButtonMappings = [esc, new() { ButtonId = 41, Mode = 1, FunctionId = 2, FunctionData = [0, 44] }];
            var device = connection.ToDescriptor();
            const PowerSourceKind power = PowerSourceKind.FullPowerAdapter;
            Task<ProfileDeviceApplyResult> Replay(bool automatic = true) => applier.ApplyAsync(
                new(document, device, power, ProfileResolver.Resolve(document, device, power))
                { IsAutomatic = automatic, PreserveOnboardSelection = true }, CancellationToken.None);
            void Check(bool ok, string step, ProfileDeviceApplyResult result)
            {
                if (!ok) throw new InvalidOperationException($"{pid:X4} {step}: modes={string.Join(',', switches)}; " +
                    string.Join(';', result.Items.Select(i => $"{i.Key} {i.Status} {i.Error}")));
            }

            for (var i = 0; i < 3; i++)
            {
                if (i == 1) service.InvalidateKeyboardMappingReplay();
                var failed = await Replay();
                Check(failed.Status == ProfileDeviceApplyStatus.Failed && switches.Count == 0 && writes == 0 &&
                    failed.Items.Any(item => item.Error?.Contains("Unexpected actuation keys") == true) &&
                    !RazerHidProfileApplier.ShouldRefreshMappings(failed), "bad actuation backup", failed);
            }
            corrupt = false;
            var same = await Replay();
            Check(same.Status == ProfileDeviceApplyStatus.Applied && switches.Count == 0 &&
                !RazerHidProfileApplier.ShouldRefreshMappings(same), "matching preset", same);
            esc.FunctionData = [0, 5];
            busy = true;
            var deferred = await Replay();
            Check(deferred.Items.Contains(RazerHidProfileApplier.KeyboardDeferred) && switches.Count == 0,
                "busy keyboard", deferred);
            startTyping = true;
            busy = false;
            var midRead = await Replay();
            Check(midRead.Items.Contains(RazerHidProfileApplier.KeyboardDeferred) && switches.Count == 0,
                "input during probe", midRead);
            startTyping = false;
            busy = false;
            rejectProbe = true;
            var changed = await Replay();
            Check(changed.Status == ProfileDeviceApplyStatus.Applied && switches is [3, 0] && usage == 5 && writes == 1,
                "changed preset", changed);
            rejectProbe = false;
            switches.Clear();
            var repeat = await Replay();
            Check(repeat.Status != ProfileDeviceApplyStatus.Failed && switches.Count == 0, "repeat", repeat);
            esc.FunctionData = [0, 6];
            rejectWrite = true;
            var error = await Replay();
            Check(error.Status == ProfileDeviceApplyStatus.Failed && mode == 0 && usage == 5 && writes == 3 &&
                error.Items.All(item => item.Key != "mapping.onboard-profile"), "restore after failure", error);
            switches.Clear();
            var retry = await Replay();
            Check(retry.Status == ProfileDeviceApplyStatus.Failed && switches.Count == 0,
                "no background retry", retry);
            rejectWrite = false;
            busy = true;
            var manual = await Replay(false);
            Check(manual.Status == ProfileDeviceApplyStatus.Applied && mode == 0 && usage == 6,
                "manual retry", manual);

            if (pid != 0x02B0) continue;
            await using var main = new MainViewModel(
                DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(),
                DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileSwitchQaNoIo>(),
                DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(),
                razerHidDeviceService: service, liteMode: true);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MainViewModel).GetField("_profile", flags)!.SetValue(main, document);
            typeof(RazerHidWorkspace).GetField("_connectionSnapshot", flags)!.SetValue(main.RazerHid, new[] { connection });
            var live = typeof(RefreshWorkspace).GetField("_hidSettingsApplier", flags)!.GetValue(main.Refresh);
            typeof(RazerHidProfileApplier).GetProperty("KeyboardBusy", flags)!.SetValue(live, (Func<bool>)(() => busy));
            var apply = typeof(RefreshWorkspace).GetMethod("ApplyLoadedHidAsync", flags)!;
            switches.Clear();
            esc.FunctionData = [0, 7];
            var pending = await (Task<DeviceProfileApplySummary>)apply.Invoke(main.Refresh, [power, CancellationToken.None, null, false])!;
            Check(pending.Devices.Single().Items.Contains(RazerHidProfileApplier.KeyboardDeferred), "pending replay", pending.Devices.Single());
            var game = Path.GetFullPath("C:/Games/replay-qa.exe");
            var rules = new DeviceApplicationSwitchCoordinator();
            document.Profiles["game"] = new ProfileDefinition { Global = { Keyboard = keyboard } };
            main.Refresh.ConfigureDeviceApplicationSwitch(rules, () => new DeviceApplicationRuleDocument(1, true,
                [new DeviceApplicationRule("qa", "game", game, true) { ApplyLighting = false }]), () => { });
            keyboard.ButtonMappings = [esc]; // The missing outgoing layer would trigger a driver-mode snapshot.
            await main.Refresh.SwitchDeviceProfilesAsync(game, default);
            if (switches.Count != 0 || rules.States.Values.Any(state => state.AppliedProfileName != null))
                throw new InvalidOperationException("A busy rule entered mapping mode or claimed success.");
            busy = false;
            startTyping = true;
            await main.Refresh.SwitchDeviceProfilesAsync(game, default);
            if (!busy || switches.Count != 0 || rules.States.Values.Any(state => state.Status == DeviceApplicationSwitchStatus.ApplyFailed))
                throw new InvalidOperationException("A rule snapshot ignored new input or treated deferral as a failure.");
            startTyping = false;
            esc.FunctionData = [0, 8];
            busy = false;
            await main.Refresh.SwitchDeviceProfilesAsync(null, default);
            await main.Refresh.SwitchDeviceProfilesAsync(null, default);
            if (switches is not [3, 0] || usage != 8)
                throw new InvalidOperationException($"Idle watch did not replay the latest mapping once: {usage}, {string.Join(',', switches)}");
        }
        return "PASS keyboard replay: 02B0/02A7 corrupt backup, both layers, input, fallback, rollback, retry, rule and idle watch";
    }
}
#endif
