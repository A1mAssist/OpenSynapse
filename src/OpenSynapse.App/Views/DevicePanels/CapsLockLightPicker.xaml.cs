using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Lighting;
using Windows.UI;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class CapsLockLightPicker : UserControl
{
    private string? _instanceId;
    private string? _editingColor;
    private SettingAutoApply _apply = null!;

    public CapsLockLightPicker()
    {
        InitializeComponent();
        Done.Click += (_, _) => Colors.Hide();
    }

    private static OpenSynapse.Windows.Devices.RazerHidDeviceConnection? Target(object? context) => context switch
    {
        RazerHidDeviceViewModel hid => hid.Connection,
        RazerKeyboardViewModel keyboard => keyboard.StudioConnection,
        _ => null,
    };

    internal static bool Supports(object? context) => Target(context) is { } target && CapsLockOverlay.Index(target) >= 0;

    internal void Attach(SettingApplyQueue queue, Func<CapsLockLightSettings?> settings, Func<CancellationToken> token)
    {
        _apply = SettingAutoApply.Attach(CapsLight, queue, () => _instanceId, () =>
        {
            if (_instanceId is not { } id || settings() is not { } owner || Mode.SelectedIndex < 0) return null;
            var draft = Draft();
            if (draft == owner.Get(id) && !owner.IsSaving) return null;
            return async () =>
            {
                var before = Draft();
                var saved = false;
                try { saved = await owner.SaveAsync(id, draft, token()); }
                finally
                {
                    if (_instanceId == id && Draft() == before && !Mode.IsDropDownOpen) Show(owner.Get(id));
                }
                return saved ? null : AppStrings.Text("CapsLockLightSaveFailed");
            };
        });
        DataContextChanged += (_, _) => Refresh();
        Loaded += (_, _) => Refresh();

        void Refresh()
        {
            _editingColor = null;
            if (Colors.IsOpen) Colors.Hide();
            _instanceId = null;
            Visibility = Visibility.Collapsed;
            if (Target(DataContext) is not { } target || CapsLockOverlay.Index(target) < 0 || settings() is not { } owner) return;
            _instanceId = target.InstanceId;
            Mode.ItemsSource = AppStrings.Texts("CapsLockLightFollow", "CapsLockLightDark", "CapsLockLightSolid");
            Show(owner.Get(_instanceId));
            Visibility = Visibility.Visible;
        }
    }

    private CapsLockLight Draft() => new((CapsLockLightMode)Mode.SelectedIndex,
        Swatch.Color.R, Swatch.Color.G, Swatch.Color.B);

    private void Show(CapsLockLight light)
    {
        Mode.SelectedIndex = (int)light.Mode;
        ShowColor(Color.FromArgb(255, light.Red, light.Green, light.Blue));
    }

    private void ShowColor(Color color)
    {
        Swatch.Color = color;
        Hex.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        AutomationProperties.SetName(ColorButton, $"{AppStrings.Text("CapsLockLightSolid")} {Hex.Text}");
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs args) =>
        ColorButton.Visibility = Mode.SelectedIndex == (int)CapsLockLightMode.Solid ? Visibility.Visible : Visibility.Collapsed;

    private void ColorOpened(object sender, object args)
    {
        Done.Content = AppStrings.Text("LightingStudioDone");
        _editingColor = _instanceId;
        Picker.Color = Swatch.Color;
    }

    private void ColorClosed(object sender, object args)
    {
        if (_editingColor is null || _editingColor != _instanceId || Picker.Color == Swatch.Color) return;
        ShowColor(Picker.Color);
        _apply.CommitEdit();
    }
}
