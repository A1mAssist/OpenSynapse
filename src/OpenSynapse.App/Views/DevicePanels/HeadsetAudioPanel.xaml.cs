using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenSynapse.App.ViewModels;
using Windows.Storage.Pickers;
using Windows.System;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class HeadsetAudioPanel : UserControl
{
    private PageSections? _sections;
    public HeadsetAudioPanel()
    {
        InitializeComponent();
        InitializeAutoApply();
        InitializeLightingEdits();
        _sections = new PageSections((StackPanel)Content, "DeviceGroupAudio");
        Loaded += (_, _) => RefreshSectionContext();
        DataContextChanged += (_, _) => RefreshSectionContext();
    }

    private void RefreshSectionContext()
    {
        if (ViewModel is { } device) _sections?.SetContext(device.Connection.DevicePath);
    }

    internal CancellationToken Lifetime { get; private set; } = CancellationToken.None;

    internal MainWindow Host { get; set; } = null!;

    private UsbAccessoriesWorkspace? Accessories { get; set; }

    private RazerHeadsetAudioViewModel? ViewModel => DataContext as RazerHeadsetAudioViewModel;

#if DEBUG
    internal HeadsetAudioSession? QaSession { get; set; }
#endif
    private bool HasOperationRunner => Accessories is not null
#if DEBUG
        || QaSession is not null
#endif
        ;

    private Task RunOperationAsync(RazerHeadsetAudioViewModel target,
        Func<RazerHeadsetAudioViewModel, CancellationToken, Task> action, CancellationToken token)
    {
#if DEBUG
        if (QaSession is { } session && ReferenceEquals(session.ViewModel, target))
            return session.RunAsync(action, token);
#endif
        return Accessories?.RunHeadsetOperationAsync(target, action, token) ?? Task.CompletedTask;
    }

    internal async Task PollEqualizerAsync(Func<bool> isVisible, CancellationToken cancellationToken)
    {
        if (ViewModel is not { } viewModel || Accessories is null) return;
        bool IsCurrent() => isVisible() && Visibility == Visibility.Visible && ReferenceEquals(ViewModel, viewModel);
        await Accessories.RunHeadsetOperationAsync(
            viewModel, (vm, token) => vm.PollEqualizerAsync(IsCurrent, token), cancellationToken);
    }

    private async Task RunAsync(Func<RazerHeadsetAudioViewModel, CancellationToken, Task> action)
    {
        var target = ViewModel;
        if (target is null || !HasOperationRunner) return;
        try { await RunOperationAsync(target, action, Lifetime); }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
    }

    internal void Attach(UsbAccessoriesWorkspace accessories, CancellationToken lifetime)
    {
        Accessories = accessories;
        Lifetime = lifetime;
    }

    private async void HeadsetAudioRefreshClick(object sender, RoutedEventArgs e)
    {
#if DEBUG
        if (QaSession is not null) { await RunAsync((vm, token) => vm.LoadAsync(token)); return; }
#endif
        await (Accessories?.RefreshSelectedHeadsetAudioAsync(Lifetime) ?? Task.CompletedTask);
    }

    // SelectedIndex is bound one-way: programmatic item rebuilds must never look
    // like a user choice, and only completed gestures move the visible selection.
    private void ThxPresetComboDropDownClosed(object sender, object e)
    {
        if (sender is ComboBox combo) CommitThxPresetSelection(combo);
    }

    private void ThxPresetComboKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (sender is ComboBox { IsDropDownOpen: false } combo &&
            e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End)
        {
            CommitThxPresetSelection(combo);
        }
    }

    private void ThxPresetComboPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (sender is ComboBox { IsDropDownOpen: false } combo) CommitThxPresetSelection(combo);
    }

    private void CommitThxPresetSelection(ComboBox combo) =>
        ViewModel?.SelectThxPresetFromUser(combo.SelectedIndex);

    private async void HeadsetAudioInstallThxClick(object sender, RoutedEventArgs e) =>
        await RunAsync((vm, token) => vm.InstallThxComponentsAsync(token));

    private async void SeirenMiniInstallClick(object sender, RoutedEventArgs e) =>
        await RunAsync((vm, token) => vm.InstallSeirenMiniAsync(token));

    private async void HeadsetAudioLoadParametricEqClick(object sender, RoutedEventArgs e) =>
        await RunAsync((vm, token) => vm.LoadParametricEqAsync(token));

    private async void HeadsetAudioSwitchSeirenPresetClick(object sender, RoutedEventArgs e) =>
        await RunAsync((vm, token) => vm.ApplySeirenV3ProPresetAsync(token));

    private async void HeadsetAudioApplySeirenCustomClick(object sender, RoutedEventArgs e) =>
        await RunAsync((vm, token) => vm.ApplySeirenV3ProCustomEqAsync(token));

    private void InitializeLightingEdits()
    {
        PresetLightingEdit<RazerHeadsetAudioViewModel> Edit(Func<RazerHeadsetAudioViewModel, CancellationToken, Task> write) =>
            new(_audioApplyQueue, () => HasOperationRunner ? ViewModel : null, target =>
                RunOperationAsync(target, (vm, token) => ReferenceEquals(ViewModel, target)
                    ? write(vm, token) : Task.CompletedTask, Lifetime));

        Edit((vm, token) => vm.ApplyMatrixBrightnessAsync(token)).Bind(MatrixLightingBrightness);
        Edit((vm, token) => vm.ApplyMatrixLightingAsync(token))
            .Bind(MatrixLightingEffect, MatrixPrimaryColor, MatrixSecondaryColor, MatrixLightingDirection);
        Edit((vm, token) => vm.Lighting?.ApplyAsync(token) ?? Task.CompletedTask).Bind(HeadsetLightingInputs);
    }

    private async void HeadsetAudioApplySensaClick(object sender, RoutedEventArgs e) =>
        await RunAsync((vm, token) => vm.ApplySensaAsync(token));

    private async void HeadsetAudioApplyOutputSourceClick(object sender, RoutedEventArgs e) =>
        await RunAsync((vm, token) => vm.ApplyAudioOutputSourceAsync(token));

    private async void HeadsetAudioImportSynapseEqClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || Host is null)
        {
            return;
        }

        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".synapse4");
        Host.InitializePicker(picker);
        var file = await picker.PickSingleFileAsync();
        if (file is null || string.IsNullOrWhiteSpace(file.Path))
        {
            return;
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(file.Path, Lifetime);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            json = string.Empty;
        }

        await RunAsync(async (vm, token) =>
        {
            if (vm.TryLoadSynapseEq(json)) await vm.ApplyThxBandsAsync(token);
        });
    }

    private async void HeadsetAudioApplyThxS3BaselineClick(object sender, RoutedEventArgs e) =>
        await RunAsync((vm, token) => vm.ApplyS3BaselineAsync(token));

    private async void Mixer053EMute1Click(object sender, RoutedEventArgs e) =>
        await (ViewModel?.Mixer053E?.ToggleMute1Async(Lifetime) ?? Task.CompletedTask);

    private async void Mixer053EMute2Click(object sender, RoutedEventArgs e) =>
        await (ViewModel?.Mixer053E?.ToggleMute2Async(Lifetime) ?? Task.CompletedTask);

    private async void Mixer053EMute3Click(object sender, RoutedEventArgs e) =>
        await (ViewModel?.Mixer053E?.ToggleMute3Async(Lifetime) ?? Task.CompletedTask);

    private async void Mixer053EMute4Click(object sender, RoutedEventArgs e) =>
        await (ViewModel?.Mixer053E?.ToggleMute4Async(Lifetime) ?? Task.CompletedTask);

    private async void Mixer053EMicMuteClick(object sender, RoutedEventArgs e) =>
        await (ViewModel?.Mixer053E?.ToggleMicMuteAsync(Lifetime) ?? Task.CompletedTask);

    private async void Mixer053EApplyBrightnessClick(object sender, RoutedEventArgs e) =>
        await (ViewModel?.Mixer053E?.ApplyBrightnessAsync(Lifetime) ?? Task.CompletedTask);

    private async void Mixer053ERouteClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RazerMixer053ERouteCellViewModel cell } &&
            ViewModel?.Mixer053E is { } mixer)
        {
            await mixer.ToggleRouteAsync(cell.Input, cell.Output, Lifetime);
        }
    }

    private async void Mixer053EApplyMicEqClick(object sender, RoutedEventArgs e) =>
        await (ViewModel?.Mixer053E?.ApplyMicEqAsync(Lifetime) ?? Task.CompletedTask);
}
