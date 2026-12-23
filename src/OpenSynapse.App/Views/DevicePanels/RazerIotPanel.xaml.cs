using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class RazerIotPanel : UserControl
{
    private CancellationTokenSource _lifetime = new();
    private RazerIotWorkspace? _subscribed;

    public RazerIotPanel()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private RazerIotWorkspace? Model => DataContext as RazerIotWorkspace;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RenewLifetime();
        Subscribe(Model);
        UpdateVisibility();
        _ = ActivateAsync(_lifetime.Token);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _lifetime.Cancel();
        Subscribe(null);
    }

    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        _lifetime.Cancel();
        RenewLifetime();
        Subscribe(Model);
        UpdateVisibility();
    }

    private void RenewLifetime()
    {
        if (!_lifetime.IsCancellationRequested) return;
        _lifetime.Dispose();
        _lifetime = new();
    }

    private async Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (Model is not { } model) return;
        try
        {
            await model.EnsureInitializedAsync(cancellationToken);
            if (!model.HasScanned && model.CanScan && model.IotAvailability.IsReady)
                await model.ScanAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Subscribe(RazerIotWorkspace? model)
    {
        if (ReferenceEquals(_subscribed, model)) return;
        if (_subscribed is not null) _subscribed.PropertyChanged -= OnModelPropertyChanged;
        _subscribed = model;
        if (_subscribed is not null) _subscribed.PropertyChanged += OnModelPropertyChanged;
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DispatcherQueue.HasThreadAccess) UpdateVisibility();
        else _ = DispatcherQueue.TryEnqueue(UpdateVisibility);
    }

    private void UpdateVisibility()
    {
        var model = Model;
        IotControlsCard.Visibility = model?.HasConnectedIotDevices == true
            ? Visibility.Visible : Visibility.Collapsed;
        var hasAsRock = model?.HasAsRock == true;
        AsRockChannelsCard.Visibility = hasAsRock ? Visibility.Visible : Visibility.Collapsed;
        AsRockRollbackNotice.Visibility = hasAsRock ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ScanClick(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model) return;
        try
        {
            await model.ScanAsync(_lifetime.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void ConnectClick(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model ||
            sender is not FrameworkElement { DataContext: RazerIotDeviceRowViewModel row })
            return;
        try
        {
            await model.ConnectIotAsync(row, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void DisconnectClick(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model ||
            sender is not FrameworkElement { DataContext: RazerIotDeviceRowViewModel row })
            return;
        try
        {
            await model.DisconnectIotAsync(row, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private readonly SettingApplyQueue _lightingQueue = new();

    private void IotLightingLoaded(object sender, RoutedEventArgs e)
    {
        var group = (StackPanel)sender;
        group.Loaded -= IotLightingLoaded;
        new PresetLightingEdit<RazerIotDeviceRowViewModel>(_lightingQueue,
            () => group.DataContext is RazerIotDeviceRowViewModel row && Model?.ConnectedIotDevices.Contains(row) == true
                ? row : null,
            row => Model!.ApplyIotSettingsAsync(row, _lifetime.Token)).Bind(group);
    }

    private void AsRockLightingLoaded(object sender, RoutedEventArgs e)
    {
        var group = (StackPanel)sender;
        group.Loaded -= AsRockLightingLoaded;
        new PresetLightingEdit<RazerASRockChannelViewModel>(_lightingQueue,
            () => group.DataContext is RazerASRockChannelViewModel channel && Model?.AsRockChannels.Contains(channel) == true
                ? channel : null,
            channel => Model!.ApplyAsRockChannelAsync(channel, _lifetime.Token)).Bind(group);
    }
}
