using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    private async void BlackSharkApplySidetoneClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.SetSidetoneAsync(Lifetime) ?? Task.CompletedTask);

    private async void BlackSharkApplyThxClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.SetThxAsync(Lifetime) ?? Task.CompletedTask);

    private async void BlackSharkRefreshThxClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.RefreshThxAsync(Lifetime) ?? Task.CompletedTask);

    private async void BlackSharkInstallThxClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.InstallThxComponentsAsync(Lifetime) ?? Task.CompletedTask);

    private async void BlackSharkApplyAncClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.SetAncAsync(Lifetime) ?? Task.CompletedTask);

    private async void BlackSharkApplyGameChatClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.SetGameChatAsync(Lifetime) ?? Task.CompletedTask);

    private async void BlackSharkApplyEqClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.ApplySpeakerEqAsync(Lifetime) ?? Task.CompletedTask);

    private async void BlackSharkApplyMicEqClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.ApplyMicEqAsync(Lifetime) ?? Task.CompletedTask);

    private async void BlackSharkApplyHyperSpeedClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.ApplyHyperSpeedAsync(Lifetime) ?? Task.CompletedTask);

    private async void BlackSharkRefreshClick(object sender, RoutedEventArgs e) =>
        await (ViewModel.SelectedBlackShark?.LoadAsync(Lifetime) ?? Task.CompletedTask);
}
