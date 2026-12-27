#if DEBUG
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task CheckHeadsetProfileSwitchQaAsync()
    {
        var foreground = new HeadsetProfileQaForeground();
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, new ProfileSwitchQaTransport());
        await using var main = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(),
            activeApplicationProvider: foreground, razerHidDeviceService: service, liteMode: true);
        var document = ProfileDocument.CreateDefault();
        ProfileCatalog.Rename(document, document.ActiveProfileName, "Daily");
        ProfileCatalog.Create(document, "Game");
        document.Profiles["Daily"].Global.Headset.ThxNormalizationEnabled = false;
        document.Profiles["Daily"].Global.Headset.ThxNormalizationLevel = 30;
        document.Profiles["Game"].Global.Headset.ThxNormalizationEnabled = true;
        document.Profiles["Game"].Global.Headset.ThxNormalizationLevel = 65;
        ProfileCatalog.Select(document, "Daily");
        Set(main, "_profile", document);
        var connection = new RazerHeadsetAudioConnection("qa-kraken-v3", 0x0549, "Razer Kraken V3", 91);
        var saves = 0;
        var headset = new RazerHeadsetAudioViewModel(connection, getActiveProfile: () => document,
            saveProfileAsync: _ => { saves++; return Task.FromResult(true); })
        { ProfileNameOverride = () => main.Accessories.HeadsetRuleProfileName?.Invoke(connection) };
        var readback = typeof(RazerHeadsetAudioViewModel).GetMethod("ApplyThxStatus", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var controller = new HeadsetProfileQaController(status => readback.Invoke(headset, [status]));
        Set(headset, "_profileApplier", controller);
        var sessions = (ConcurrentDictionary<string, HeadsetAudioSession>)typeof(UsbAccessoriesWorkspace)
            .GetField("_headsetSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main.Accessories)!;
        sessions[connection.DevicePath] = new HeadsetAudioSession(headset);
        Set(main.Accessories, "_headsetConnections", new[] { connection });
        var coordinator = new DeviceApplicationSwitchCoordinator();
        var game = Path.GetFullPath("C:/Games/kraken-profile-qa.exe");
        main.Refresh.ConfigureDeviceApplicationSwitch(coordinator, () => new(1, true,
            [new("qa-headset", "Game", game, true) { ApplyLighting = false }]), () => { });
        var saved = JsonSerializer.Serialize(document.Profiles);

        await Switch(game, true);
        Require(main.Refresh.ResolveRuleTargetInstanceIds().Contains(connection.DevicePath),
            "The ordinary accessory pass can overwrite the headset game profile.");
        Require(headset.ThxNormalizationEnabled && headset.ThxNormalizationLevel == 65,
            "Game normalization readback did not reach the controls.");
        var writes = controller.Writes.Count;
        await Switch(game, true);
        Require(controller.Writes.Count == writes, "An unchanged rule wrote again.");
        await main.Accessories.ApplyHeadsetProfileAsync(connection, PowerSourceKind.Unknown, default);
        Require(controller.Writes.Count == writes && controller.Current.Enabled,
            "Opening or refreshing the headset page replayed the base profile.");

        var queuedEdit = headset.PrepareAutoApplyProfileCheck(() => throw new InvalidOperationException("A stale game edit ran after returning to Daily."))!;
        controller.Reject = true;
        await Switch("C:/desktop.exe", false);
        Require(coordinator.States.Values.Single().Status == DeviceApplicationSwitchStatus.ApplyFailed &&
            controller.Current.Enabled, "A rejected restore was reported as successful.");
        controller.Reject = false;
        await Switch("C:/desktop.exe", false);
        Require(!controller.Current.Enabled && !headset.ThxNormalizationEnabled && headset.ThxNormalizationLevel == 30,
            "Returning to desktop failed to restore the saved off state and its controls.");
        Require(await queuedEdit(default) is not null, "A stale queued edit was accepted.");
        Require(!main.Refresh.ResolveRuleTargetInstanceIds().Contains(connection.DevicePath),
            "The restored headset is still excluded from ordinary replay.");
        Require(saved == JsonSerializer.Serialize(document.Profiles) && saves == 0 && document.ActiveProfileName == "Daily",
            "Automatic switching changed persisted profiles or the base selection.");

        var binding = new DeviceBindingKey(0x1532, connection.ProductId, connection.DevicePath);
        Require(main.Refresh.GetDeviceProfileName(binding) == "Daily", "Restored editor belongs to Game.");
        await Switch(game, true);
        var settings = (HeadsetProfileSettings)typeof(RazerHeadsetAudioViewModel)
            .GetMethod("ResolveHeadsetProfileSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(headset, null)!;
        Require(ReferenceEquals(settings, document.Profiles["Game"].Devices["1532:0549"].Headset) &&
            !document.Profiles["Daily"].Devices.ContainsKey("1532:0549"),
            "An edit during the game targets the Daily profile.");
        coordinator.MarkManualOverride(binding);
        Require(main.Refresh.GetDeviceProfileName(binding) == "Daily", "Manual selection still edits Game.");

        var thx = new BlackSharkEqQaThx();
        thx.State = thx.State with { SpatialEnabled = false };
        headset.ThxBands[0].Level = 3;
        headset.AcceptSpatialReadback(thx.State);
        Require(!headset.ThxSpatialEnabled && headset.PrepareAutoApply(HeadsetAudioSetting.ThxSpatial) is null,
            "A spatial-only change was missed or scheduled a write back.");
        var live = await thx.ReadAsync(ThxAudioEndpoint.Headphones);
        var recovered = await HeadsetAudioProfileApplier.RecoverSpatialAsync(live, true,
            (enabled, _) => { thx.Writes.Add($"firmware:{enabled}"); return Task.CompletedTask; },
            (enabled, token) => thx.SetSpatialAsync(ThxAudioEndpoint.Headphones, enabled, token), null, default);
        headset.AcceptSpatialReadback(recovered.State!);
        Require(thx.Writes.SequenceEqual(["firmware:False", "spatial"]) && headset.ThxSpatialEnabled &&
            headset.ThxBands[0].Level == 3 && saves == 0, "THX recovery changed drafts or used the wrong EQ route.");
        headset.ThxSpatialEnabled = false;
        headset.AcceptSpatialReadback(thx.State);
        Require(!headset.ThxSpatialEnabled && headset.PrepareAutoApply(HeadsetAudioSetting.ThxSpatial) is not null,
            "A live read replaced a pending spatial edit.");

        async Task Switch(string executable, bool expectedOn)
        {
            foreground.ExecutablePath = executable;
            await main.Refresh.SwitchDeviceProfilesAsync(executable, default);
            if (!controller.Reject) Require(controller.Current.Enabled == expectedOn, "Wrong normalization state after switch.");
        }
        static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    private sealed class HeadsetProfileQaForeground : IActiveApplicationProvider
    {
        public string? ExecutablePath { get; set; }
    }

    private sealed class HeadsetProfileQaController(Action<ThxAudioStatus> readback) : IDeviceProfileApplier, IThxAudioController
    {
        internal ThxAudioEnhancement Current = new(false, 30);
        internal bool Reject;
        internal List<bool> Writes { get; } = [];
        public IReadOnlyCollection<DeviceCategory> Categories => [DeviceCategory.Headset];
        public bool CanInstallComponents => false;
        private ThxAudioStatus Status() => new(ThxAudioAvailability.Available, null,
            new(ThxAudioEndpoint.Headphones, true, true, "Game", [new("Game", "Game")],
                Enumerable.Range(0, 10).Select(i => new ThxAudioBand(i + 1, 0)).ToArray(),
                new Dictionary<string, IReadOnlyList<double>>(), Current, new(false, 0), true,
                BassBoost: new(false, 0)));
        public async Task<ProfileDeviceApplyResult> ApplyAsync(DeviceProfileApplyContext context, CancellationToken token)
        {
            var results = new List<ProfileSettingApplyResult>();
            await HeadsetAudioProfileApplier.ApplyThxEnhancementAsync(this, Current, "headset.thx.normalization",
                ThxAudioEnhancementKind.SoundNormalization, context.Profile.Headset.ThxNormalizationEnabled,
                context.Profile.Headset.ThxNormalizationLevel, results, token);
            readback(Status());
            return new(context.Device.Id, results.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
                ? ProfileDeviceApplyStatus.Failed : results.Any(item => item.Status == ProfileSettingApplyStatus.Applied)
                    ? ProfileDeviceApplyStatus.Applied : ProfileDeviceApplyStatus.Skipped, results);
        }
        public Task<ThxAudioStatus> SetEnhancementAsync(ThxAudioEndpoint endpoint, ThxAudioEnhancementKind kind,
            bool enabled, int? levelPercent, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Reject) return Task.FromResult(new ThxAudioStatus(ThxAudioAvailability.OperationRejected, "qa rejected", null));
            Current = new(enabled, levelPercent!.Value);
            Writes.Add(enabled);
            return Task.FromResult(Status());
        }
        public Task<ThxAudioStatus> ReadAsync(ThxAudioEndpoint endpoint, CancellationToken token) => throw new NotSupportedException();
        public Task<ThxAudioStatus> SetSpatialAsync(ThxAudioEndpoint endpoint, bool enabled, CancellationToken token) => throw new NotSupportedException();
        public Task<ThxAudioStatus> SetEqualizerAsync(ThxAudioEndpoint endpoint, bool enabled, CancellationToken token) => throw new NotSupportedException();
        public Task<ThxAudioStatus> SelectPresetAsync(ThxAudioEndpoint endpoint, string id, IReadOnlyList<double> gains, CancellationToken token) => throw new NotSupportedException();
        public Task<ThxAudioStatus> InstallNativeComponentAsync(ThxAudioEndpoint endpoint, CancellationToken token) => throw new NotSupportedException();
        public Task<ThxAudioStatus> InstallComponentsAsync(ThxAudioEndpoint endpoint, CancellationToken token) => throw new NotSupportedException();
    }
}
#endif
