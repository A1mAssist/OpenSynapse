using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Diagnostics;

namespace OpenSynapse.App.Controls;

public sealed partial class ComponentPicker : UserControl
{
    private Func<CancellationToken, Task<IReadOnlyList<ComponentOption>>> _scan = null!;
    private CancellationToken _token;
    private ComponentOption[] _options = [];
    private Action? _deviceRefresh;
    internal bool IsInstalling { get; private set; }
    private bool _refreshPending;
    private bool _hasResults;
    internal bool HasSelectionOrResults => IsInstalling || _hasResults || _options.Any(option => option.Selected);
    private Action? _updateDialog;
    internal string? InstallLabel => Install.IsEnabled ? Install.Content as string : null;

    public ComponentPicker() => InitializeComponent();

    internal void Initialize(MainViewModel model, CancellationToken token, Action? updateDialog = null,
        double maxListHeight = double.PositiveInfinity)
    {
        _token = token;
        _scan = ct => DeviceComponents.ScanAsync(model, ct);
        _updateDialog = updateDialog;
        _deviceRefresh = () => model.Refresh.RequestDeviceRefresh("components");
        ListScroll.MaxHeight = maxListHeight;
        UpdateButtons();
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();
    private async void InstallClick(object sender, RoutedEventArgs e) => await InstallSelectedAsync();

    private void SelectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: ComponentOption option } check) return;
        option.Selected = check.IsChecked == true;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var selected = _options.Where(item => item.Selected && item.Install is not null).ToArray();
        Install.IsEnabled = Refresh.IsEnabled && selected.Length > 0;
        Install.Visibility = _updateDialog is null && _options.Any(item => item.Install is not null)
            ? Visibility.Visible : Visibility.Collapsed;
        Install.Content = selected.Length == 0 ? AppStrings.Text("PackInstall")
            : selected.All(item => item.Status == ComponentStatus.Failed)
            ? AppStrings.Text("SettingAutoApplyRetry") : AppStrings.FormatText("ComponentsInstall", selected.Length);
        _updateDialog?.Invoke();
    }

    private void FeedbackText(string? message, bool busy)
    {
        Refresh.IsEnabled = Rows.IsEnabled = !busy;
        Spinner.IsActive = busy;
        Feedback.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        Message.Text = message ?? "";
        UpdateButtons();
    }

    internal async Task RefreshAsync()
    {
        if (IsInstalling || _token.IsCancellationRequested) return;
        if (!Refresh.IsEnabled) { _refreshPending = true; return; }
        FeedbackText(AppStrings.Text("ComponentsChecking"), true);
        try
        {
            do
            {
                _refreshPending = false;
                var results = await _scan(_token);
                _token.ThrowIfCancellationRequested();
                _options = results.ToArray();
            } while (_refreshPending);
            _hasResults = false;
            Rows.ItemsSource = _options;
            FeedbackText(_options.Length == 0 ? AppStrings.Text("ComponentsEmpty") : null, false);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception error)
        {
            LocalDiagnosticLog.Default.TryWrite("components", $"Scan failed: {error}");
            if (_token.IsCancellationRequested) return;
            Rows.ItemsSource = _options = [];
            FeedbackText(AppStrings.Text("ComponentsCheckFailed"), false);
        }
    }

    internal async Task InstallSelectedAsync()
    {
        if (IsInstalling || !Install.IsEnabled || _token.IsCancellationRequested) return;
        IsInstalling = true;
        var changed = false;
        try
        {
            var selected = Enumerable.Range(0, _options.Length)
                .Where(index => _options[index] is { Selected: true, Install: not null }).ToArray();
            for (var i = 0; i < selected.Length; ++i)
            {
                _token.ThrowIfCancellationRequested();
                var item = _options[selected[i]];
                Download.State = item.Progress;
                FeedbackText(AppStrings.FormatText("ComponentsInstalling", item.Title, i + 1, selected.Length), true);
                ComponentResult result;
                try { result = await item.Install!(_token); }
                catch (OperationCanceledException) when (_token.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    LocalDiagnosticLog.Default.TryWrite("components", $"{item.Kind} install failed: {error}");
                    result = new(ComponentStatus.Failed, error.Message);
                }
                _token.ThrowIfCancellationRequested();
                var retry = result.Status == ComponentStatus.Failed;
                changed |= result.Status is ComponentStatus.Installed or ComponentStatus.Restart;
                _options[selected[i]] = item with
                {
                    Status = result.Status, Detail = result.Detail, Selected = retry, Install = retry ? item.Install : null,
                };
                Rows.ItemsSource = _options.ToArray();
            }
            _hasResults = true;
            if (changed) _deviceRefresh?.Invoke();
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        finally
        {
            IsInstalling = false;
            if (!_token.IsCancellationRequested)
            {
                Download.State = null;
                FeedbackText(null, false);
            }
        }
    }
}
