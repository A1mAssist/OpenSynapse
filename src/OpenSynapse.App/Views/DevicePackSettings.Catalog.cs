using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.Core.DevicePacks;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views;

public sealed partial class DevicePackSettings
{
    private LocalPackCatalog? _catalog;

    private async void BrowseCatalogClick(object sender, RoutedEventArgs e) => await LoadCatalogAsync();

    internal async Task LoadCatalogAsync(string? directory = null)
    {
        await RunAsync(async () =>
        {
            if (!_workspace.Available || Preview is not null) return;
            if (directory is null)
            {
                if (_initializePicker is null) return;
                var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
                picker.FileTypeFilter.Add("*");
                _initializePicker(picker);
                if (await picker.PickSingleFolderAsync() is not { } folder) return;
                directory = folder.Path;
            }
            ClearCatalog();
            var language = AppLanguageSettings.Effective;
            try { _catalog = await Task.Run(() => LocalPackCatalog.Read(directory, language)); }
            catch (InvalidDataException) { ShowError(AppStrings.Text("PackCatalogLimits")); return; }
            CatalogStatus.Text = AppStrings.FormatText("PackCatalogCount", _catalog.Items.Count, _catalog.Skipped);
            CatalogStatus.Visibility = Visibility.Visible;
            if (_catalog.Items.Count == 0) return;
            CatalogList.ItemsSource = _catalog.Items.Select(item => $"{item.Name}   v{item.Version} · {item.Id} · {item.FileName}").ToArray();
            CatalogList.SelectedIndex = 0;
            CatalogSelection.Visibility = Visibility.Visible;
        }, null);
        if (IsLoaded) (CatalogSelection.Visibility == Visibility.Visible ? (Control)CatalogList : BrowseCatalog).Focus(FocusState.Programmatic);
    }

    private void ClearCatalog()
    {
        _catalog = null;
        CatalogList.ItemsSource = null;
        CatalogStatus.Visibility = CatalogSelection.Visibility = Visibility.Collapsed;
    }

    private void CatalogClearClick(object sender, RoutedEventArgs e)
    {
        ClearCatalog();
        BrowseCatalog.Focus(FocusState.Programmatic);
    }

    private async void CatalogPreviewClick(object sender, RoutedEventArgs e) => await PreviewCatalogAsync();

    internal Task PreviewCatalogAsync() => RunAsync(async () =>
    {
        if (Preview is not null || _catalog is null || CatalogList.SelectedIndex < 0) return;
        var entry = _catalog.Items[CatalogList.SelectedIndex];
        Preview = await Task.Run(entry.Preview);
        _fileName = entry.FileName;
    }, null);

    private async void RevokeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DevicePackRow { Revoked: false } row }) return;
        await RunAsync(async () =>
        {
            if (await ConfirmAsync(AppStrings.Text("PackRevoke"), AppStrings.FormatText("PackConfirmRevoke", row.Pack.Id, row.Pack.Version)))
                await _workspace.RevokeAsync(row.Pack);
        }, row.Pack.Id);
    }
}
