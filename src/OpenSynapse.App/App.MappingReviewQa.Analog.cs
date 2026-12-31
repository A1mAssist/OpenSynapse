#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task<string> VerifyPresetRecoveryAsync()
    {
        await CheckProfileMappingSwitchQaAsync(applicationRule: false, unknownPreset: true);
        const ushort pid = 0x02A7;
        var transport = new MappingReviewQaTransport([31]) { Slot = 0 };
        IRazerMappingActionCatalog catalog = new RazerKeyboardMappingActionCatalog(pid);
        var saved = false;
        var fail = false;
        var mapping = new RazerHidMappingViewModel(transport, true, productId: pid,
            deviceKind: RazerMappingDeviceKind.Keyboard, actionCatalog: catalog,
            mappingProfileSaver: (_, _) =>
            {
                if (fail) { transport.Slot = 3; throw new IOException("Simulated slot change during save."); }
                saved = true;
                return Task.CompletedTask;
            });
        async Task EditAsync(byte key)
        {
            await mapping.ReadAsync(force: true);
            var row = mapping.Rows.Single(r => r.ButtonId == 31);
            row.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
            row.OptionIndex = catalog.Decode(RazerHidMappingFunctions.KeyCode, [0, key])!.OptionIndex;
        }
        await EditAsync(5);
        await mapping.ApplyAsync();
        if (mapping.ErrorText != AppStrings.Text("RazerMappingOnboardProfileUnconfirmed") || transport.Writes != 0)
            throw new InvalidOperationException("Unknown preset allowed an edit or lacked recovery instructions. " + mapping.ErrorText);
        transport.Slot = 2;
        await EditAsync(5);
        await mapping.ApplyAsync();
        if (!saved || mapping.HasError || transport.Writes == 0) throw new InvalidOperationException("Preset save: " + mapping.ErrorText);
        await EditAsync(6);
        var before = transport.Writes;
        transport.Slot = 3;
        await mapping.ApplyAsync();
        if (!mapping.HasError || transport.Writes != before) throw new InvalidOperationException("Stale preset edit accepted.");
        transport.Slot = 2;
        await EditAsync(6);
        fail = true;
        var wrongSlot = false;
        transport.BeforeWrite = (_, _) => { wrongSlot |= transport.Slot != 2; return Task.CompletedTask; };
        await mapping.ApplyAsync();
        if (!mapping.HasError || transport.Slot != 3 || wrongSlot) throw new InvalidOperationException("Rollback crossed presets.");
        return "PASS 02A7 mouse profile switching, unsafe switch rejection, explicit selection, stale editor and rollback isolation";
    }

    private bool LaunchAnalogHostQa(string output)
    {
        const ushort pid = RazerAnalogHostOptions.ProductId;
        var transport = new MappingReviewQaTransport([], analog: true) { Slot = 2 };
        var profile = new KeyboardProfileSettings { MappingOnboardProfileId = 2 };
        var fail = false;
        var mapping = new RazerHidMappingViewModel(transport, true, productId: pid,
            deviceKind: RazerMappingDeviceKind.Keyboard, actionCatalog: new RazerKeyboardMappingActionCatalog(pid),
            mappingProfileSaver: (rows, _) =>
            {
                if (fail) throw new IOException("Simulated profile save failure.");
                foreach (var mode in rows.Select(row => row.Mode ?? 0).Distinct())
                    profile.ButtonMappings = RazerHidMappingActions.MergeButtonMappings(profile.ButtonMappings, rows, mode, pid);
                return Task.CompletedTask;
            }) { DeviceInstanceId = "qa-0266", AnalogHostProfile = () => profile };

        var editor = new MappingActuationEditor { DataContext = mapping };
        var panel = new StackPanel { Padding = new Thickness(16), Background = (Brush)Resources["CanvasBrush"] };
        panel.Children.Add(editor);
        _mappingReviewQaWindow = new Window { Content = panel };
        var window = _mappingReviewQaWindow.AppWindow;
        window.IsShownInSwitchers = false;
        window.MoveAndResize(new(-20000, -20000, 680, 1120));
        window.Show(false);
        _ = CheckAsync();
        return true;

        async Task CheckAsync()
        {
            void Check(bool passed, string step)
            {
                if (!passed) throw new InvalidOperationException($"{step}: {mapping.ErrorText} {mapping.ReadErrorText}");
            }
            async Task<RazerHidMappingRowViewModel> ReadWAsync()
            {
                await mapping.ReadAsync(force: true);
                Check(mapping.IsLoaded, "read");
                var row = mapping.Rows.Single(item => item.ButtonId == 18);
                Check(row.AnalogHostVisibility == Visibility.Visible && row.CanEditActuation, "host editor");
                return mapping.SelectedRow = row;
            }

            try
            {
                var row = await ReadWAsync();
                var inherited = profile;
                profile = new KeyboardProfileSettings { MappingOnboardProfileId = 2, ButtonMappings = [] };
                mapping.OnMappingSnapshotSaved(inherited, profile, 2);
                row.ActuationMillimeters = 2.0;
                row.RapidTrigger = true;
                row.RapidDownMm = 0.2;
                row.DualStep = true;
                row.SecondPointMm = 3.1;
                row.SecondKeyIndex = row.SecondKeys.ToList().IndexOf("A");
                await mapping.ApplyActuationAsync();
                Check(!mapping.HasError && RazerAnalogHostSessions.IsEnabled(profile), "enable");
                var saved = new RazerAnalogHostOptions(2, 1, 31, 4);
                row = await ReadWAsync();
                Check(row.SavedAnalogHost == saved && row.RapidTrigger && row.DualStep, "reload W");
                await Task.Delay(450);
                panel.UpdateLayout();
                Check(editor.FindName("RapidTriggerSwitch") is ToggleSwitch { IsOn: true } &&
                    editor.FindName("DualStepSwitch") is ToggleSwitch { IsOn: true }, "toggle bindings");
                await CaptureElementAsync(panel, Path.ChangeExtension(output, ".png"), (int)panel.ActualWidth, (int)panel.ActualHeight);

                var held = 0;
                await using (var runtime = new RazerAnalogHostRuntime("qa-0266", profile.ButtonMappings!,
                    new KeypadQaSink(), keys => held = keys.Count))
                {
                    await runtime.ProcessAsync(new byte[] { 7, 18, 110, 0 }, default);
                    Check(held == 1, "first press");
                    await runtime.ProcessAsync(new byte[] { 7, 18, 240, 0 }, default);
                    Check(held == 2, "second press");
                    await runtime.ProcessAsync(new byte[] { 7, 18, 120, 0 }, default);
                    Check(held == 0, "rapid release");
                    await runtime.ProcessAsync(new byte[] { 7, 18, 150, 0 }, default);
                    Check(held == 1, "rapid retrigger");
                    await runtime.ProcessAsync(new byte[] { 7, 0 }, default);
                    Check(held == 0, "empty report");
                    await runtime.ProcessAsync(new byte[] { 7, 59, 220, 18, 240, 0 }, default);
                    Check(held == 1, "Fn must not trigger the normal second stage");
                    await runtime.ProcessAsync(new byte[] { 7, 18, 240, 0 }, default);
                    Check(held == 1, "held key stays on its original layer");
                    await runtime.ProcessAsync(new byte[] { 7, 0 }, default);
                    await runtime.ProcessAsync(new byte[] { 7, 18, 240, 0 }, default);
                    Check(held == 2, "normal layer restored");
                }
                Check(held == 0, "dispose");
                await mapping.ApplyActuationAsync(allKeys: true);
                Check(!mapping.HasError && mapping.Rows.Single(item => item.ButtonId == 31).SavedAnalogHost ==
                    new RazerAnalogHostOptions(2, 1, 0, 0), "apply all must not copy W's second output");

                var original = row.Actuation;
                fail = true;
                row.ActuationMillimeters = 2.5;
                await mapping.ApplyActuationAsync();
                Check(mapping.HasError && (await transport.GetAssignmentAsync(18, 0)).Actuation == original, "rollback");
                fail = false;
                row = await ReadWAsync();
                var writes = transport.Writes;
                transport.Slot = 3;
                row.ActuationMillimeters = 2.4;
                await mapping.ApplyActuationAsync();
                Check(mapping.HasError && writes == transport.Writes, "slot changed");
                transport.Slot = 2;
                row = await ReadWAsync();
                var source = profile;
                profile = new KeyboardProfileSettings();
                row.ActuationMillimeters = 2.3;
                await mapping.ApplyActuationAsync();
                Check(mapping.HasError && writes == transport.Writes && profile.ButtonMappings is null, "profile changed");
                profile = source;
                row = await ReadWAsync();
                row.DualStep = row.RapidTrigger = false;
                await mapping.ApplyActuationAsync();
                await mapping.ApplyActuationAsync(allKeys: true);
                Check(!mapping.HasError && !RazerAnalogHostSessions.IsEnabled(profile), "disable");

                const string path = @"\\?\hid#vid_1532&pid_0266&mi_00#qa#{00000000-0000-0000-0000-000000000000}";
                var marker = new BladeRecoveryMarker(BladeRecoveryProtocol.CurrentMarkerVersion, Environment.ProcessId,
                    path, string.Empty, DateTimeOffset.UtcNow);
                var json = BladeRecoveryProtocol.SerializeMarker(marker);
                Check(BladeRecoveryProtocol.ParseMarker(json) == marker, "recovery");
                try
                {
                    BladeRecoveryProtocol.ParseMarker(json.Replace("0266", "0282"));
                    throw new InvalidOperationException("Filterless recovery accepted a different keyboard.");
                }
                catch (ArgumentException) { }
                await File.WriteAllTextAsync(output, "PASS 0266 editor, RT, second stage, rollback, slot/profile guard, recovery");
            }
            catch (Exception error) { await File.WriteAllTextAsync(output, "FAIL " + error); }
            finally { Exit(); }
        }
    }

    private sealed class MappingReviewQaTransport(IReadOnlyList<byte> reportedIds, bool supportsHyperShift = true, bool analog = false) : IRazerMappingTransport
    {
        private readonly Dictionary<(byte, byte), RazerMappingAssignment> _assignments = [];
        public List<(byte ButtonId, byte Mode)> WrittenButtons { get; } = [];
        public int Writes => WrittenButtons.Count;
        public int Reads { get; private set; }
        public byte? Unreadable { get; set; }
        public Func<byte, CancellationToken, Task>? BeforeWrite { get; set; }
        public byte? Slot { get; set; }
        public bool SupportsMappingProfileSlots => Slot.HasValue;
        public Task<byte?> GetActiveMappingProfileIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Slot);
        public async Task SetActuationAsync(byte button, byte mode, RazerAnalogActuation actuation,
            CancellationToken cancellationToken = default)
        {
            var original = await GetAssignmentAsync(button, mode, cancellationToken);
            WrittenButtons.Add((button, mode));
            _assignments[(button, mode)] = original with { Actuation = actuation };
        }
        public bool SupportsHyperShift => supportsHyperShift;
        public Task<IReadOnlyList<byte>> GetButtonIdsAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(reportedIds);
        }
        public Task<RazerMappingAssignment> GetAssignmentAsync(byte buttonId, byte mode,
            CancellationToken cancellationToken = default) => buttonId == Unreadable
                ? throw new NotSupportedException("Simulated unavailable key.")
                : Task.FromResult(_assignments.GetValueOrDefault((buttonId, mode)) ?? (analog &&
                    RazerHuntsmanV3ProKeys.TryGetHidUsage(buttonId, out var hid)
                        ? new(RazerHidMappingFunctions.KeyCode, [0, hid]) { Actuation = new RazerAnalogActuation(106, 99) }
                        : new(RazerHidMappingFunctions.KeyCode, [0, 4])));
        public async Task SetAssignmentAsync(byte buttonId, byte mode, byte functionId, IReadOnlyList<byte> data,
            CancellationToken cancellationToken = default)
        {
            if (BeforeWrite is not null) await BeforeWrite(buttonId, cancellationToken);
            WrittenButtons.Add((buttonId, mode));
            _assignments[(buttonId, mode)] = new(functionId, data.ToArray());
        }
    }
}
#endif
