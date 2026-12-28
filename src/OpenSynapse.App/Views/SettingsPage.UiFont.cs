using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Windows.Fonts;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    private bool _uiFontImportBusy;
    private IReadOnlyList<string> _uiFontFamilies = [];

    private void InitializeUiFontUi()
    {
        if (UiFontOptionsPanel is null || Host is null) return;
        _uiFontFamilies = AppFontService.RefreshInstalledFonts();
        RefreshUiFontOptions();
    }

    private void RefreshUiFontOptions()
    {
        if (UiFontOptionsPanel is null) return;
        UiFontOptionsPanel.Children.Clear();
        UiFontOptionsPanel.RowDefinitions.Clear();

        var options = new List<(string Family, string Label, FontFamily Preview)>
        {
            (AppUiFontSettings.BuiltInFamily, AppStrings.Text("UiFontBuiltInOption"),
                AppFontService.GetBuiltInFontFamily()),
        };
        foreach (var family in _uiFontFamilies)
        {
            if (string.IsNullOrWhiteSpace(family)) continue;
            try
            {
                options.Add((family, family, new FontFamily(family)));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                // A malformed display name from a third-party font driver must not
                // prevent the rest of the installed fonts from being listed.
            }
        }

        var rows = (options.Count + 1) / 2;
        for (var row = 0; row < rows; row++)
        {
            UiFontOptionsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        CheckBox? selectedOption = null;
        for (var index = 0; index < options.Count; index++)
        {
            var option = options[index];
            var label = new TextBlock
            {
                Text = option.Label,
                FontFamily = option.Preview,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AppFontService.ExcludeFromFontUpdates(label);
            var optionBox = new CheckBox
            {
                Tag = option.Family,
                IsChecked = StringComparer.OrdinalIgnoreCase.Equals(
                    option.Family, AppFontService.SelectedFamily),
                Content = label,
                MinWidth = 0,
                MinHeight = 36,
                Padding = new Thickness(8, 0, 6, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(optionBox, option.Label);
            AutomationProperties.SetName(optionBox, option.Label);
            AutomationProperties.SetAutomationId(
                optionBox,
                option.Family.Length == 0 ? "UiFontBuiltInOption" : $"UiFontOption_{index}");
            optionBox.Click += UiFontOptionClick;
            Grid.SetRow(optionBox, index / 2);
            Grid.SetColumn(optionBox, index % 2);
            UiFontOptionsPanel.Children.Add(optionBox);
            if (optionBox.IsChecked == true) selectedOption = optionBox;
        }

        if (selectedOption is not null)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (selectedOption.XamlRoot is null || UiFontScrollViewer is null) return;
                UiFontScrollViewer.UpdateLayout();
                var position = selectedOption.TransformToVisual(UiFontOptionsPanel)
                    .TransformPoint(new global::Windows.Foundation.Point());
                var offset = Math.Max(0, position.Y + selectedOption.ActualHeight / 2 -
                    UiFontScrollViewer.ViewportHeight / 2);
                UiFontScrollViewer.ChangeView(null, offset, null, disableAnimation: true);
            });
        }
    }

    private void UiFontOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string family } optionBox) return;
        if (StringComparer.OrdinalIgnoreCase.Equals(family, AppFontService.SelectedFamily))
        {
            optionBox.IsChecked = true;
            return;
        }

        if (!AppFontService.TrySelect(family, out var error))
        {
            SetUiFontChecks(AppFontService.SelectedFamily);
            if (error is null)
            {
                RefreshUiFontOptions();
                ShowUiFontStatus(AppStrings.Text("UiFontUnavailable"), isError: true);
            }
            else
            {
                ShowUiFontStatus(AppStrings.FormatText("UiFontApplyError", error.Message), isError: true);
            }
            return;
        }

        UiFontStatusText.Visibility = Visibility.Collapsed;
        SetUiFontChecks(AppFontService.SelectedFamily);
        ((App)Application.Current).RefreshUiFontAfterChange();
    }

    private void SetUiFontChecks(string selectedFamily)
    {
        if (UiFontOptionsPanel is null) return;
        foreach (var option in UiFontOptionsPanel.Children.OfType<CheckBox>())
        {
            option.IsChecked = option.Tag is string family &&
                StringComparer.OrdinalIgnoreCase.Equals(family, selectedFamily);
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
        Host.InitializePicker(picker);

        IReadOnlyList<StorageFile>? files;
        try
        {
            files = await picker.PickMultipleFilesAsync();
        }
        catch (Exception exception)
        {
            ShowUiFontStatus(AppStrings.FormatText("UiFontPickerError", exception.Message), isError: true);
            return;
        }

        if (files is null || files.Count == 0) return;
        await ImportUiFontsAsync(files);
    }

    private async Task ImportUiFontsAsync(IReadOnlyList<StorageFile> files)
    {
        _uiFontImportBusy = true;
        UiFontImportButton.IsEnabled = false;
        SetUiFontOptionsEnabled(false);
        ShowUiFontStatus(AppStrings.Text("UiFontImporting"), isError: false);
        try
        {
            var before = _uiFontFamilies.ToHashSet(StringComparer.OrdinalIgnoreCase);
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
                    .Select(input => new
                    {
                        input.Name,
                        Status = InstalledFontLibrary.ImportForCurrentUser(input.Path),
                    })
                    .ToArray();
                return (Attempts: outcomes, Families: AppFontService.RefreshInstalledFonts(notifyWindows: true));
            });
            var attempts = batch.Attempts;
            _uiFontFamilies = batch.Families;
            var added = _uiFontFamilies.Where(family => !before.Contains(family)).ToArray();
            var accepted = attempts.Count(attempt => IsAcceptedImport(attempt.Status));
            var failed = attempts.Where(attempt => !IsAcceptedImport(attempt.Status)).ToArray();
            var chosen = added.FirstOrDefault();
            Exception? selectionError = null;
            var selected = false;
            if (chosen is not null)
            {
                selected = AppFontService.TrySelect(chosen, out selectionError);
                if (selected) ((App)Application.Current).RefreshUiFontAfterChange();
            }

            RefreshUiFontOptions();
            if (accepted == 0)
            {
                ShowUiFontStatus(DescribeUiFontImportFailure(failed[0].Name, failed[0].Status), isError: true);
            }
            else if (failed.Length > 0)
            {
                ShowUiFontStatus(AppStrings.FormatText(
                    "UiFontImportPartial",
                    accepted,
                    attempts.Length,
                    DescribeUiFontImportFailure(failed[0].Name, failed[0].Status)), isError: true);
            }
            else if (selected && chosen is not null)
            {
                ShowUiFontStatus(
                    AppStrings.FormatText("UiFontImportSuccess", accepted, chosen), isError: false);
            }
            else if (chosen is not null)
            {
                ShowUiFontStatus(
                    selectionError is null
                        ? AppStrings.Text("UiFontUnavailable")
                        : AppStrings.FormatText("UiFontApplyError", selectionError.Message),
                    isError: true);
            }
            else
            {
                ShowUiFontStatus(AppStrings.Text("UiFontImportAlreadyAvailable"), isError: false);
            }
        }
        catch (Exception exception)
        {
            RefreshUiFontOptions();
            ShowUiFontStatus(AppStrings.FormatText("UiFontImportError", exception.Message), isError: true);
        }
        finally
        {
            _uiFontImportBusy = false;
            if (UiFontImportButton is not null) UiFontImportButton.IsEnabled = true;
            SetUiFontOptionsEnabled(true);
        }
    }

    private void SetUiFontOptionsEnabled(bool enabled)
    {
        if (UiFontOptionsPanel is null) return;
        foreach (var option in UiFontOptionsPanel.Children.OfType<CheckBox>())
        {
            option.IsEnabled = enabled;
        }
    }

    private static bool IsAcceptedImport(FontImportStatus status) =>
        status is FontImportStatus.Imported or FontImportStatus.AlreadyRegistered;

    private static string DescribeUiFontImportFailure(string fileName, FontImportStatus status) =>
        AppStrings.FormatText(status switch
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
        if (UiFontOptionsPanel is null) return;
        RefreshUiFontOptions();
        UiFontStatusText.Visibility = Visibility.Collapsed;
    }
}
