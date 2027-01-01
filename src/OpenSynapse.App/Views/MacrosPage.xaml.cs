using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.App.Views;

public sealed partial class MacrosPage : UserControl
{
    internal MainWindow Host { get; set; } = null!;

    internal event EventHandler? OpenEditorRequested;

    private MainViewModel ViewModel => (MainViewModel)DataContext;
    private CancellationToken Lifetime => Host?.LifetimeToken ?? default;
    private bool _macroFilePickerOpen;

    public MacrosPage()
    {
        InitializeComponent();
        SettingAutoApply.Attach(MacroExecutionAutoApply, new SettingApplyQueue(),
            () => (MacroExecutionAutoApply.DataContext as MacroWorkspace)?.SelectedMacro,
            () => (MacroExecutionAutoApply.DataContext as MacroWorkspace)?.PrepareMacroExecutionAutoApply(Lifetime));
    }

    private async void CreateMacroClick(object sender, RoutedEventArgs e) =>
        await ViewModel.Macros.CreateMacroAsync(Lifetime);

    private async void RepairElevatedInputClick(object sender, RoutedEventArgs e) =>
        await ViewModel.Macros.RepairElevatedInputAsync(Lifetime);

    private async void MacroRowEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch
            {
                DataContext: MacroRowViewModel row,
                FocusState: not FocusState.Unfocused,
            } toggle)
        {
            row.Enabled = toggle.IsOn;
            await ViewModel.Macros.SaveMacroEnabledAsync(row, Lifetime);
        }
    }

    private async void CopyMacroRowClick(object sender, RoutedEventArgs e)
    {
        if (MacroRowFromSender(sender) is { } row)
        {
            ViewModel.Macros.SelectedMacro = row;
            await ViewModel.Macros.CopySelectedMacroAsync(Lifetime);
        }
    }

    private async void RenameMacroRowClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.Macros.CanManageMacros || MacroRowFromSender(sender) is not { } row)
        {
            return;
        }

        var nameBox = new TextBox
        {
            Text = row.Name,
            Header = AppStrings.Text("MacroRenameNameLabel"),
            PlaceholderText = AppStrings.Text("MacroRenameNamePlaceholder"),
            MaxLength = 64,
        };
        var dialog = new ContentDialog
        {
            Title = AppStrings.Text("MacroRenameTitle"),
            Content = nameBox,
            PrimaryButtonText = AppStrings.Text("MacroRenameSave"),
            CloseButtonText = AppStrings.Text("MacroCancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var name = nameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        await ViewModel.Macros.RenameMacroAsync(row.Id, name, Lifetime);
    }

    private async void DeleteMacroRowClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.Macros.CanManageMacros || MacroRowFromSender(sender) is not { } row)
        {
            return;
        }

        if (ViewModel.Macros.IsMacroRecording &&
            !await ViewModel.Macros.StopMacroRecordingAsync(Lifetime))
        {
            return;
        }

        if (!ReferenceEquals(ViewModel.Macros.SelectedMacro, row))
        {
            ViewModel.Macros.SelectedMacro = row;
        }

        var dialog = new ContentDialog
        {
            Title = AppStrings.Text("MacroDeleteMacroTitle"),
            Content = AppStrings.FormatText("MacroDeleteMacroMessage", row.Name),
            PrimaryButtonText = AppStrings.Text("MacroDeleteConfirm"),
            CloseButtonText = AppStrings.Text("MacroCancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.Macros.DeleteMacroAsync(row.Id, Lifetime);
        }
    }

    private async void ExportMacroRowClick(object sender, RoutedEventArgs e)
    {
        if (MacroRowFromSender(sender) is { } row)
        {
            ViewModel.Macros.SelectedMacro = row;
            await ExportSelectedMacroAsync();
        }
    }

    private async void ImportMacroClick(object sender, RoutedEventArgs e)
    {
        if (_macroFilePickerOpen || !ViewModel.Macros.CanManageMacros) return;
        var workspace = ViewModel.Macros;
        _macroFilePickerOpen = true;
        try
        {
            // The desktop picker also works when the application is elevated.
            var picker = new FileOpenPicker(Host.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            picker.FileTypeFilter.Add(".json");
            picker.FileTypeFilter.Add(".xml");
            var file = await picker.PickSingleFileAsync();
            if (file is not null && !string.IsNullOrWhiteSpace(file.Path) && !Lifetime.IsCancellationRequested)
                await workspace.ImportMacroAsync(file.Path, Lifetime);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            workspace.SetMacroRuntimeError($"{exception.Message} (0x{exception.HResult:X8})");
        }
        finally { _macroFilePickerOpen = false; }
    }

    private async void ExportSelectedMacroClick(object sender, RoutedEventArgs e) =>
        await ExportSelectedMacroAsync();

    private async Task ExportSelectedMacroAsync()
    {
        if (_macroFilePickerOpen || !ViewModel.Macros.CanManageMacros ||
            ViewModel.Macros.SelectedMacro is not { } selected)
        {
            return;
        }

        var workspace = ViewModel.Macros;
        _macroFilePickerOpen = true;
        try
        {
            var picker = new FileSavePicker(Host.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = SafeMacroFileName(selected.Name),
                DefaultFileExtension = ".json",
            };
            picker.FileTypeChoices.Add(AppStrings.Text("MacroJsonFileType"), [".json"]);
            var file = await picker.PickSaveFileAsync();
            if (file is not null && !string.IsNullOrWhiteSpace(file.Path) && !Lifetime.IsCancellationRequested)
                await workspace.ExportSelectedMacroAsync(file.Path, Lifetime);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            workspace.SetMacroRuntimeError($"{exception.Message} (0x{exception.HResult:X8})");
        }
        finally { _macroFilePickerOpen = false; }
    }

    internal List<(object Device, string Name, MacroSoftwareBinding Binding)> FindMacroBindingTargets(IEnumerable<MacroSoftwareBinding> bindings)
    {
        var targets = new List<(object Device, string Name, MacroSoftwareBinding Binding)>();
        foreach (var binding in bindings)
        {
            void Add(object device, string name, ushort productId, string instanceId)
            {
                if (productId == binding.ProductId &&
                    (string.IsNullOrWhiteSpace(binding.InstanceId) ||
                     StringComparer.OrdinalIgnoreCase.Equals(binding.InstanceId, instanceId)) &&
                    !targets.Any(target => ReferenceEquals(target.Device, device) &&
                        target.Binding.Layer == binding.Layer && target.Binding.ButtonId == binding.ButtonId))
                    targets.Add((device, name, binding));
            }
            foreach (var device in ViewModel.RazerHid.Devices)
                Add(device, device.Name, device.Connection.Definition.ProductId, device.Connection.InstanceId);
            foreach (var device in ViewModel.Accessories.KeyboardDevices)
                Add(device, device.Name, device.Connection.DisplayProductId, device.Connection.DevicePath);
            foreach (var device in ViewModel.BleDevices)
                Add(device, device.Name, device.Device.ProductId, device.Device.Id);
            foreach (var device in ViewModel.Devices.Where(device => device.ProtocolFamily == OpenSynapse.Core.Devices.DeviceProtocolFamilies.Viper))
                Add(device, device.Name, device.ProductId, device.Id);
        }
        return targets;
    }

    private void VirtualFunctionTriggersClick(object sender, RoutedEventArgs e)
    {
        var workspace = MacroExecutionAutoApply.DataContext as MacroWorkspace;
        if (workspace is null || !workspace.CanEditMacro || workspace.SelectedMacro is not { } row) return;

        var menu = new MenuFlyout();
        foreach (var key in MacroKeyCatalog.ExtendedFunctionKeys)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = key.Label,
                IsChecked = row.Definition.FindTrigger(key.Input, MacroModifierKeys.None, hyperShiftLayer: false) is not null,
            };
            AutomationProperties.SetAutomationId(item, "MacroVirtualTrigger" + key.Label);
            item.Click += async (_, _) =>
            {
                if (ReferenceEquals(row, workspace.SelectedMacro))
                    await workspace.SetVirtualFunctionTriggerAsync(key, item.IsChecked, Lifetime);
            };
            menu.Items.Add(item);
        }
        menu.ShowAt((FrameworkElement)sender);
    }

    private void ManageMacroBindingClick(object sender, RoutedEventArgs e)
    {
        var targets = FindMacroBindingTargets(ViewModel.Macros.SelectedMacro?.Definition.AllTriggers
            .Select(trigger => trigger.SoftwareBinding).OfType<MacroSoftwareBinding>() ?? []);
        if (targets.Count == 1)
        {
            Host.RequestDeviceNavigation(targets[0].Device, targets[0].Binding);
            return;
        }
        if (targets.Count == 0) { Host.RequestNavigation("devices"); return; }
        var menu = new MenuFlyout();
        foreach (var target in targets)
        {
            var item = new MenuFlyoutItem { Text = AppStrings.FormatText("MacroBindingTarget",
                target.Name, target.Binding.ButtonId,
                target.Binding.Layer == 0 ? AppStrings.Text("RazerMappingLayerNormal") : "HyperShift") };
            item.Click += (_, _) => Host.RequestDeviceNavigation(target.Device, target.Binding);
            menu.Items.Add(item);
        }
        menu.ShowAt((FrameworkElement)sender);
    }

    private void OpenMacroEditorWindowClick(object sender, RoutedEventArgs e) =>
        OpenEditorRequested?.Invoke(this, EventArgs.Empty);

    private static MacroRowViewModel? MacroRowFromSender(object sender) =>
        sender switch
        {
            MenuFlyoutItem { Tag: MacroRowViewModel row } => row,
            MenuFlyoutItem { DataContext: MacroRowViewModel row } => row,
            _ => null,
        };

    private static string SafeMacroFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name
            .Select(character => invalid.Contains(character) ? '-' : character)
            .ToArray())
            .Trim();
        return string.IsNullOrWhiteSpace(safe) ? "OpenSynapse-macro" : safe;
    }
}
