using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.DevicePacks;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views;

public sealed partial class PackAuthorStudio : UserControl
{
    private sealed record Source(string Title, DevicePack Pack, PackMouseState? Snapshot = null);
    private readonly List<Source> _sources = [];
    private DevicePackWorkspace _workspace = null!;
    private Action<object>? _initializePicker;
    private Action _refresh = null!;
    private PackAuthorDraft? _draft;
    private Dictionary<string, JsonObject> _sections = [];
    private bool _dirty;
    private Source Selected => _sources[Sources.SelectedIndex];
    private JsonObject? Section => Sections.SelectedItem is string key ? _sections.GetValueOrDefault(key) : null;
    internal bool IsOpen => Visibility == Visibility.Visible;
    internal DevicePack? Verified { get; private set; }
    internal PackFixture? Sample { get; private set; }

    public PackAuthorStudio() => InitializeComponent();

    // Take immutable descriptions and last-known readings only. Never retain a live editor or handle.
    internal void Open(DevicePackWorkspace workspace, DevicePack? preview, IReadOnlyList<PackMouseViewModel> rows,
        Action<object>? initializePicker, Action refresh)
    {
        if (IsOpen || !workspace.Available) return;
        _workspace = workspace;
        _initializePicker = initializePicker;
        _refresh = refresh;
        static string Title(DevicePack pack) => $"{pack.DisplayName(AppLanguageSettings.Effective)} · {pack.Id} v{pack.Version}";
        if (preview is not null && !workspace.IsRevoked(preview))
            _sources.Add(new(AppStrings.FormatText("PackPreview", Title(preview)), preview));
        foreach (var row in rows)
            if (row.Editor is PackMouseEditor { Session: { Closed: false, Error: null } } live &&
                workspace.Availability(live.Pack) is PackAvailability.ReadOnly or PackAvailability.Simulation)
                _sources.Add(new($"{AppStrings.Text("ProfileDeviceConnected")} · {row.Name} · {live.Pack.Id}", live.Pack, live.State));
        foreach (var item in workspace.Installed.Where(item => !item.Revoked))
            _sources.Add(new($"{AppStrings.Text("PackInstalled")} · {Title(item.Pack)}", item.Pack));
        if (_sources.Count == 0) return;
        Sources.ItemsSource = _sources.Select(source => source.Title).ToArray();
        Sources.SelectedIndex = 0;
        Visibility = Visibility.Visible;
        _refresh();
        Sources.Focus(FocusState.Programmatic);
    }

    private async void StartClick(object sender, RoutedEventArgs args) => await StartAsync();
    internal Task StartAsync() => RunAsync(async () =>
    {
        if (_draft is not null || Sources.SelectedIndex < 0) return;
        var source = Selected;
        RequireAllowed(source.Pack);
        _draft = await _workspace.OpenDraftAsync(source.Pack);
        Chooser.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;
        Origin.Text = $"{source.Title} · {source.Pack.ProtocolId} v{source.Pack.ProtocolMajor}";
        AddSample.Visibility = source.Pack.IsOfflineProtocol ? Visibility.Visible : Visibility.Collapsed;
        SelectDocument("manifest.json");
    });

    private void RequireAllowed(DevicePack pack)
    {
        if (!_workspace.Available || _workspace.IsRevoked(pack)) throw new InvalidDataException("manifest.json: revoked");
    }

    private async void CloseClick(object sender, RoutedEventArgs args)
    {
        if (_dirty && await new ContentDialog
        {
            XamlRoot = XamlRoot, Content = AppStrings.Text("PackAuthorDiscard"), PrimaryButtonText = AppStrings.Text("MacroDraftDiscard"),
            CloseButtonText = AppStrings.Text("MacroCancel"), DefaultButton = ContentDialogButton.Close,
        }.ShowAsync() != ContentDialogResult.Primary) return;
        Close();
    }

    internal void Close()
    {
        Visibility = Editor.Visibility = Visibility.Collapsed;
        Chooser.Visibility = Visibility.Visible;
        Sources.ItemsSource = Documents.ItemsSource = Sections.ItemsSource = null;
        Fields.Children.Clear();
        _sources.Clear();
        _sections.Clear();
        _draft = null;
        _dirty = false;
        InvalidatePreview();
        _refresh();
    }

