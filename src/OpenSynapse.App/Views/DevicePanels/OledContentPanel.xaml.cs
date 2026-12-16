using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class OledContentPanel : UserControl
{
    public OledContentPanel()
    {
        InitializeComponent();
    }

    public Action<object>? InitializePicker { get; set; }

    private OledContentViewModel? Model => DataContext as OledContentViewModel;

    private async void ChooseFileClick(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model) return;
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            ViewMode = PickerViewMode.Thumbnail,
        };
        foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff" })
            picker.FileTypeFilter.Add(extension);
        if (InitializePicker is { } initialize)
        {
            initialize(picker);
        }
        else
        {
            var handle = GetForegroundWindow();
            if (handle != nint.Zero)
                WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
        }
        try
        {
            var file = await picker.PickSingleFileAsync();
            if (file is not null)
                await model.LoadSelectedFileAsync(file);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"OLED picker failed: {exception.Message}");
        }
    }

    private async void UploadClick(object sender, RoutedEventArgs e)
    {
        if (Model is { } model)
            await model.UploadAsync(CancellationToken.None);
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
}
