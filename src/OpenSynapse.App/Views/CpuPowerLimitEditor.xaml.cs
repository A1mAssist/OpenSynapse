using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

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

    private async void InstallAmdClick(object sender, RoutedEventArgs e) => await InstallComponentAsync(ComponentKind.Amd);

    private async void InstallXtuClick(object sender, RoutedEventArgs e) => await InstallComponentAsync(ComponentKind.Xtu);

    private async Task InstallComponentAsync(ComponentKind kind)
    {
        if (Editor is not ICpuPowerLimitEditorTarget target || !(kind switch
        {
            ComponentKind.Amd => target.CanInstallAmd,
            ComponentKind.PawnIo => target.CanInstallPawnIo,
            _ => target.CanInstallXtu,
        })) return;
        if (await ConfirmInstallationAsync(XamlRoot, kind) && ReferenceEquals(Editor, target))
        {
            if (kind == ComponentKind.Amd) await target.InstallAmdAsync(Lifetime);
            else if (kind == ComponentKind.PawnIo) await target.InstallPawnIoAsync(Lifetime);
            else await target.InstallXtuAsync(Lifetime);
        }
    }

    internal static async Task<bool> ConfirmInstallationAsync(XamlRoot root, ComponentKind kind)
    {
        var key = kind switch
        {
            ComponentKind.Amd => "CpuPowerLimitAmdInstall",
            ComponentKind.PawnIo => "CpuPowerLimitPawnIoInstall",
            _ => "CpuXtuInstall",
        };
        var title = AppStrings.Text(key);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = AppStrings.Text(key + "Body"),
            PrimaryButtonText = title,
            CloseButtonText = AppStrings.Text("Text_949856B3"),
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void InstallPawnIoClick(object sender, RoutedEventArgs e) => await InstallComponentAsync(ComponentKind.PawnIo);
}
