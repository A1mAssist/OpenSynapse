using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Profiles;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views;

public sealed partial class ProfilesPage
{
    private async void ImportProfilesClick(object sender, RoutedEventArgs e) =>
        await RunTransferAsync(async () =>
        {
            if (await PickImportAsync() is not { } imported) return;
            var content = new StackPanel { Spacing = 12, MinWidth = 340 };
            content.Children.Add(new TextBlock { Text = AppStrings.Text("ProfileImportHint"), TextWrapping = TextWrapping.Wrap });
            var replace = new CheckBox { Content = AppStrings.Text("ProfileImportReplace") };
            content.Children.Add(replace);
            var rows = new List<(string Source, CheckBox Selected, TextBox Name)>();
            var used = new HashSet<string>(ViewModel.Profiles.ProfileNames, StringComparer.OrdinalIgnoreCase);
            foreach (var source in imported.Profiles.Keys)
            {
                var name = source;
                for (var suffix = 2; !used.Add(name); suffix++) name = $"{source} ({suffix})";
                var selected = new CheckBox { IsChecked = true, Content = source };
                var box = new TextBox { Text = name, MaxLength = 64 };
                content.Children.Add(selected);
                content.Children.Add(box);
                rows.Add((source, selected, box));
            }
            replace.Checked += (_, _) => { foreach (var row in rows) row.Name.Text = row.Source; };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["DangerBrush"] };
            content.Children.Add(error);
            var dialog = new ContentDialog { Title = AppStrings.Text("ProfileImport/Text"),
                Content = new ScrollViewer { Content = content, MaxHeight = 460 },
                PrimaryButtonText = AppStrings.Text("ProfileImportAction"),
                CloseButtonText = AppStrings.Text("Text_949856B3"), XamlRoot = XamlRoot };
            Dictionary<string, string>? names = null;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try
                {
                    names = rows.Where(row => row.Selected.IsChecked == true)
                        .ToDictionary(row => row.Source, row => ProfileCatalog.ValidateName(row.Name.Text));
                    // Run the same validation as the commit while keeping the dialog open on error.
                    ProfileTransfer.Merge(ViewModel.Profiles.Snapshot(), imported, names, replace.IsChecked == true);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                { args.Cancel = true; error.Text = ex.Message; }
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || names is null) return;
            if (replace.IsChecked == true)
            {
                var overwritten = names.Values.Where(name => ViewModel.Profiles.ProfileNames.Contains(
                    name, StringComparer.OrdinalIgnoreCase)).ToArray();
                if (overwritten.Length > 0 && !await ConfirmRestoreAsync(
                    AppStrings.Text("ProfileReplaceConfirm") + "\n\n" + string.Join("\n", overwritten))) return;
            }
            await ViewModel.Profiles.ImportSelectionAsync(imported, names, replace.IsChecked == true, Lifetime);
        });

    private async void RestoreProfilesClick(object sender, RoutedEventArgs e) =>
        await RunTransferAsync(async () =>
        {
            if (await PickImportAsync() is not { } imported) return;
            if (!await ConfirmRestoreAsync(AppStrings.FormatText("ProfileRestoreConfirm",
                ViewModel.Profiles.ProfileNames.Count, imported.Profiles.Count) + "\n\n" +
                string.Join("\n", imported.Profiles.Keys))) return;
            await ViewModel.Profiles.RestoreLibraryAsync(imported, Lifetime);
        });

    private async Task<bool> ConfirmRestoreAsync(string message) =>
        await new ContentDialog { Title = AppStrings.Text("ProfileRestore/Text"), Content = message,
            PrimaryButtonText = AppStrings.Text("ProfileConfirm"), CloseButtonText = AppStrings.Text("Text_949856B3"),
            DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot }.ShowAsync() == ContentDialogResult.Primary;

    private async Task<ProfileDocument?> PickImportAsync()
    {
        if (Host is null) return null;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".json");
        Host.InitializePicker(picker);
        return await picker.PickSingleFileAsync() is { } file
            ? await ProfileStore.ImportAsync(file.Path, Lifetime) : null;
    }

    private async void ExportProfilesClick(object sender, RoutedEventArgs e) => await ExportAsync(single: true);
    private async void BackupProfilesClick(object sender, RoutedEventArgs e) => await ExportAsync(single: false);
    private Task ExportAsync(bool single) => RunTransferAsync(async () =>
    {
        if (Host is null) return;
        var profiles = ViewModel.Profiles;
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = single ? $"OpenSynapse-{profiles.BrowsedProfileName}" : $"OpenSynapse-all-profiles-{DateTime.Now:yyyyMMdd}" };
        picker.FileTypeChoices.Add(AppStrings.Text("Text_07E747F7"), [".json"]);
        Host.InitializePicker(picker);
        if (await picker.PickSaveFileAsync() is not { } file) return;
        var document = profiles.Snapshot();
        await ProfileStore.ExportAsync(single ? ProfileTransfer.Export(document, profiles.BrowsedProfileName) : document,
            file.Path, Lifetime);
        profiles.ProfileStatusText = AppStrings.Text(single ? "ProfileExportedOne" : "ProfileBackedUpAll");
    });

    private async Task RunTransferAsync(Func<Task> operation)
    {
        try { await operation(); }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or System.Text.Json.JsonException or NotSupportedException or
            InvalidDataException)
        {
            await new ContentDialog { Title = AppStrings.Text("ProfileTransferError"), Content = ex.Message,
                CloseButtonText = AppStrings.Text("ProfileConfirm"), XamlRoot = XamlRoot }.ShowAsync();
        }
    }
}
