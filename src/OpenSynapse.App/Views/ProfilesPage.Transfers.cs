using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views;

public sealed partial class ProfilesPage
{
    private async void ImportProfilesClick(object sender, RoutedEventArgs e) =>
        await RunTransferAsync(async () =>
        {
            if (await PickImportAsync() is { } imported) await ReviewImportAsync(new(), imported);
        });

    private async void ImportSynapseClick(object sender, RoutedEventArgs e) =>
        await RunTransferAsync(() => ImportSynapseAsync(null));

    private async Task ImportSynapseAsync(string[]? paths)
    {
        var devices = ViewModel.RazerHid.CurrentConnections.ToArray();
        var keyboards = ViewModel.Accessories.KeyboardDevices.Select(row => row.Connection).ToArray();
        var token = Lifetime;
        var migration = await Task.Run(() => paths is null
            ? SynapseProfileImport.ReadLocal(devices, keyboards, token)
            : SynapseProfileImport.Read(paths, devices, keyboards, token), token);
        if (IsLoaded && !token.IsCancellationRequested) await ReviewImportAsync(new(), migration.Document, migration);
    }

    private async Task PickSynapseFilesAsync()
    {
        if (Host is null || !IsLoaded) return;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".synapse4");
        Host.InitializePicker(picker);
        var paths = (await picker.PickMultipleFilesAsync()).Select(file => file.Path).ToArray();
        if (paths.Length > 0 && IsLoaded) await ImportSynapseAsync(paths);
    }

    private async Task ReviewImportAsync(ContentDialog dialog, ProfileDocument imported, SynapseProfileImport? migration = null)
    {
        var fromSynapse = migration != null;
        var content = new StackPanel { Spacing = 12, MinWidth = 340 };
        var hint = fromSynapse ? "SynapseImportHint" : "ProfileImportHint";
        if (migration?.IsLocal == true)
        {
            dialog.SecondaryButtonText = AppStrings.Text("SynapseImportFile");
            if (imported.Profiles.Count == 0) hint = "SynapseImportEmpty";
        }
        content.Children.Add(new TextBlock { Text = migration?.StoreError ?? AppStrings.Text(hint), TextWrapping = TextWrapping.Wrap });
        var replace = new CheckBox { Content = AppStrings.Text("ProfileImportReplace") };
        if (!fromSynapse) content.Children.Add(replace);
        var rows = new List<(string Source, CheckBox Selected, TextBox Name)>();
        var used = new HashSet<string>(ViewModel.Profiles.ProfileNames, StringComparer.OrdinalIgnoreCase);
        foreach (var source in imported.Profiles.Keys)
        {
            var name = SynapseProfileImport.UniqueName(source, used);
            used.Add(name);
            var selected = new CheckBox { IsChecked = true, Content = source };
            var box = new TextBox { Text = name, MaxLength = 64 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, source);
            var group = new StackPanel { Spacing = 4, Children = { selected } };
            if (migration != null) group.Children.Add(new TextBlock { Text = migration.Details[source],
                TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["MutedBrush"] });
            group.Children.Add(box);
            content.Children.Add(group);
            rows.Add((source, selected, box));
            selected.Checked += SelectionChanged;
            selected.Unchecked += SelectionChanged;
            void SelectionChanged(object sender, RoutedEventArgs args)
            {
                box.IsEnabled = selected.IsChecked == true;
                dialog.IsPrimaryButtonEnabled = rows.Any(row => row.Selected.IsChecked == true);
            }
        }
        if (migration?.Skipped.Count > 0)
            content.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = AppStrings.Text("SynapseImportSkipped") + "\n" + string.Join("\n", migration.Skipped) });
        replace.Checked += (_, _) => { foreach (var row in rows) row.Name.Text = row.Source; };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
            Foreground = (Brush)Application.Current.Resources["DangerBrush"] };
        content.Children.Add(error);
        dialog.Title = AppStrings.Text(fromSynapse ? "SynapseImport/Text" : "ProfileImport/Text").TrimEnd('…');
        dialog.Content = new ScrollViewer { Content = content, MaxHeight = 460 };
        dialog.PrimaryButtonText = rows.Count == 0 ? "" : AppStrings.Text("ProfileImportAction");
        dialog.CloseButtonText = AppStrings.Text(rows.Count == 0 ? "ProfileConfirm" : "Text_949856B3");
        if (fromSynapse && rows.Count > 0) dialog.DefaultButton = ContentDialogButton.Primary;
        dialog.XamlRoot = XamlRoot;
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
            { args.Cancel = true; error.Text = ex.Message; error.Visibility = Visibility.Visible; }
        };
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.Secondary && migration?.IsLocal == true) await PickSynapseFilesAsync();
        if (choice != ContentDialogResult.Primary || names is null) return;
        if (replace.IsChecked == true)
        {
            var overwritten = names.Values.Where(name => ViewModel.Profiles.ProfileNames.Contains(
                name, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (overwritten.Length > 0 && !await ConfirmRestoreAsync(
                AppStrings.Text("ProfileReplaceConfirm") + "\n\n" + string.Join("\n", overwritten))) return;
        }
        await ViewModel.Profiles.ImportSelectionAsync(imported, names, replace.IsChecked == true, Lifetime);
    }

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
