using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class AccessoryBodyPanel : UserControl
{
    public AccessoryBodyPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => UpdateVisibility();
    }

    private RazerAccessoryBodyViewModel? Body => DataContext as RazerAccessoryBodyViewModel;

    private void UpdateVisibility() =>
        Visibility = Body is null ? Visibility.Collapsed : Visibility.Visible;

    private async void EndpointAudioRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Body?.EndpointAudio is { } audio) await audio.RefreshAsync();
    }

    private async void EndpointAudioApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.EndpointAudio is { } audio) await audio.ApplyAsync();
    }

    private async void ThermalRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Thermal is { } thermal)
        {
            await thermal.RefreshAsync(CancellationToken.None);
        }
    }

    private async void ThermalChannelApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Thermal is not { } thermal ||
            sender is not Button { Tag: RazerThermalChannelRowViewModel row })
        {
            return;
        }

        await row.ApplyAsync(CancellationToken.None);
    }

    private async void ThermalApplyLightingClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Thermal is { } thermal)
        {
            await thermal.ApplyLightingAsync(CancellationToken.None);
        }
    }

    private async void ThermalCurveKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Body?.Thermal is { } thermal)
        {
            await thermal.RefreshCurveAsync(CancellationToken.None);
        }
    }

    private async void ThermalCurveApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Thermal is { } thermal)
        {
            await thermal.ApplyCurveAsync(CancellationToken.None);
        }
    }

    private async void HapticsApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Haptics is { } haptics)
        {
            await haptics.ApplyAsync(CancellationToken.None);
        }
    }

    private async void HapticsRegionPreviewClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Haptics is not { } haptics ||
            sender is not Button { Tag: RazerHapticsRegionViewModel region })
        {
            return;
        }

        await haptics.PreviewRegionAsync(region, CancellationToken.None);
    }

    private async void SpeakerRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Speaker is { } speaker)
        {
            await speaker.RefreshAsync(CancellationToken.None);
        }
    }

    private async void SpeakerApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Speaker is { } speaker)
        {
            await speaker.ApplyAsync(CancellationToken.None);
        }
    }

    private async void EgpuRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Egpu is { } egpu)
        {
            await egpu.RefreshAsync(CancellationToken.None);
        }
    }

    private async void EgpuApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Egpu is { } egpu)
        {
            await egpu.ApplyAsync(CancellationToken.None);
        }
    }

    private async void DockRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Dock is { } dock)
        {
            await dock.RefreshAsync(CancellationToken.None);
        }
    }

    private async void DockApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Dock is { } dock)
        {
            await dock.ApplyAsync(CancellationToken.None);
        }
    }

    private async void DockPowerRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Body?.DockPower is { } dockPower)
        {
            await dockPower.RefreshAsync(CancellationToken.None);
        }
    }

    private async void DockPowerApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.DockPower is { } dockPower)
        {
            await dockPower.ApplyAsync(CancellationToken.None);
        }
    }

    private async void MonitorStandApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.MonitorStand is { } monitorStand)
        {
            await monitorStand.ApplyAsync(CancellationToken.None);
        }
    }

    private async void RaptorRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Raptor is { } raptor)
        {
            await raptor.RefreshAsync(CancellationToken.None);
        }
    }

    private async void RaptorApplyClick(object sender, RoutedEventArgs e)
    {
        if (Body?.Raptor is { } raptor)
        {
            await raptor.ApplyAsync(CancellationToken.None);
        }
    }

}