    private void InvalidatePreview()
    {
        Verified = null;
        Sample = null;
        Feedback.IsOpen = Save.IsEnabled = false;
        LedMap.Visibility = Visibility.Collapsed;
        LedMap.Child = null;
    }

    private void Edited()
    {
        _dirty = true;
        var refresh = Verified is not null;
        InvalidatePreview();
        if (refresh) _refresh();
    }

    private void SelectDocument(string path, JsonObject? select = null)
    {
        Documents.ItemsSource = Sections.ItemsSource = null;
        Documents.ItemsSource = _draft!.Documents.Keys.OrderBy(key => key switch
        {
            "manifest.json" => 0, "capabilities.json" => 1, "protocol.json" => 2, "layout.json" => 3, "lighting.json" => 4, _ => 5,
        }).ThenBy(key => key, StringComparer.Ordinal).ToArray();
        Documents.SelectedItem = path;
        if (select is not null) Sections.SelectedItem = _sections.First(entry => entry.Value == select).Key;
    }

    private void DocumentChanged(object sender, SelectionChangedEventArgs args)
    {
        if (Documents.SelectedItem is not string path || _draft is null || !_draft.Documents.TryGetValue(path, out var doc)) return;
        _sections = PackAuthorForm.Sections(doc);
        Sections.ItemsSource = _sections.Keys.ToArray();
        Sections.SelectedIndex = _sections.Count > 0 ? 0 : -1;
    }

    private void SectionChanged(object sender, SelectionChangedEventArgs args)
    {
        Fields.Children.Clear();
        RemoveItem.Visibility = Visibility.Collapsed;
        if (Section is not { } section || Documents.SelectedItem is not string path) return;
        if (path.StartsWith("fixtures/", StringComparison.Ordinal) ||
            (path is "layout.json" or "lighting.json") && section.Parent is JsonArray && !section.ContainsKey("buttons"))
            RemoveItem.Visibility = Visibility.Visible;
        PackAuthorForm.Render(Fields, section, Edited);
        FieldScroll.ChangeView(null, 0, null, true);
    }

    private void AddKeyClick(object sender, RoutedEventArgs args) => AddMapping(false, false);
    private void AddViewClick(object sender, RoutedEventArgs args) => AddMapping(false, true);
    private void AddLedClick(object sender, RoutedEventArgs args) => AddMapping(true, false);
    internal void AddMapping(bool led, bool view)
    {
        if (_draft is null) return;
        try
        {
            var current = led ? PackAuthorLayout.AddLed(_draft) : PackAuthorLayout.AddButton(_draft, Section, view);
            Edited();
            SelectDocument(led ? "lighting.json" : "layout.json", current);
        }
        catch (InvalidDataException e) { Error(e); }
    }

    private void RemoveClick(object sender, RoutedEventArgs args)
    {
        if (_draft is null || Section is not { } selected || Documents.SelectedItem is not string path) return;
        PackAuthorLayout.Remove(_draft, path, selected);
        Edited();
        SelectDocument(_draft.Documents.ContainsKey(path) ? path : "manifest.json");
    }

