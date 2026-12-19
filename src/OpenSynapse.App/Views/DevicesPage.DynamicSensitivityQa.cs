#if DEBUG
using System.Buffers.Binary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    internal static async Task<FrameworkElement> CreateDynamicSensitivityQaAsync()
    {
        var fixture = new DynamicSensitivityQaFixture();
        await fixture.OpenAsync();
        var page = new DevicesPage();
        var card = page.RazerHidDevicePanel.Children.OfType<Border>()
            .Single(border => ReferenceEquals(border.Child, page.HidDynamicSensitivityAutoApply));
        page.RazerHidDevicePanel.Children.Remove(card);
        var group = new StackPanel { Name = page.HidDynamicSensitivityAutoApply.Name, Spacing = 12 };
        foreach (var child in page.HidDynamicSensitivityAutoApply.Children.ToArray()[..^1])
        {
            page.HidDynamicSensitivityAutoApply.Children.Remove(child);
            group.Children.Add(child);
        }
        card.Child = group;
        card.DataContext = fixture.Vm;
        SettingAutoApply.Attach(group, new SettingApplyQueue(), () => fixture.Vm.KeyboardAutoApplyContext,
            () => fixture.Vm.PrepareDynamicSensitivityAutoApply(default));
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 16 };
        root.Children.Add(new TextBlock { Text = "Viper V3 Pro / V4 Pro · DPI", FontSize = 24 });
        root.Children.Add(card);
        var status = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "QaDynamicResult");
        root.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        root.Children.Add(buttons);
        AddButton("QaDynamicRead", "检查状态", () =>
        {
            Check(fixture.Vm.DynamicSensitivityEnabled == fixture.Transport.Enabled, "UI must match the hardware state");
            status.Text = $"STATE enabled={fixture.Transport.Enabled} mode={fixture.Transport.Mode} writes={fixture.Transport.Writes}";
            return Task.CompletedTask;
        });
        AddButton("QaDynamicReopen", "重新打开", async () =>
        {
            await fixture.ReloadAsync();
            card.DataContext = fixture.Vm;
            status.Text = "REOPENED";
        });
        AddButton("QaDynamicFail", "模拟写入失败", () =>
        {
            fixture.Transport.IgnoreNextWrite = true;
            status.Text = "FAILURE ARMED";
            return Task.CompletedTask;
        });
        AddButton("QaDynamicRegression", "运行回归", async () =>
        {
            await VerifyDynamicSensitivityAsync();
            status.Text = "PASS: off readback, presets, persistence, profile isolation, rollback, retry, unknown state";
        });
        Localized.RefreshTree(root);
        return root;

        void AddButton(string id, string label, Func<Task> action)
        {
            var button = new Button { Content = label, Style = (Style)Application.Current.Resources["SecondaryButtonStyle"] };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try { await action(); }
                catch (Exception error) { status.Text = "FAIL " + error; }
                finally { button.IsEnabled = true; }
            };
            buttons.Children.Add(button);
        }
    }

    private static async Task VerifyDynamicSensitivityAsync()
    {
        var fixture = new DynamicSensitivityQaFixture();
        await fixture.OpenAsync();
        Check(fixture.Transport.Writes == 0 && fixture.Vm.PrepareDynamicSensitivityAutoApply(default) is null,
            "reading must not write");
        fixture.Vm.DynamicSensitivityEnabled = false;
        await ApplyAsync();
        Check(!fixture.Transport.Enabled && fixture.Transport.ModeWrites == 0 && !fixture.Saved.Enabled,
            "off must write the real state without changing the curve");
        fixture.Vm.SelectedDynamicSensitivityModeIndex = 0;
        await ApplyAsync();
        await fixture.ReloadAsync();
        Check(!fixture.Vm.DynamicSensitivityEnabled && fixture.Vm.SelectedDynamicSensitivityModeIndex == 0 &&
            fixture.Transport.Mode == 2, "off preserves next curve choice separately from hardware");
        fixture.Vm.DynamicSensitivityEnabled = true;
        await ApplyAsync();
        Check(fixture.Transport.Enabled && fixture.Transport.Mode == 0, "Classic is an enabled curve, not off");
        foreach (var mode in new[] { 1, 2, 0 })
        {
            fixture.Vm.SelectedDynamicSensitivityModeIndex = mode;
            await ApplyAsync();
            Check(fixture.Transport.Mode == mode && fixture.Saved.Mode == mode, "preset applies and saves");
        }
        fixture.Vm.SelectedDynamicSensitivityModeIndex = RazerDynamicSensitivityProtocol.CustomMode;
        Check(fixture.Vm.DynamicSensitivityCurvePoints is { Count: RazerDynamicSensitivityProtocol.CustomCurvePointCount } &&
            fixture.Vm.DynamicSensitivityCurvePoints.All(point => point == RazerDynamicSensitivityProtocol.CurveNeutralRatio),
            "custom starts from a neutral curve when the device has none");
        await ApplyAsync();
        Check(fixture.Transport.Mode == RazerDynamicSensitivityProtocol.CustomMode && fixture.Transport.Enabled,
            "custom mode applies from a built-in curve");
        fixture.Transport.IgnoreNextWrite = true;
        fixture.Vm.DynamicSensitivityEnabled = false;
        var retry = fixture.Vm.PrepareDynamicSensitivityAutoApply(default)!;
        Check(await retry() is not null && fixture.Vm.DynamicSensitivityEnabled && fixture.Transport.Enabled &&
            fixture.Saved.Enabled, "ignored disable must fail and restore confirmed UI");
        Check(await retry() is null && !fixture.Transport.Enabled, "retry reuses requested off value");
        fixture.FailSave = true;
        fixture.Vm.DynamicSensitivityEnabled = true;
        Check(await fixture.Vm.PrepareDynamicSensitivityAutoApply(default)!() is not null &&
            !fixture.Transport.Enabled && !fixture.Vm.DynamicSensitivityEnabled && !fixture.Saved.Enabled,
            "save failure rolls back device and UI");
        fixture.FailSave = false;
        fixture.Vm.DynamicSensitivityEnabled = true;
        var queued = fixture.Vm.PrepareDynamicSensitivityAutoApply(default)!;
        var writes = fixture.Transport.Writes;
        fixture.Document = ProfileDocument.CreateDefault();
        Check(await queued() is not null && fixture.Transport.Writes == writes, "queued edits must not cross profile documents");
        await fixture.OpenAsync();
        fixture.Transport.FailReads = true;
        await fixture.Vm.ReloadDynamicSensitivityAsync();
        Check(!fixture.Vm.CanEditDynamicSensitivity && fixture.Vm.DynamicSensitivityUnavailableVisibility == Visibility.Visible,
            "failed read must be unknown, not off");
        fixture.Transport.FailReads = false;
        await fixture.Vm.ReloadDynamicSensitivityAsync();
        Check(fixture.Vm.CanEditDynamicSensitivity, "reading recovers transient failure");
        await fixture.Vm.DisposeAsync();

        fixture = new DynamicSensitivityQaFixture();
        fixture.Transport.Mode = 3;
        await fixture.OpenAsync();
        Check(fixture.Vm.DynamicSensitivityModeOptions.Count == 4, "existing custom curve can be selected");
        fixture.Vm.DynamicSensitivityEnabled = false;
        await ApplyAsync();
        Check(fixture.Saved.CustomCurve!.SequenceEqual(
            RazerDynamicSensitivityProtocol.FromSensorAccelerations(fixture.Transport.Curve)!),
            "disable retains all 250 custom points");
        fixture.Vm.SelectedDynamicSensitivityModeIndex = 0;
        await ApplyAsync();
        fixture.Vm.DynamicSensitivityEnabled = true;
        await ApplyAsync();
        fixture.Vm.SelectedDynamicSensitivityModeIndex = 3;
        await ApplyAsync();
        await fixture.ReloadAsync();
        Check(fixture.Vm.SelectedDynamicSensitivityModeIndex == 3 && fixture.Transport.Enabled &&
            fixture.Saved.CustomCurve!.SequenceEqual(
                RazerDynamicSensitivityProtocol.FromSensorAccelerations(fixture.Transport.Curve)!),
            "custom survives preset switch and reopening");
        fixture.Saved.CustomCurve = Enumerable.Repeat(1.5f, 250).ToList();
        fixture.Transport.FailCurveReads = true;
        await fixture.Vm.ReloadDynamicSensitivityAsync();
        Check(fixture.Vm.CanToggleDynamicSensitivity && fixture.Vm.DynamicSensitivityHint ==
            AppStrings.Text("DynamicSensitivityCustomUnavailable"), "unreadable custom must not use a stale saved curve");
        fixture.FailSave = true;
        fixture.Vm.DynamicSensitivityEnabled = false;
        Check(await fixture.Vm.PrepareDynamicSensitivityAutoApply(default)!() is not null &&
            fixture.Transport.Enabled && fixture.Vm.DynamicSensitivityEnabled && fixture.Transport.Mode == 3,
            "failed save after disable restores unreadable retained custom");
        fixture.Vm.SelectedDynamicSensitivityModeIndex = 0;
        Check(await fixture.Vm.PrepareDynamicSensitivityAutoApply(default)!() is not null &&
            fixture.Transport.Enabled && fixture.Transport.Mode == 3 && fixture.Vm.SelectedDynamicSensitivityModeIndex == 3,
            "failed preset save restores unreadable retained custom");
        fixture.FailSave = false;
        fixture.Vm.DynamicSensitivityEnabled = false;
        await ApplyAsync();
        Check(!fixture.Transport.Enabled && !fixture.Vm.CanToggleDynamicSensitivity,
            "unreadable custom can be disabled but cannot be silently enabled");
        fixture.Vm.SelectedDynamicSensitivityModeIndex = 0;
        await ApplyAsync();
        fixture.Vm.DynamicSensitivityEnabled = true;
        await ApplyAsync();
        Check(fixture.Transport.Mode == 0 && fixture.Transport.Enabled, "built-in curve remains available");
        await fixture.Vm.DisposeAsync();

        // A disabled mouse can retain an unusable custom table from beta19 while
        // the saved profile points at Classic. Choosing Custom must reset to a
        // neutral curve instead of bouncing back to the previously selected preset.
        fixture = new DynamicSensitivityQaFixture();
        fixture.Transport.Enabled = false;
        fixture.Transport.Mode = 0;
        await fixture.OpenAsync();
        fixture.Vm.SelectedDynamicSensitivityModeIndex = 1;
        await ApplyAsync();
        fixture.Vm.SelectedDynamicSensitivityModeIndex = 0;
        await ApplyAsync();
        fixture.Transport.Mode = RazerDynamicSensitivityProtocol.CustomMode;
        Array.Fill(fixture.Transport.Curve, 1f);
        await fixture.Vm.ReloadDynamicSensitivityAsync();
        Check(!fixture.Vm.DynamicSensitivityEnabled && fixture.Vm.SelectedDynamicSensitivityModeIndex == 0,
            "disabled legacy custom falls back to the saved built-in preset");
        fixture.Vm.SelectedDynamicSensitivityModeIndex = RazerDynamicSensitivityProtocol.CustomMode;
        Check(fixture.Vm.SelectedDynamicSensitivityModeIndex == RazerDynamicSensitivityProtocol.CustomMode &&
            fixture.Vm.DynamicSensitivityCurvePoints is { Count: RazerDynamicSensitivityProtocol.CustomCurvePointCount } neutral &&
            neutral.All(point => point == RazerDynamicSensitivityProtocol.CurveNeutralRatio) &&
            fixture.Vm.CanToggleDynamicSensitivity,
            "disabled legacy custom can be reselected from the saved preset");
        fixture.Vm.DynamicSensitivityEnabled = true;
        await ApplyAsync();
        Check(fixture.Transport.Enabled && fixture.Transport.Mode == RazerDynamicSensitivityProtocol.CustomMode &&
            fixture.Transport.Curve[^1] == RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum,
            "enabling the reselected custom mode rewrites a valid output table");
        await fixture.Vm.DisposeAsync();

        async Task ApplyAsync() => Check(await fixture.Vm.PrepareDynamicSensitivityAutoApply(default)!() is null, "dynamic apply");
    }

    private sealed class DynamicSensitivityQaFixture
    {
        internal readonly DynamicSensitivityQaTransport Transport = new();
        private readonly ProfileStore _store = new(AppDataPaths.Combine($"dynamic-qa-{Guid.NewGuid():N}.json"));
        internal ProfileDocument Document = ProfileDocument.CreateDefault();
        internal RazerHidDeviceViewModel Vm = null!;
        internal bool FailSave;
        internal MouseDynamicSensitivityProfile Saved => Document.Profiles[Document.ActiveProfileName].Devices.Values.Single().Viper.DynamicSensitivity!;

        internal async Task OpenAsync()
        {
            if (Vm is not null) await Vm.DisposeAsync();
            var connection = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00C0)!,
                "qa-only", "dynamic-qa", RazerHidEndpointState.Resolved,
                new HashSet<RazerHidBackendCapability> { RazerHidBackendCapability.DynamicSensitivityRead,
                    RazerHidBackendCapability.DynamicSensitivityWrite },
                new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
            Vm = new RazerHidDeviceViewModel(new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, Transport), connection,
                getActiveProfile: () => Document.Profiles[Document.ActiveProfileName], getProfileDocument: () => Document,
                saveProfileAsync: async token =>
                {
                    if (FailSave) return false;
                    await _store.SaveAsync(Document, token);
                    return true;
                });
            await Vm.LoadBasicStateAsync();
            Check(Vm.CanEditDynamicSensitivity, "dynamic controls unavailable: " + Vm.ErrorText);
        }

        internal async Task ReloadAsync()
        {
            Document = await _store.LoadAsync();
            await OpenAsync();
        }
    }

    private sealed class DynamicSensitivityQaTransport : IRazerFeatureTransport
    {
        internal bool Enabled = true, IgnoreNextWrite, FailReads, FailCurveReads;
        internal byte Mode = 2;
        internal int Writes, ModeWrites;
        internal readonly float[] Curve = Enumerable.Range(0, 250).Select(index => 70f * index / 249f).ToArray();

        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize, byte commandClass,
            byte commandId, ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false) => throw new InvalidOperationException("QA cannot access hardware.");

        public Task<byte[]> QueryPreparedAsync(string devicePath, ReadOnlyMemory<byte> request, TimeSpan deviceWait,
            CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false)
        {
            var response = request.ToArray();
            var args = response.AsSpan(RazerFeatureReport.ArgumentsOffset);
            if (response[7] != 0x0B) throw new InvalidOperationException("Unexpected QA command class.");
            if (response[8] >= 0x80 && FailReads) throw new RazerDeviceTimeoutException("QA read timeout", retryableBusy: false);
            switch (response[8])
            {
                case 0x90: args[1] = Enabled ? (byte)1 : (byte)0; break;
                case 0x91: args[1] = Mode; break;
                case 0x10:
                    Writes++;
                    if (!IgnoreNextWrite) Enabled = args[1] == 1;
                    IgnoreNextWrite = false;
                    break;
                case 0x11: Writes++; ModeWrites++; Mode = args[1]; break;
                case 0x93:
                    if (FailCurveReads) throw new RazerDeviceTimeoutException("QA custom curve timeout", retryableBusy: false);
                    for (var index = 0; index < args[4]; index++)
                        BinaryPrimitives.WriteSingleLittleEndian(args.Slice(5 + index * 4, 4), Curve[args[3] + index]);
                    break;
                case 0x13:
                    Writes++;
                    for (var index = 0; index < args[4]; index++)
                        Curve[args[3] + index] = BinaryPrimitives.ReadSingleLittleEndian(args.Slice(5 + index * 4, 4));
                    break;
                default: throw new InvalidOperationException($"Unexpected QA command {response[8]:X2}");
            }
            response[1] = 0x02;
            response[89] = RazerFeatureReport.CalculateCrc(response);
            return Task.FromResult(response);
        }
    }
}
#endif
