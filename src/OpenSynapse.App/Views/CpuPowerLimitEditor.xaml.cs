using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using Windows.System;

namespace OpenSynapse.App.Views;

public sealed partial class CpuPowerLimitEditor : UserControl
{
    public static readonly DependencyProperty EditorProperty = DependencyProperty.Register(
        nameof(Editor),
        typeof(object),
        typeof(CpuPowerLimitEditor),
        new PropertyMetadata(null, EditorChanged));

    public CpuPowerLimitEditor() => InitializeComponent();

    public object? Editor
    {
        get => GetValue(EditorProperty);
        set => SetValue(EditorProperty, value);
    }

    public CancellationToken Lifetime { get; set; }

    private static void EditorChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((CpuPowerLimitEditor)sender).EditorRoot.DataContext = args.NewValue;

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (Editor is ICpuPowerLimitEditorTarget target)
        {
            await target.ApplyCpuPowerLimitAsync(Lifetime);
        }
    }

    private async void DownloadAmdClick(object sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(CpuPowerLimitWorkspace.AmdOverClockDownloadUri));

    private async void InstallXtuClick(object sender, RoutedEventArgs e)
    {
        if (Editor is not ICpuPowerLimitEditorTarget { CanInstallXtu: true } target) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppStrings.Text("CpuXtuInstall"),
            Content = AppStrings.Text("CpuXtuInstallBody"),
            PrimaryButtonText = AppStrings.Text("CpuXtuInstall"),
            CloseButtonText = AppStrings.Text("Text_949856B3"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && ReferenceEquals(Editor, target))
            await target.InstallXtuAsync(Lifetime);
    }

    private async void InstallPawnIoClick(object sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(CpuPowerLimitWorkspace.PawnIoDownloadUri));
}
