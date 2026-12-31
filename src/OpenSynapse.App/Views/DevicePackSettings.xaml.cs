using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.DevicePacks;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views;

public sealed partial class DevicePackSettings : UserControl
{
    private DevicePackWorkspace _workspace = null!;
    private Action<object>? _initializePicker;
    private string? _fileName;
    internal DevicePack? Preview { get; private set; }
    private DevicePack? Displayed => Author.IsOpen ? Author.Verified : Preview;

    public DevicePackSettings() => InitializeComponent();

    internal void Initialize(DevicePackWorkspace workspace, Action<object>? initializePicker = null)
    {
        _workspace = workspace;
        if (!workspace.Available) { Visibility = Visibility.Collapsed; return; }
        _initializePicker = initializePicker;
        Loaded += (_, _) =>
        {
            _workspace.Changed += Refresh;
            Refresh();
        };
        Unloaded += (_, _) => _workspace.Changed -= Refresh;
        Refresh();
    }

    internal void Refresh()
    {
        if (Progress.Visibility == Visibility.Visible) return;
        var rows = _workspace.Installed.Select(item => new DevicePackRow(_workspace, item.Pack, item)).ToArray();
        LoadWarning.IsOpen = _workspace.LastLoadFailures != 0;
        if (LoadWarning.IsOpen) LoadWarning.Message = AppStrings.FormatText("PackLoadFailures", _workspace.LastLoadFailures);
        ImportCard.Visibility = PreviewActions.Visibility = Author.IsOpen ? Visibility.Collapsed : Visibility.Visible;
        AuthorButton.Visibility = (Preview is not null && !_workspace.IsRevoked(Preview)) || rows.Any(row => !row.Revoked)
            ? Visibility.Visible : Visibility.Collapsed;
        Packs.Visibility = InstalledTitle.Visibility = rows.Length == 0 || Author.IsOpen ? Visibility.Collapsed : Visibility.Visible;
        Packs.ItemsSource = rows;
        Packs.IsEnabled = Preview is null && !Author.IsOpen;
        CatalogCard.Visibility = Packs.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (Displayed is not { } pack)
        {
            PreviewCard.Visibility = Visibility.Collapsed;
            Details.Content = null;
            LayoutPreview.DataContext = null;
            SampleList.ItemsSource = null;
            VectorStatus.Visibility = SampleList.Visibility = Visibility.Collapsed;
            return;
        }

        var row = new DevicePackRow(_workspace, pack);
        var old = rows.FirstOrDefault(item => item.Pack.Id == pack.Id);
        PreviewFile.Text = AppStrings.FormatText("PackPreview", Author.IsOpen ? AppStrings.Text("PackAuthorTitle") : _fileName);
        PreviewTitle.Text = row.Title;
        Details.Content = row;
        VectorStatus.Text = AppStrings.FormatText("PackVectors", pack.Fixtures.Count);
        VectorStatus.Visibility = pack.Fixtures.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        PackFixture[] samples = Author.Sample is { } example ? [example] : pack.Fixtures.Where(test => test.HasReading).ToArray();
        if (Author.Sample is not null) VectorStatus.Visibility = Visibility.Visible;
        if (SampleList.ItemsSource is not PackFixture[] oldSamples || !oldSamples.SequenceEqual(samples) ||
            Replay.Content is PackMousePanel { DataContext: PackMouseViewModel previous } && !ReferenceEquals(previous.Editor.Pack, pack))
        {
            SampleList.ItemsSource = samples;
            SampleList.SelectedIndex = samples.Length == 0 ? -1 : 0;
        }
        SampleList.Visibility = samples.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LayoutPreview.DataContext = samples.Length == 0 ? pack : null;
        Changes.Text = old is null ? string.Empty : row.Compare(old);
        Changes.Visibility = old is null ? Visibility.Collapsed : Visibility.Visible;
        InstallButton.Content = AppStrings.Text(old is null ? "PackInstall" : "PackUpdate");
        InstallButton.IsEnabled = !Author.IsOpen && !row.Revoked && (old is null || pack.Version > old.Pack.Version);
        PreviewCard.Visibility = Visibility.Visible;
    }

    private async void ImportClick(object sender, RoutedEventArgs e) => await PreviewAsync();

    private void AuthorClick(object sender, RoutedEventArgs e) =>
        Author.Open(_workspace, Preview, (DataContext as MainViewModel)?.PackMice.Rows ?? [], _initializePicker, Refresh);