    private async void AddSampleClick(object sender, RoutedEventArgs args)
    {
        if (_draft is not { } draft) return;
        var input = new TextBox { Text = """{"steps":[{"request":"","response":""}],"expect":{}}""", AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, IsSpellCheckEnabled = false, MinHeight = 110, MaxHeight = 340, MaxLength = 1024 * 1024 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = AppStrings.Text("PackAuthorSample"), PrimaryButtonText = AppStrings.Text("MacroAdd"),
            CloseButtonText = AppStrings.Text("MacroCancel"), Content = new StackPanel { Spacing = 8, Children = { input, status } },
        };
        string? added = null;
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            var text = input.Text;
            try { added = await Task.Run(() => draft.AddFixture(text)); }
            catch (InvalidDataException error) { status.Text = error.Message; e.Cancel = true; }
            finally { deferral.Complete(); }
        };
        await dialog.ShowAsync();
        if (added is null) return;
        Edited();
        SelectDocument(added);
    }

    private async void VerifyClick(object sender, RoutedEventArgs args) => await VerifyAsync();
    internal Task VerifyAsync() => RunAsync(async () =>
    {
        if (_draft is not { } draft) return;
        InvalidatePreview();
        _refresh();
        RequireAllowed(Selected.Pack);
        var pack = await Task.Run(draft.Verify);
        RequireAllowed(pack);
        Verified = pack;
        if (pack.Category == OpenSynapse.Core.Devices.DeviceCategory.Mouse && pack.Fixtures.All(f => !f.HasReading))
            Sample = PreviewSample(pack);
        if (pack.Lighting is { } lighting)
        {
            LedMap.Child = PackAuthorLayout.Map(lighting, index =>
            {
                var led = draft.Documents["lighting.json"]["leds"]!.AsArray().First(item => item!["index"]!.GetValue<int>() == index);
                SelectDocument("lighting.json", led!.AsObject());
                Sections.Focus(FocusState.Programmatic);
            });
            LedMap.Visibility = Visibility.Visible;
        }
        Save.IsEnabled = true;
        Feedback.Severity = InfoBarSeverity.Success;
        Feedback.Message = AppStrings.Text("PackAuthorPassed");
        Feedback.IsOpen = true;
        _refresh();
    });

    private PackFixture PreviewSample(DevicePack pack)
    {
        var source = Selected;
        if (source.Snapshot is { } cached && pack.ProtocolId == source.Pack.ProtocolId && pack.ProtocolMajor == source.Pack.ProtocolMajor &&
            pack.Matches.SequenceEqual(source.Pack.Matches) && !pack.ChangesFrom(source.Pack).Any())
            return new(AppStrings.Text("PackAuthorSnapshot"), cached);
        var caps = pack.Capabilities;
        PackStageTable? table = null;
        if (caps.Stages is { } limits)
            table = new(1, [.. Enumerable.Range(1, limits.MaxCount).Select(i =>
            {
                var dpi = Math.Min(limits.MaxDpi, limits.MinDpi + (i - 1) * limits.StepDpi);
                return new PackDpiStage((byte)i, dpi, dpi);
            })]);
        return new(AppStrings.Text("PackAuthorSimulated"), new(
            BatteryPercent: caps.BatteryUnit == PackBatteryUnit.Percent ? 50 : null, Stages: table,
            PollingRate: caps.PollingRate ? caps.PollingRates.FirstOrDefault(500) : null,
            CurrentDpi: caps.CurrentDpi is { } dpi ? (dpi.MinDpi, dpi.MinDpi) : null,
            ChargeLevel: caps.BatteryUnit == PackBatteryUnit.Level ? PackChargeLevel.Medium : null));
    }

    private async void ExportClick(object sender, RoutedEventArgs args) => await ExportAsync();
    internal Task ExportAsync(string? path = null) => RunAsync(async () =>
    {
        if (Verified is not { } verified) return;
        if (path is null)
        {
            if (_initializePicker is null) return;
            var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"{verified.Id}-{verified.Version}" };
            picker.FileTypeChoices.Add(AppStrings.Text("PackTitle"), [".osdevice"]);
            _initializePicker(picker);
            if (await picker.PickSaveFileAsync() is not { } file) return;
            path = file.Path;
        }
        RequireAllowed(Selected.Pack);
        RequireAllowed(verified);
        await Task.Run(() => PackAuthorDraft.Export(verified, path));
        _dirty = false;
        Feedback.Severity = InfoBarSeverity.Success;
        Feedback.Message = AppStrings.FormatText("PackAuthorSaved", Path.GetFileName(path));
        Feedback.IsOpen = true;
    });

    private void Error(Exception error)
    {
        Feedback.Severity = InfoBarSeverity.Error;
        Feedback.Message = error is InvalidDataException ? error.Message : AppStrings.Text("PackFileError");
        Feedback.IsOpen = true;
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (!IsEnabled || !IsOpen) return;
        IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        try { await operation(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Error(e); }
        finally { IsEnabled = true; Progress.Visibility = Visibility.Collapsed; }
    }
}
