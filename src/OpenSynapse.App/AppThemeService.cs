using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Controls;
using OpenSynapse.Core.Storage;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace OpenSynapse.App;

/// <summary>
/// Shared brush instances repaint every page because all XAML references point at
/// the same brush objects. Switching theme mutates those instances instead of
/// replacing the resource dictionary, so no page reload is needed.
/// </summary>
internal static class AppThemeService
{
    private static readonly (string Key, Color Dark, Color Light)[] Palettes =
    [
        ("CanvasBrush", Color.FromArgb(255, 0x17, 0x17, 0x17), Color.FromArgb(255, 0xF3, 0xF3, 0xF3)),
        ("SurfaceBrush", Color.FromArgb(255, 0x20, 0x20, 0x20), Color.FromArgb(255, 0xFB, 0xFB, 0xFB)),
        ("SurfaceRaisedBrush", Color.FromArgb(255, 0x29, 0x29, 0x29), Color.FromArgb(255, 0xFF, 0xFF, 0xFF)),
        ("SurfaceMutedBrush", Color.FromArgb(255, 0x38, 0x38, 0x38), Color.FromArgb(255, 0xE5, 0xE5, 0xE5)),
        ("CardBrush", Color.FromArgb(255, 0x14, 0x14, 0x14), Color.FromArgb(255, 0xFF, 0xFF, 0xFF)),
        ("LineBrush", Color.FromArgb(255, 0x3A, 0x3A, 0x3A), Color.FromArgb(255, 0xD9, 0xD9, 0xD9)),
        ("LineStrongBrush", Color.FromArgb(255, 0x4C, 0x4C, 0x4C), Color.FromArgb(255, 0xC4, 0xC4, 0xC4)),
        ("DataBrush", Color.FromArgb(255, 0xF4, 0xF4, 0xF4), Color.FromArgb(255, 0x1A, 0x1A, 0x1A)),
        ("MutedBrush", Color.FromArgb(255, 0xB6, 0xB6, 0xB6), Color.FromArgb(255, 0x5D, 0x5D, 0x5D)),
    ];

    private static UISettings? _uiSettings;
    private static DispatcherQueue? _dispatcherQueue;
    private static AppThemeMode _mode = AppThemeMode.System;
    private static bool _systemIsLight;

    public static AppThemeMode Mode => _mode;
    public static bool IsLightTheme { get; private set; }
    public static event Action? ThemeChanged;

    internal static void ConfigurePicker(SegmentedControl picker, AppBehaviorSettings? settings)
    {
        picker.SetOptions(new("ThemeModeSystem/Content", Glyph: "\uE770"),
            new("ThemeModeLight/Content", Glyph: "\uE706"), new("ThemeModeDark/Content", Glyph: "\uE708"));
        picker.SelectedIndex = (int)(settings?.GetThemeMode() ?? Mode);
    }

    internal static void SaveSelection(SegmentedControl picker, AppBehaviorSettings settings)
    {
        var selected = AppThemePolicy.Normalize((AppThemeMode)picker.SelectedIndex);
        var previous = settings.GetThemeMode();
        if (selected == previous) return;
        try
        {
            settings.SetThemeMode(selected);
            settings.Save();
            SetTheme(selected);
        }
        catch
        {
            settings.SetThemeMode(previous);
            picker.SelectedIndex = (int)previous;
            SetTheme(previous);
            throw;
        }
    }

    public static void Initialize(AppThemeMode mode)
    {
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        if (_uiSettings is null)
        {
            _uiSettings = new UISettings();
            _uiSettings.ColorValuesChanged += OnSystemColorValuesChanged;
        }

        _mode = AppThemePolicy.Normalize(mode);
        _systemIsLight = ReadSystemLightTheme(_uiSettings);
        IsLightTheme = AppThemePolicy.IsLightTheme(_mode, _systemIsLight);
        ApplyPalette(IsLightTheme);
    }

    public static void SetTheme(AppThemeMode mode)
    {
        _mode = AppThemePolicy.Normalize(mode);
        if (_mode == AppThemeMode.System && _uiSettings is not null)
        {
            _systemIsLight = ReadSystemLightTheme(_uiSettings);
        }
        ApplyEffectiveTheme();
    }

    public static Color GetCanvasColor() => IsLightTheme
        ? Color.FromArgb(255, 0xF3, 0xF3, 0xF3)
        : Color.FromArgb(255, 0x17, 0x17, 0x17);

    public static Color GetSurfaceColor() => IsLightTheme
        ? Color.FromArgb(255, 0xFB, 0xFB, 0xFB)
        : Color.FromArgb(255, 0x20, 0x20, 0x20);

    public static Color GetDataColor() => IsLightTheme
        ? Color.FromArgb(255, 0x1A, 0x1A, 0x1A)
        : Color.FromArgb(255, 0xF4, 0xF4, 0xF4);

    public static Color GetHoverColor() => IsLightTheme
        ? Color.FromArgb(255, 0xE0, 0xE0, 0xE0)
        : Color.FromArgb(255, 0x38, 0x38, 0x38);

    public static Color GetPressedColor() => IsLightTheme
        ? Color.FromArgb(255, 0xD1, 0xD1, 0xD1)
        : Color.FromArgb(255, 0x4C, 0x4C, 0x4C);

    private static void ApplyEffectiveTheme()
    {
        var lightTheme = AppThemePolicy.IsLightTheme(_mode, _systemIsLight);
        if (lightTheme == IsLightTheme)
        {
            return;
        }

        IsLightTheme = lightTheme;
        ApplyPalette(lightTheme);
        ThemeChanged?.Invoke();
    }

    private static void OnSystemColorValuesChanged(UISettings sender, object args)
    {
        var dispatcher = _dispatcherQueue;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            RefreshSystemTheme();
        }
        else
        {
            dispatcher.TryEnqueue(RefreshSystemTheme);
        }
    }

    private static void RefreshSystemTheme()
    {
        if (_uiSettings is null)
        {
            return;
        }

        var systemIsLight = ReadSystemLightTheme(_uiSettings);
        if (systemIsLight == _systemIsLight)
        {
            return;
        }

        _systemIsLight = systemIsLight;
        if (_mode == AppThemeMode.System)
        {
            ApplyEffectiveTheme();
        }
    }

    private static bool ReadSystemLightTheme(UISettings settings)
    {
        var background = settings.GetColorValue(UIColorType.Background);
        var luminance = (2126 * background.R + 7152 * background.G + 722 * background.B) / 10000;
        return luminance >= 128;
    }

    private static void ApplyPalette(bool lightTheme)
    {
        var resources = Application.Current.Resources;
        foreach (var (key, dark, light) in Palettes)
        {
            if (resources[key] is SolidColorBrush brush)
            {
                brush.Color = lightTheme ? light : dark;
            }
        }
    }
}