    private void SampleSelected(object sender, SelectionChangedEventArgs args)
    {
        if (Replay.Content is PackMousePanel { DataContext: PackMouseViewModel old })
        {
            old.Dispose();
            ((PackMouseEditor)old.Editor).Dispose();
        }
        Replay.Content = SampleList.SelectedItem switch
        {
            PackFixture { Keyboard: { } keys } => new TextBlock
            {
                DataContext = keys, Text = KeyboardReading(keys), TextWrapping = TextWrapping.Wrap,
                FontSize = 18, IsTextSelectionEnabled = true,
            },
            PackFixture { State: { } sample } when Displayed is { } pack => new PackMousePanel { DataContext = PackPreview.Create(pack, sample) },
            _ => null,
        };
    }

    private static string KeyboardReading(PackKeyboardState keys)
    {
        var fields = new List<string> { AppStrings.Text("Text_7D4E2D8B") };
        if (keys.Profile is { } slot) fields.Add($"{AppStrings.Text("ProfileSummary_Item_OnboardProfile")}  {slot}");
        if (keys.Percent is { } percent) fields.Add($"{AppStrings.Text("RazerHidBatteryLabel")}  {percent}%");
        if (keys.Charging == true) fields.Add(AppStrings.Text("Text_8FF04F66"));
        if (keys.Keys is { } cells)
        {
            if (keys.Version is { } version) fields.Add($"v{version}");
            fields.Add($"{AppStrings.Text("Loc_38C9EAF77D")}  {keys.Layers}");
            return string.Join("   ·   ", fields) + "\n" + string.Join("    ", cells.Select(key =>
                $"L{key.Layer} [{key.Row},{key.Column}] → 0x{key.Code:X4}"));
        }
        return string.Join("   ·   ", fields);
    }

    private async void UpdateClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DevicePackRow row })
            await PreviewAsync(expectedId: row.Pack.Id);
    }

    internal Task PreviewAsync(string? path = null, string? expectedId = null) => RunAsync(async () =>
    {
        if (!_workspace.Available) return;
        if (path is null)
        {
            if (_initializePicker is null) return;
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
            picker.FileTypeFilter.Add(".osdevice");
            _initializePicker(picker);
            if (await picker.PickSingleFileAsync() is not { } file) return;
            path = file.Path;
        }

        Preview = null;
        var pack = await Task.Run(() => DevicePackArchive.Read(path));
        if (expectedId is not null && pack.Id != expectedId)
        {
            ShowError(AppStrings.FormatText("PackWrongId", expectedId));
            return;
        }
        _fileName = Path.GetFileName(path);
        Preview = pack;
    }, expectedId);

    private async void InstallClick(object sender, RoutedEventArgs e) => await InstallPreviewAsync();

    internal async Task InstallPreviewAsync()
    {
        if (Author.IsOpen || Preview is not { } pack || !InstallButton.IsEnabled) return;
        await RunAsync(async () =>
        {
            await _workspace.InstallAsync(pack);
            Preview = null;
        }, pack.Id);
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        Preview = null;
        ErrorBar.IsOpen = false;
        Refresh();
        ImportButton.Focus(FocusState.Programmatic);
    }

    private async void EnabledToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { IsLoaded: true, IsEnabled: true, DataContext: DevicePackRow row } toggle ||
            !row.CanToggle || toggle.IsOn == row.Enabled) return;
        var enable = toggle.IsOn;
        await RunAsync(() => _workspace.SetEnabledAsync(row.Pack.Id, enable), row.Pack.Id);
    }

    private async void RollbackClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DevicePackRow row } || row.PreviousVersion is not { } version) return;
        await RunAsync(async () =>
        {
            if (await ConfirmAsync(row.RollbackLabel, AppStrings.FormatText("PackConfirmRollback", row.Pack.Name, version)))
                await _workspace.RollbackAsync(row.Pack.Id);
        }, row.Pack.Id);
    }

    private async void UninstallClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DevicePackRow row }) return;
        await RunAsync(async () =>
        {
            if (await ConfirmAsync(AppStrings.Text("PackUninstall"), AppStrings.FormatText("PackConfirmUninstall", row.Pack.Name)))
                await _workspace.UninstallAsync(row.Pack.Id);
        }, row.Pack.Id);
    }

    private async Task<bool> ConfirmAsync(string action, string question) => await new ContentDialog
    {
        XamlRoot = XamlRoot, Content = question, PrimaryButtonText = action,
        CloseButtonText = AppStrings.Text("MacroCancel"), DefaultButton = ContentDialogButton.Close,
    }.ShowAsync() == ContentDialogResult.Primary;

    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private async Task RunAsync(Func<Task> operation, string? targetId)
    {
        if (!IsEnabled) return;
        IsEnabled = false;
        ErrorBar.IsOpen = false;
        Progress.Visibility = Visibility.Visible;
        try { await operation(); }
        catch (OperationCanceledException) { }
        catch (InvalidDataException error) { ShowError(AppStrings.FormatText("PackBadFile", error.Message)); }
        catch (Exception) { ShowError(AppStrings.Text("PackFileError")); }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            Refresh();
            IsEnabled = true;
            if (IsLoaded) FocusAction(targetId);
        }
    }

    private void FocusAction(string? targetId)
    {
        if (Preview is not null)
        {
            (InstallButton.IsEnabled ? InstallButton : CancelButton).Focus(FocusState.Programmatic);
            return;
        }
        if (targetId is not null && Packs.ItemsSource is DevicePackRow[] rows &&
            rows.FirstOrDefault(row => row.Pack.Id == targetId) is { } row)
        {
            Packs.UpdateLayout();
            if (Packs.ContainerFromItem(row) is { } container &&
                FocusManager.FindFirstFocusableElement(container) is Control target && target.Focus(FocusState.Programmatic)) return;
        }
        ImportButton.Focus(FocusState.Programmatic);
    }
}

