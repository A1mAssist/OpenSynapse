#if DEBUG
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchProfileSwitchQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_SWITCH_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Profile switching QA requires an isolated instance.");
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 12 };
        var result = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(result, "ProfileSwitchQaResult");
        foreach (var mode in new[] { "receiver", "empty", "direct", "edit-switch", "mapping", "mapping-rule", "headset-rule", "blade-rule" })
        {
            var button = new Button { Content = mode };
            AutomationProperties.SetAutomationId(button, "ProfileSwitchQa_" + mode);
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try
                {
                    await CheckProfileSwitchQaAsync(mode);
                    result.Text = $"PASS {mode}: A-B-A hardware, view model, profile isolation";
                }
                catch (Exception error) { result.Text = "FAIL " + error; }
                finally { button.IsEnabled = true; }
            };
            root.Children.Add(button);
        }
        root.Children.Add(result);
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse Profile Switch QA", Content = root };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1100, 850));
        _settingAutoApplyQaWindow.Activate();
        return true;
    }

    private static async Task CheckProfileSwitchQaAsync(string mode)
    {
        if (mode == "blade-rule")
        {
            await CheckBladeProfileSwitchQaAsync();
            return;
        }
        if (mode == "headset-rule")
        {
            await CheckHeadsetProfileSwitchQaAsync();
            return;
        }
        if (mode is "mapping" or "mapping-rule")
        {
            await CheckProfileMappingSwitchQaAsync(mode == "mapping-rule");
            return;
        }
        var transport = new ProfileSwitchQaTransport();
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
        await using var main = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(),
            razerHidDeviceService: service, liteMode: true);
        var document = ProfileDocument.CreateDefault();
        ProfileCatalog.Rename(document, document.ActiveProfileName, "A");
        ProfileCatalog.Create(document, "B");
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00C5)!;
        var connection = new RazerHidDeviceConnection(definition,
            mode == "direct" ? "qa-mouse-00C5" : "qa-receiver-00B3",
            mode == "direct" ? "qa-container" : "qa-container#linked-00C5",
            RazerHidEndpointState.Resolved,
            new HashSet<RazerHidBackendCapability>
            {
                RazerHidBackendCapability.PollingRateRead, RazerHidBackendCapability.PollingRateWrite,
                RazerHidBackendCapability.IdleTimeoutRead, RazerHidBackendCapability.IdleTimeoutWrite,
                RazerHidBackendCapability.LowBatteryThresholdRead, RazerHidBackendCapability.LowBatteryThresholdWrite,
            }, new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null)
        { PollingRateUsesHighRate = true };
        var descriptor = connection.ToDescriptor();
        var receiver = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00B3)!,
            connection.DevicePath, "qa-container", RazerHidEndpointState.Resolved,
            new HashSet<RazerHidBackendCapability>(), new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        var key = ProfileResolver.GetDeviceKey(descriptor);
        foreach (var (name, rate, fullscreen, idle, threshold) in new[]
        {
            ("A", 8000, 1000, 180, 30), ("B", 1000, 8000, 240, 35),
        })
            document.Profiles[name].Devices[key] = new DeviceProfileSettings
            {
                Viper = new MouseProfileSettings
                {
                    PollingRateHertz = rate, FullscreenPollingRateHertz = fullscreen,
                    IdleSeconds = idle, LowBatteryThresholdPercent = threshold,
                },
            };

        Set(main, "_profile", document);
        if (mode == "edit-switch")
        {
            var editingMouse = (RazerHidDeviceViewModel)typeof(RazerHidWorkspace)
                .GetMethod("CreateDeviceViewModel", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(main.RazerHid, [connection])!;
            await using var editingLifetime = editingMouse;
            await editingMouse.LoadBasicStateAsync();
            main.Profiles.RefreshProfileState();
            editingMouse.IdleTimeoutSeconds = 360;
            var edit = editingMouse.PrepareIdleAutoApply(default)!;
            transport.HoldIdleWrite = true;
            var editing = edit();
            await transport.IdleWriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var switching = main.Profiles.SelectProfileAsync("B");
            transport.ReleaseIdleWrite.SetResult();
            Require(await editing is null, "Edit failed: " + editingMouse.ErrorText);
            await switching;
            Require(document.Profiles["A"].Devices[key].Viper.IdleSeconds == 360,
                "The edit was not saved to its original profile A.");
            Require(document.Profiles["B"].Devices[key].Viper.IdleSeconds == 240,
                "The pending edit overwrote profile B.");
            Require(document.ActiveProfileName == "B", "Profile switch did not finish.");
            var persisted = await new ProfileStore().LoadAsync();
            Require(persisted.Profiles["A"].Devices[key].Viper.IdleSeconds == 360 &&
                persisted.Profiles["B"].Devices[key].Viper.IdleSeconds == 240,
                "The durable profiles do not match the completed edit.");
            var writes = transport.Writes;
            Require(await edit() is not null && transport.Writes == writes,
                "A stale queued edit wrote after the profile changed.");

            var gate = (DeviceOperationGate)typeof(MainViewModel)
                .GetField("_deviceOperationGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            using var cancellation = new CancellationTokenSource();
            editingMouse.IdleTimeoutSeconds = 480;
            var cancelledEdit = editingMouse.PrepareIdleAutoApply(cancellation.Token)!;
            await gate.WaitAsync();
            try
            {
                // A queued edit has its own async flow, otherwise this test re-enters the gate.
                Task<string?> pending;
                using (ExecutionContext.SuppressFlow()) pending = Task.Run(cancelledEdit);
                cancellation.Cancel();
                try { await pending; throw new InvalidOperationException("A cancelled queued edit ran."); }
                catch (OperationCanceledException) { }
                Require(gate.CurrentCount == 0 && transport.Writes == writes,
                    "Cancellation released another operation's gate or wrote the device.");
            }
            finally { gate.Release(); }
            await main.Profiles.SelectProfileAsync("A");
            Require(document.ActiveProfileName == "A", "An edit left profile switching blocked.");
            return;
        }

        var saves = 0;
        var mouse = new RazerHidDeviceViewModel(service, connection,
            getActiveProfile: () => document.Profiles[document.ActiveProfileName],
            saveProfileAsync: _ => { saves++; return Task.FromResult(true); }, getProfileDocument: () => document);
        Set(main, "_profile", document);
        Set(main, "_deviceDescriptors", mode switch
        {
            "empty" => Array.Empty<DeviceDescriptor>(),
            "receiver" => new[] { receiver.ToDescriptor() with { InstanceId = null } },
            _ => new[] { descriptor with { InstanceId = null } },
        });
        Set(main.RazerHid, "_connectionSnapshot", mode == "direct" ? new[] { connection } : new[] { receiver, connection });
        Set(main.RazerHid, "_selectedDevice", mouse);
        var apply = typeof(RefreshWorkspace).GetMethod("ApplyLoadedProfileAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var telemetry = new RazerDeviceTelemetry(null, null, null, null, null, null, null, null, null, null, [], DateTimeOffset.UtcNow);
        var saved = JsonSerializer.Serialize(document.Profiles);
        await mouse.LoadBasicStateAsync();
        foreach (var name in new[] { "A", "B", "A" })
        {
            ProfileCatalog.Select(document, name);
            var applied = await (Task<ProfileApplyResult?>)apply.Invoke(main.Refresh,
                [telemetry, PowerSourceKind.Battery, CancellationToken.None, null])!;
            Require(applied is { Succeeded: true, AppliedCount: >= 3 }, "Profile replay missed the mouse or failed: " +
                string.Join("; ", applied?.Errors ?? []));
            await main.RazerHid.RefreshSelectedStateAsync(CancellationToken.None);
            var expected = document.Profiles[name].Devices[key].Viper;
            Require(mouse.SelectedPollingRate == expected.PollingRateHertz &&
                mouse.IdleTimeoutSeconds == expected.IdleSeconds &&
                mouse.LowBatteryThresholdPercent == expected.LowBatteryThresholdPercent &&
                mouse.FullscreenPollingEnabled &&
                mouse.PollingOptions[mouse.SelectedFullscreenPollingRateIndex] == expected.FullscreenPollingRateHertz,
                $"{name}: stale controls after replay");
            Require(mouse.PreparePollingAutoApply(default) is null && mouse.PrepareIdleAutoApply(default) is null &&
                mouse.PrepareLowBatteryAutoApply(default) is null, "Readback queued an automatic save");
            Require(saves == 0 && saved == JsonSerializer.Serialize(document.Profiles), "Readback changed a saved profile");
        }
        Require(transport.Writes == 9, "Unexpected write count: " + transport.Writes);

        static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    public class ProfileSwitchQaNoIo : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException("QA must not access hardware: " + targetMethod?.Name);
    }

    private sealed class ProfileSwitchQaTransport : IRazerFeatureTransport
    {
        internal Dictionary<byte, (byte Function, byte[] Data)> Mappings { get; } = new()
        { [0] = (RazerHidMappingFunctions.ButtonCode, [2]), [1] = (RazerHidMappingFunctions.KeyCode, [0, 4]) };
        internal bool FailMappingRead;
        internal int PresetFallbacks;
        private byte _rate = 0x08;
        private int _idle = 60;
        private byte _threshold = 13;
        internal int Writes;
        internal bool HoldIdleWrite;
        internal TaskCompletionSource IdleWriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseIdleWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize,
            byte commandClass, byte commandId, ReadOnlyMemory<byte> arguments, TimeSpan deviceWait,
            CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false) =>
            throw new InvalidOperationException("QA must use prepared requests.");

        public async Task<byte[]> QueryPreparedAsync(string devicePath, ReadOnlyMemory<byte> request,
            TimeSpan deviceWait, CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false)
        {
            if (!devicePath.StartsWith("qa-", StringComparison.Ordinal)) throw new InvalidOperationException("Non-QA endpoint");
            var response = request.ToArray();
            if (HoldIdleWrite && response[7] == 0x07 && response[8] == 0x03)
            {
                IdleWriteStarted.TrySetResult();
                await ReleaseIdleWrite.Task.WaitAsync(cancellationToken);
            }
            if (devicePath == "qa-preset")
            {
                // A valid working-copy GUID, but no match in the five stored presets.
                switch (response[7], response[8])
                {
                    case (5, 0x81): new byte[] { 6, 1, 2, 3, 4, 5, 6 }.CopyTo(response, 9); break;
                    case (5, 0x88): response[14] = response[9]; break;
                    case (5, 0x84): response[9] = 1; PresetFallbacks++; break;
                    default: throw new InvalidOperationException("Unexpected key access on an unconfirmed preset.");
                }
            }
            else switch (response[7], response[8])
            {
                case (0x02, 0x84): response[9] = 1; response[10] = 2; break;
                case (0x02, 0x0C):
                    Mappings[response[11]] = (response[12], response.AsSpan(14, response[13]).ToArray());
                    Writes++;
                    break;
                case (0x02, 0x8C):
                    if (FailMappingRead) throw new IOException("QA mapping read unavailable");
                    var assignment = Mappings[response[11]];
                    response[12] = assignment.Function;
                    response[13] = (byte)assignment.Data.Length;
                    assignment.Data.CopyTo(response, 14);
                    break;
                case (0x00, 0xC0): response[10] = _rate; break;
                case (0x00, 0x40): _rate = response[10]; Writes++; break;
                case (0x07, 0x83): response[9] = (byte)(_idle >> 8); response[10] = (byte)_idle; break;
                case (0x07, 0x03): _idle = (response[9] << 8) | response[10]; Writes++; break;
                case (0x07, 0x81): response[9] = _threshold; break;
                case (0x07, 0x01): _threshold = response[9]; Writes++; break;
                default: throw new InvalidOperationException($"Unexpected QA command {response[7]:X2}:{response[8]:X2}");
            }
            response[1] = 0x02;
            response[89] = RazerFeatureReport.CalculateCrc(response);
            return response;
        }
    }
}
#endif
