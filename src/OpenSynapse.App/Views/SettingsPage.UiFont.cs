using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Windows.Fonts;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    private bool _uiFontImportBusy;
    private bool _updatingUiFontSelection;
    private IReadOnlyList<string> _uiFontFamilies = [];

    private void InitializeUiFontUi()
    {
        if (UiFontOptions is null) return;
        _uiFontFamilies = AppFontService.RefreshInstalledFonts();
        RefreshUiFontOptions();
    }

    private void UiFontSearchChanged(object sender, TextChangedEventArgs e) => RefreshUiFontOptions();

    private void RefreshUiFontOptions(bool clearSearch = false)
    {
        if (UiFontOptions is null) return;
        if (clearSearch && UiFontSearch.Text.Length > 0)
        {
            UiFontSearch.Text = string.Empty;
            return; // TextChanged refreshes the list with the new selection.
        }
        var query = UiFontSearch.Text.Trim();
        bool Matches(string label) => label.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        var builtIn = AppStrings.Text("UiFontBuiltInOption");
        var options = new List<UiFontOption>();
        if (Matches(builtIn)) options.Add(new(AppUiFontSettings.BuiltInFamily, builtIn));
        options.AddRange(_uiFontFamilies.Where(Matches).Select(family => new UiFontOption(family, family)));
        UiFontNoResults.Visibility = options.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RestoreUiFontSelection(options);
    }

    private void UpdateUiFontCaption()
    {
        var family = AppFontService.SelectedFamily;
        UiFontCurrent.Text = AppStrings.FormatText("UiFontCurrent", family.Length == 0 ? AppStrings.Text("UiFontBuiltInOption") : family);
        UiFontResetButton.Visibility = family.Length == 0 && AppUiFontSettings.Load().Length == 0
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RestoreUiFontSelection(IReadOnlyList<UiFontOption>? options = null)
    {
        _updatingUiFontSelection = true;
        try
        {
            if (options is not null) UiFontOptions.ItemsSource = options;
            var selected = (options ?? UiFontOptions.Items.OfType<UiFontOption>()).FirstOrDefault(option =>
                StringComparer.OrdinalIgnoreCase.Equals(option.Family, AppFontService.SelectedFamily));
            UiFontOptions.SelectedItem = selected;
            if (selected is not null) UiFontOptions.ScrollIntoView(selected);
            UpdateUiFontCaption();
        }
        finally
        {
            _updatingUiFontSelection = false;
        }
    }

    private void UiFontSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUiFontSelection || _uiFontImportBusy || Host is null) return;
        if (UiFontOptions.SelectedItem is not UiFontOption option)
        {
            if (e.RemovedItems.Count > 0) RestoreUiFontSelection();
            return;
        }
        ApplyUiFont(option.Family);
    }

    private void UiFontResetClick(object sender, RoutedEventArgs e)
    {
        if (!_uiFontImportBusy && Host is not null && ApplyUiFont(AppUiFontSettings.BuiltInFamily))
            RefreshUiFontOptions(clearSearch: true);
    }

    private bool ApplyUiFont(string family)
    {
        if (!AppFontService.TrySelect(family, out var error))
        {
            RestoreUiFontSelection();
            ShowUiFontStatus(error is null ? AppStrings.Text("UiFontUnavailable") :
                AppStrings.FormatText("UiFontApplyError", error.Message), isError: true);
            return false;
        }

        UiFontStatusText.Visibility = Visibility.Collapsed;
        UpdateUiFontCaption();
        ((App)Application.Current).RefreshUiFontAfterChange();
        return true;
    }

    private void UiFontContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is UiFontOption option)
        {
            AutomationProperties.SetName(args.ItemContainer, option.Label);
            AutomationProperties.SetAutomationId(args.ItemContainer,
                option.Family.Length == 0 ? "UiFontBuiltInOption" : $"UiFontOption_{args.ItemIndex}");
        }
        else
        {
            args.ItemContainer.ClearValue(AutomationProperties.NameProperty);
            args.ItemContainer.ClearValue(AutomationProperties.AutomationIdProperty);
        }
    }

    private void UiFontOptionsLoaded(object sender, RoutedEventArgs e)
    {
        var list = (ListView)sender;
        SizeUiFontItems(list, list.ActualWidth);
        if (list.SelectedItem is { } selected) list.ScrollIntoView(selected);
    }

    private void UiFontOptionsSizeChanged(object sender, SizeChangedEventArgs e) =>
        SizeUiFontItems((ListView)sender, e.NewSize.Width);

    private static void SizeUiFontItems(ListView list, double width)
    {
        if (list.ItemsPanelRoot is ItemsWrapGrid panel && width > 16)
            panel.ItemWidth = Math.Floor((width - 16) / (width >= 620 ? 2 : 1));
    }

    private void UiFontPreviewChanged(FrameworkElement sender, DataContextChangedEventArgs e)
    {
        if (e.NewValue is not UiFontOption option) return;
        var preview = (TextBlock)sender;
        AppFontService.ExcludeFromFontUpdates(preview);
        try
        {
            // Set the face only once the recycled template has an item; FontFamily rejects null.
            preview.FontFamily = option.Family.Length == 0 ? AppFontService.GetBuiltInFontFamily() : new FontFamily(option.Family);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            preview.FontFamily = AppFontService.GetBuiltInFontFamily();
        }
    }

    private async void UiFontImportClick(object sender, RoutedEventArgs e)
    {
        if (_uiFontImportBusy || Host is null) return;
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".ttf");
        picker.FileTypeFilter.Add(".otf");
        picker.FileTypeFilter.Add(".ttc");
        _uiFontImportBusy = true;
        UiFontImportButton.IsEnabled = false;
        try
        {
            Host.InitializePicker(picker);
            var files = await picker.PickMultipleFilesAsync();
            if (files is not null && files.Count > 0) await ImportUiFontsAsync(files);
        }
        catch (Exception exception)
        {
            LocalDiagnosticLog.Default.TryWrite("ui-font", $"opening font picker failed: {exception}");
            ShowUiFontStatus(AppStrings.FormatText("UiFontPickerError", exception.Message), isError: true);
        }
        finally
        {
            _uiFontImportBusy = false;
            UiFontImportButton.IsEnabled = true;
        }
    }

    private async Task ImportUiFontsAsync(IReadOnlyList<StorageFile> files)
    {
        _uiFontImportBusy = true;
        UiFontImportButton.IsEnabled = false;
        UiFontResetButton.IsEnabled = false;
        UiFontSearch.IsEnabled = false;
        UiFontOptions.IsEnabled = false;
        ShowUiFontStatus(AppStrings.Text("UiFontImporting"), isError: false);
        try
        {
            var inputs = files.Select(file =>
            {
                var path = file.Path;
                var name = string.IsNullOrWhiteSpace(file.Name)
                    ? Path.GetFileName(path)
                    : file.Name;
                return (Path: path, Name: string.IsNullOrWhiteSpace(name) ? "font" : name);
            }).ToArray();
            var batch = await Task.Run(() =>
            {
                var outcomes = inputs
                    .Select(input =>
                    {
                        var status = InstalledFontLibrary.ImportForCurrentUser(input.Path, out var families);
                        LocalDiagnosticLog.Default.TryWrite("ui-font", $"import status={status}; families={string.Join(", ", families)}");
                        return (input.Name, Status: status, Families: families);
                    })
                    .ToArray();
                return (Attempts: outcomes, Families: AppFontService.RefreshInstalledFonts(
                    notifyWindows: outcomes.Any(outcome => IsAcceptedImport(outcome.Status))));
            });
            CompleteUiFontImport(batch.Attempts, batch.Families);
        }
        catch (Exception exception)
        {
            LocalDiagnosticLog.Default.TryWrite("ui-font", $"font import failed: {exception}");
            RefreshUiFontOptions();
            ShowUiFontStatus(AppStrings.FormatText("UiFontImportError", exception.Message), isError: true);
        }
        finally
        {
            _uiFontImportBusy = false;
            if (UiFontImportButton is not null) UiFontImportButton.IsEnabled = true;
            if (UiFontResetButton is not null) UiFontResetButton.IsEnabled = true;
            if (UiFontSearch is not null) UiFontSearch.IsEnabled = true;
            if (UiFontOptions is not null) UiFontOptions.IsEnabled = true;
        }
    }

    private void CompleteUiFontImport(
        (string Name, FontImportStatus Status, IReadOnlyList<string> Families)[] results,
        IReadOnlyList<string> installedFamilies)
    {
        _uiFontFamilies = installedFamilies;
        var installed = _uiFontFamilies.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var attempts = results.Select(attempt => (attempt.Name, attempt.Status,
            Families: IsAcceptedImport(attempt.Status)
                ? attempt.Families.Where(installed.Contains).ToArray() : [])).ToArray();
        var accepted = attempts.Count(attempt => attempt.Families.Length > 0);
        var failed = attempts.Where(attempt => attempt.Families.Length == 0).ToArray();
        var chosen = attempts.SelectMany(attempt => attempt.Families).FirstOrDefault();
        LocalDiagnosticLog.Default.TryWrite("ui-font", $"import available={accepted}/{attempts.Length}; selection={chosen ?? "none"}");
        Exception? selectionError = null;
        var selected = false;
        if (chosen is not null)
        {
            selected = AppFontService.TrySelect(chosen, out selectionError);
            if (selected) ((App)Application.Current).RefreshUiFontAfterChange();
        }

        RefreshUiFontOptions(clearSearch: selected);
        if (accepted == 0)
            ShowUiFontStatus(DescribeUiFontImportFailure(failed[0].Name, failed[0].Status), isError: true);
        else if (!selected)
        {
            LocalDiagnosticLog.Default.TryWrite("ui-font", $"applying imported font failed: {selectionError?.ToString() ?? "font unavailable"}");
            ShowUiFontStatus(selectionError is null ? AppStrings.Text("UiFontUnavailable") :
                AppStrings.FormatText("UiFontApplyError", selectionError.Message), isError: true);
        }
        else if (failed.Length > 0)
            ShowUiFontStatus(AppStrings.FormatText("UiFontImportPartial", accepted, attempts.Length,
                DescribeUiFontImportFailure(failed[0].Name, failed[0].Status)), isError: true);
        else
            ShowUiFontStatus(AppStrings.FormatText("UiFontImportSuccess", accepted, chosen!), isError: false);
    }

    private static bool IsAcceptedImport(FontImportStatus status) =>
        status is FontImportStatus.Imported or FontImportStatus.AlreadyRegistered;

    private static string DescribeUiFontImportFailure(string fileName, FontImportStatus status) =>
        IsAcceptedImport(status) ? AppStrings.Text("UiFontUnavailable") : AppStrings.FormatText(status switch
        {
            FontImportStatus.UnsupportedFormat => "UiFontImportUnsupported",
            FontImportStatus.FileTooLarge => "UiFontImportTooLarge",
            FontImportStatus.InvalidFont => "UiFontImportInvalid",
            _ => "UiFontImportFailed",
        }, fileName);

    private void ShowUiFontStatus(string message, bool isError)
    {
        if (UiFontStatusText is null) return;
        UiFontStatusText.Text = message;
        UiFontStatusText.Foreground = (Brush)Application.Current.Resources[
            isError ? "DangerBrush" : "MutedBrush"];
        UiFontStatusText.Visibility = Visibility.Visible;
    }

    private void RefreshUiFontLocalization()
    {
        if (UiFontOptions is null) return;
        RefreshUiFontOptions();
        UiFontStatusText.Visibility = Visibility.Collapsed;
    }
}

internal sealed record UiFontOption(string Family, string Label);