public sealed class DevicePackRow
{
    internal DevicePack Pack { get; }
    internal Version? PreviousVersion { get; }
    public string Title => $"{Pack.DisplayName(AppLanguageSettings.Effective)}   v{Pack.Version}";
    public Microsoft.UI.Xaml.Media.ImageSource? Icon { get; }
    public Visibility IconVisibility => Icon is null ? Visibility.Collapsed : Visibility.Visible;
    public string Source { get; }
    public string Targets { get; }
    public string Access { get; }
    public string Reads { get; }
    public string Writes { get; }
    public bool Enabled { get; }
    public bool CanToggle { get; }
    internal bool Revoked { get; }
    public Visibility RevokeVisibility => Revoked ? Visibility.Collapsed : Visibility.Visible;
    public string ToggleId => $"PackEnabled.{Pack.Id}";
    public Visibility RollbackVisibility => PreviousVersion is null ? Visibility.Collapsed : Visibility.Visible;
    public string RollbackLabel => AppStrings.FormatText("PackRollback", PreviousVersion);

    internal DevicePackRow(DevicePackWorkspace workspace, DevicePack pack, InstalledDevicePack? installed = null)
    {
        Pack = pack;
        Icon = PackMouseViewModel.Image(pack, "icon", 96) ?? PackMouseViewModel.Image(pack, "deviceImage", 96);
        PreviousVersion = installed?.PreviousVersion;
        Enabled = installed?.Enabled == true;
        Revoked = installed?.Revoked ?? workspace.IsRevoked(pack);
        Source = AppStrings.FormatText(pack.FromCatalog ? "PackCatalogOrigin" : "PackOrigin", pack.Id) +
            $" · {(pack.IsOfflineProtocol ? "L2" : "L1")} · {pack.ProtocolId} v{pack.ProtocolMajor}";
        Targets = AppStrings.FormatText("PackMatches", pack.Matches[0].Transport == "fixture" && pack.Matches.Count > 1
            ? "fixture · " + string.Join(", ", pack.Matches.Select(m => m.Model))
            : string.Join(", ", pack.Matches.Select(Describe)));
        var availability = workspace.Availability(pack);
        CanToggle = !Revoked && (Enabled || availability is not (PackAvailability.Offline or PackAvailability.Conflict));
        Access = Revoked ? AppStrings.Text("PackRevoked") : availability switch
        {
            PackAvailability.Conflict => workspace.ConflictingId(pack) is { } id
                ? AppStrings.FormatText("PackConflict", id) : AppStrings.Text("PackReserved"),
            PackAvailability.Simulation => AppStrings.Text("PackSimulation"),
            PackAvailability.Disconnected => AppStrings.Text(Enabled ? "ProfileDeviceNotConnected" : "PackCheckOnEnable")
                + " · " + AppStrings.Text("PackReadOnly"),
            PackAvailability.ReadOnly => AppStrings.Text("ProfileDeviceConnected") + " · " + AppStrings.Text("PackReadOnly"),
            PackAvailability.Unavailable => AppStrings.Text("PackBusy"),
            _ => AppStrings.Text("PackOffline"),
        };

        var read = new List<string>();
        var write = new List<string>();
        var caps = pack.Capabilities;
        if (pack.ProtocolId == "qmk.via" && pack.Category == OpenSynapse.Core.Devices.DeviceCategory.Keyboard)
        {
            var title = AppStrings.Text("RazerMappingActionKeyboardKey") + " (QMK)";
            read.Add(title);
            write.Add(title);
        }
        if (pack.ProtocolId == "asus.rog-keyboard" && pack.Category == OpenSynapse.Core.Devices.DeviceCategory.Keyboard)
        {
            read.Add(AppStrings.Text("ProfileSummary_Item_OnboardProfile"));
            write.Add(AppStrings.Text("ProfileSummary_Item_OnboardProfile"));
            write.Add(AppStrings.Text("DiagnosticKeyboardEffect") + " (RGB)");
        }
        if (pack.Lighting is { } lighting)
        {
            var title = AppStrings.Text("RazerHidLightingTitle/Text");
            if (lighting.Static) write.Add(title);
            if (lighting.Fps > 0) write.Add($"Studio · {lighting.Leds.Count} LED · {lighting.Fps} FPS · {lighting.Order}");
        }
        if (caps.Battery) read.Add(caps.BatteryUnit == PackBatteryUnit.Level
            ? AppStrings.Text("PackChargeLevel") : AppStrings.Text("RazerHidBatteryLabel") + " (%)");
        if (caps.CurrentDpi is { } live) read.Add(AppStrings.Text("Loc_91A248FC39") +
            $" · {live.MinDpi}–{live.MaxDpi} DPI (Δ {live.StepDpi}, " + (live.IndependentAxes ? "X/Y)" : "X = Y)"));
        if (caps.EncodeCurrentDpi) write.Add(AppStrings.Text("Loc_91A248FC39"));
        if (caps.Stages is { } dpi)
        {
            read.Add(AppStrings.FormatText("PackDpiStages", dpi.MinCount, dpi.MaxCount, dpi.MinDpi, dpi.MaxDpi, dpi.StepDpi)
                + (dpi.IndependentAxes ? " (X/Y)" : " (X = Y)"));
            if (caps.WriteTable) write.Add(AppStrings.Text("ProfileSummary_Item_DpiStages"));
            else if (caps.CanSwitchStage) write.Add(AppStrings.Text("RazerHidActiveDpiStage/Header"));
        }
        if (caps.PollingRate) read.Add(AppStrings.Text("ProfileSummary_Item_PollingRate"));
        if (caps.PollingRates.Count != 0) write.Add(AppStrings.Text("ProfileSummary_Item_PollingRate")
            + " " + string.Join(", ", caps.PollingRates) + " Hz");
        Reads = AppStrings.FormatText("PackRequestsRead", string.Join(" · ", read));
        Writes = AppStrings.FormatText("PackRequestsWrite", write.Count == 0
            ? AppStrings.Text("RazerMappingModifierNone") : string.Join(" · ", write));
    }

    private static string Describe(PackMatch match) => match.Transport == "fixture" ? $"fixture · {match.Model}" :
        $"USB HID {match.VendorId:X4}:{match.ProductId:X4} · Usage {match.UsagePage:X4}:{match.Usage:X4}" +
        (match.InterfaceNumber is { } number ? $" · MI_{number:X2}" : "") +
        $" · Feature #{match.ReportId}/{match.FeatureReportLength} B";

    internal string Compare(DevicePackRow previous)
    {
        if (Pack.Version <= previous.Pack.Version) return AppStrings.FormatText("PackNeedsNewer", previous.Pack.Version);
        var lines = new List<string> { AppStrings.FormatText("PackReplaces", previous.Pack.Version) };
        lines.AddRange(Pack.ChangesFrom(previous.Pack));
        foreach (var (before, after) in new[] { (previous.Source, Source), (previous.Targets, Targets),
                     (previous.Reads, Reads), (previous.Writes, Writes), (previous.Access, Access) })
            if (before != after) lines.Add(AppStrings.FormatText("PackPrevious", before));
        return string.Join(Environment.NewLine, lines);
    }
}
