using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenSynapse.Core.Sensors;
using static OpenSynapse.Windows.Lifecycle.TaskbarStatusNative;

namespace OpenSynapse.Windows.Lifecycle;

public sealed partial class TaskbarStatusWindow
{
    private static readonly string[] BundledDisplayFonts =
    [
        Path.Combine("Assets", "Fonts", "TitilliumWeb-Regular.ttf"),
        Path.Combine("Assets", "Fonts", "TitilliumWeb-SemiBold.ttf"),
    ];
    private static readonly Lazy<bool> DisplayFontsAvailable = new(LoadDisplayFonts);
    private static bool _displayFontLogged;

    private static bool EnsureDisplayFonts() => DisplayFontsAvailable.Value;

    private static bool LoadDisplayFonts()
    {
        foreach (var relativePath in BundledDisplayFonts)
        {
            var path = Path.Combine(AppContext.BaseDirectory, relativePath);
            if (!File.Exists(path) ||
                AddFontResourceExW(path, FrPrivate, IntPtr.Zero) == 0)
            {
                return false;
            }
        }

        return true;
    }

    private void CreateFonts(StatusSurface surface)
    {
        surface.NeedsRedraw = true;
        DeleteSurfaceFonts(surface);
        var scale = ContentScale(surface);
        var bundled = EnsureDisplayFonts();
        // The bundled TTF registers as family "Titillium Web SemiBold" with a
        // Regular style; asking for "Titillium Web" + 600 makes GDI synthesize
        // bold from the Regular face.
        var useDefault = _appearance.FontFamily == TaskbarStatusAppearance.DefaultFontFamily;
        var displayFamily = useDefault && !bundled ? "Segoe UI Variable Text" : _appearance.FontFamily;
        var displayWeight = useDefault && !bundled ? FwSemibold : FwNormal;
        var fontSize = surface.Vertical ? 13 : 14;
        surface.BatteryFont = CreateFontW(
            -(int)Math.Round(fontSize * scale), 0, 0, 0, displayWeight,
            0, 0, 0, DefaultCharset, 0, 0, AntialiasedQuality, DefaultPitch,
            displayFamily);
        if (!_displayFontLogged)
        {
            _displayFontLogged = true;
            _log?.Invoke($"taskbar battery font: {displayFamily}/{displayWeight}");
        }

        surface.IconFont = CreateFontW(
            -(int)Math.Round(13 * scale), 0, 0, 0, FwNormal,
            0, 0, 0, DefaultCharset, 0, 0, AntialiasedQuality, DefaultPitch,
            "Segoe MDL2 Assets");
        if (surface.BatteryFont == IntPtr.Zero)
        {
            surface.BatteryFont = CreateFontW(
                -(int)Math.Round(fontSize * scale), 0, 0, 0, FwSemibold,
                0, 0, 0, DefaultCharset, 0, 0, AntialiasedQuality, DefaultPitch,
                "Segoe UI Variable Text");
        }

        if (surface.IconFont == IntPtr.Zero)
        {
            surface.IconFont = CreateFontW(
                -(int)Math.Round(13 * scale), 0, 0, 0, FwNormal,
                0, 0, 0, DefaultCharset, 0, 0, AntialiasedQuality, DefaultPitch,
                "Segoe UI Symbol");
        }
    }

    private void DeleteSurfaceFonts(StatusSurface surface)
    {
        DeleteFont(ref surface.BatteryFont);
        DeleteFont(ref surface.IconFont);
    }

    private int MeasureWidth(StatusSurface surface, int count)
    {
        var scale = ContentScale(surface);
        var dc = GetDC(surface.Window);
        if (dc == IntPtr.Zero) return (int)Math.Round(BaseWidthDip * scale);
        try
        {
            var width = PaddingDip * 2 * scale;
            for (var index = 0; index < count && index < _snapshot.Batteries.Count; index++)
            {
                if (index > 0) width += DeviceGapDip * scale;
                var battery = _snapshot.Batteries[index];
                if (!string.IsNullOrWhiteSpace(battery.Icon))
                {
                    width += (IconBadgeDip + BatteryIconGapDip) * scale;
                }
                width += MeasureText(
                    dc, surface.BatteryFont,
                    TaskbarStatusPolicy.FormatBattery(battery.Percent));
                if (battery.IsCharging == true)
                {
                    width += ChargingGapDip * scale + BoltWidthDip * scale;
                }
            }

            return (int)Math.Ceiling(width);
        }
        finally
        {
            ReleaseDC(surface.Window, dc);
        }
    }

    private static int MeasureText(IntPtr dc, IntPtr font, string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var previous = SelectObject(dc, font);
        try
        {
            return GetTextExtentPoint32W(dc, text, text.Length, out var size)
                ? size.Cx
                : text.Length * 7;
        }
        finally
        {
            SelectObject(dc, previous);
        }
    }

    private int MeasureTextWidth(StatusSurface surface, string text)
    {
        var dc = GetDC(surface.Window);
        if (dc == IntPtr.Zero) return text.Length * 7;
        try
        {
            return MeasureText(dc, surface.BatteryFont, text);
        }
        finally
        {
            ReleaseDC(surface.Window, dc);
        }
    }

    private void Draw(IntPtr window)
    {
        if (!_surfacesByWindow.TryGetValue(window, out var surface)) return;
        surface.NeedsRedraw = true;
        if (!GetClientRect(window, out var client) || client.Width <= 0 || client.Height <= 0) return;
        var dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return;
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = client.Width,
            Height = -client.Height, Planes = 1, BitCount = 32,
        };
        var bitmap = CreateDIBSection(dc, ref header, 0, out var bits, IntPtr.Zero, 0);
        try
        {
            if (bitmap == IntPtr.Zero) return;
            var previous = SelectObject(dc, bitmap);
            if (previous == IntPtr.Zero) return;
            try
            {
                var pixels = RenderPixels(dc, bits, client, surface);
                if (pixels is null) return;
                Marshal.Copy(pixels, 0, bits, pixels.Length);
                var size = new Size { Cx = client.Width, Cy = client.Height };
                var origin = new Point();
                var blend = new BlendFunction { ConstantAlpha = 255, AlphaFormat = 1 };
                var painted = UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size,
                    dc, ref origin, 0, ref blend, UlwAlpha);
                if (!painted && !surface.PaintFailed)
                    _log?.Invoke($"taskbar-status: alpha frame update failed ({Marshal.GetLastWin32Error()}).");
                surface.PaintFailed = !painted;
                surface.NeedsRedraw = !painted;
            }
            finally { SelectObject(dc, previous); }
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    private int[]? RenderPixels(IntPtr dc, IntPtr bits, Rect client, StatusSurface surface)
    {
        var white = new int[client.Width * client.Height];
        var pixels = new int[white.Length];
        Draw(dc, client, surface, 0xFFFFFF);
        if (!GdiFlush()) return null;
        Marshal.Copy(bits, white, 0, white.Length);
        Draw(dc, client, surface, 0);
        if (!GdiFlush()) return null;
        Marshal.Copy(bits, pixels, 0, pixels.Length);

        var rowPixels = surface.Vertical ? client.Width * VerticalRowHeight(ContentScale(surface)) : pixels.Length;
        for (var start = 0; start < pixels.Length; start += rowPixels)
        {
            var ink = PercentColor(surface, start / rowPixels);
            var end = Math.Min(start + rowPixels, pixels.Length);
            for (var i = start; i < end; i++)
                pixels[i] = ComposePixel(white[i], pixels[i], ink);
        }
        return pixels;
    }

    internal static int ComposePixel(int onWhite, int onBlack, uint ink)
    {
        var light = onWhite & 0xFFFFFF;
        var dark = onBlack & 0xFFFFFF;
        if (light == dark) return dark | (255 << 24);
        if (light == 0xFFFFFF && dark == 0) return 0;

        // Only percentage glyphs blend with the taskbar. Average the uncovered background
        // across ClearType's three channels, then premultiply the requested text color.
        static int Channels(int rgb) => (rgb >> 16) + ((rgb >> 8) & 255) + (rgb & 255);
        var alpha = 255 - Math.Max(0, (Channels(light) - Channels(dark) + 1) / 3);
        int Channel(int shift) => (((int)(ink >> shift) & 255) * alpha + 127) / 255;
        return (alpha << 24) | (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
    }

    // A vertical taskbar uses the charging color instead of an inline bolt.
    private uint PercentColor(StatusSurface surface, int row) =>
        surface.Vertical && row < _snapshot.Batteries.Count && _snapshot.Batteries[row].IsCharging == true
            ? _appearance.ResolveChargingColor(_themeDark)
            : _appearance.ResolveTextColor(_themeDark);

    private void Draw(IntPtr dc, Rect client, StatusSurface surface, uint background)
    {
        var scale = ContentScale(surface);
        // Keep the strip background transparent even when click-to-open is enabled;
        // the badge and text still receive clicks, while the gaps show the taskbar.
        var backgroundBrush = CreateSolidBrush(background);
        FillRect(dc, ref client, backgroundBrush);
        DeleteObject(backgroundBrush);
        SetBkMode(dc, Transparent);

        var count = surface.VisibleBatteryCount > 0
            ? surface.VisibleBatteryCount
            : Math.Min(_snapshot.Batteries.Count, TaskbarStatusPolicy.MaximumBatteryCount);
        if (surface.Vertical)
        {
            DrawVertical(dc, client, surface, scale, count);
        }
        else
        {
            DrawHorizontal(dc, client, surface, scale, count);
        }
    }

    private void DrawHorizontal(
        IntPtr dc,
        Rect client,
        StatusSurface surface,
        double scale,
        int count)
    {
        var x = PaddingDip * scale;
        var primary = ToColorRef(PercentColor(surface, 0));
        var previousFont = SelectObject(dc, surface.BatteryFont);
        try
        {
            for (var index = 0; index < count && index < _snapshot.Batteries.Count; index++)
            {
                var battery = _snapshot.Batteries[index];
                if (index > 0) x += DeviceGapDip * scale;
                if (!string.IsNullOrWhiteSpace(battery.Icon))
                {
                    DrawIconBadge(
                        dc, x, client.Height, scale, battery.Icon, surface.IconFont);
                    x += (IconBadgeDip + BatteryIconGapDip) * scale;
                }

                var percent = TaskbarStatusPolicy.FormatBattery(battery.Percent);
                SetTextColor(dc, primary);
                var batteryWidth = MeasureText(dc, surface.BatteryFont, percent);
                var batteryRect = new Rect
                {
                    Left = (int)Math.Round(x),
                    Top = 0,
                    Right = (int)Math.Round(x + batteryWidth + 2),
                    Bottom = client.Bottom,
                };
                DrawTextW(
                    dc, percent, percent.Length, ref batteryRect,
                    DtSingleLine | DtVCenter | DtNoPrefix);
                x += batteryWidth;

                if (battery.IsCharging == true)
                {
                    x += ChargingGapDip * scale;
                    var boltTop = (client.Height - BoltHeightDip * scale) / 2;
                    DrawBolt(dc, x, boltTop, scale);
                    x += BoltWidthDip * scale;
                }
            }
        }
        finally
        {
            SelectObject(dc, previousFont);
        }
    }

    private void DrawVertical(
        IntPtr dc,
        Rect client,
        StatusSurface surface,
        double scale,
        int count)
    {
        var rowHeight = VerticalRowHeight(scale);
        var padding = VerticalPaddingDip * scale;
        var previousFont = SelectObject(dc, surface.BatteryFont);
        try
        {
            for (var index = 0; index < count && index < _snapshot.Batteries.Count; index++)
            {
                var battery = _snapshot.Batteries[index];
                var top = index * rowHeight;
                var bottom = top + rowHeight;
                var percent = TaskbarStatusPolicy.FormatBattery(battery.Percent);
                SetTextColor(dc, ToColorRef(PercentColor(surface, index)));
                var textRect = new Rect
                {
                    Left = (int)Math.Round(padding),
                    Top = top,
                    Right = (int)Math.Round(client.Right - padding),
                    Bottom = bottom,
                };
                DrawTextW(
                    dc, percent, percent.Length, ref textRect,
                    DtSingleLine | DtVCenter | DtCenter | DtNoPrefix);
            }
        }
        finally
        {
            SelectObject(dc, previousFont);
        }
    }

    private void DrawIconBadge(
        IntPtr dc,
        double x,
        int height,
        double scale,
        string glyph,
        IntPtr iconFont)
    {
        var size = IconBadgeDip * scale;
        var left = (int)Math.Round(x);
        var top = (int)Math.Round((height - size) / 2);
        var right = (int)Math.Round(x + size);
        var bottom = (int)Math.Round(top + size);
        var radius = (int)Math.Round(IconBadgeRadiusDip * 2 * scale);
        var background = ToColorRef(_appearance.ResolveAccentBackground(_themeDark));
        var foreground = ToColorRef(_appearance.ResolveAccentColor(_themeDark));

        var brush = CreateSolidBrush(background);
        var previousBrush = SelectObject(dc, brush);
        var previousPen = SelectObject(dc, GetStockObject(NullPen));
        try
        {
            RoundRect(dc, left, top, right, bottom, radius, radius);
        }
        finally
        {
            SelectObject(dc, previousPen);
            SelectObject(dc, previousBrush);
            DeleteObject(brush);
        }

        SetTextColor(dc, foreground);
        var previousFont = SelectObject(dc, iconFont);
        try
        {
            var iconRect = new Rect { Left = left, Top = top, Right = right, Bottom = bottom };
            DrawTextW(
                dc,
                glyph,
                glyph.Length,
                ref iconRect,
                DtSingleLine | DtVCenter | DtCenter | DtNoPrefix);
        }
        finally
        {
            SelectObject(dc, previousFont);
        }
    }

    private void DrawBolt(IntPtr dc, double x, double top, double scale)
    {
        // Same 7 x 12 path as the settings preview.
        Point Vertex(int dx, int dy) => new()
        {
            X = (int)Math.Round(x + dx * scale),
            Y = (int)Math.Round(top + dy * scale),
        };
        Point[] points = [Vertex(4, 0), Vertex(0, 7), Vertex(3, 7), Vertex(2, 12), Vertex(7, 4), Vertex(4, 4)];
        var brush = CreateSolidBrush(ToColorRef(_appearance.ResolveChargingColor(_themeDark)));
        var previousBrush = SelectObject(dc, brush);
        var previousPen = SelectObject(dc, GetStockObject(NullPen));
        try
        {
            Polygon(dc, points, points.Length);
        }
        finally
        {
            SelectObject(dc, previousPen);
            SelectObject(dc, previousBrush);
            DeleteObject(brush);
        }
    }

    private IntPtr HostWindowProcedure(
        IntPtr window, uint message, UIntPtr wParam, IntPtr lParam)
    {
        if (message == _taskbarCreatedMessage)
        {
            DestroyAllSurfaces();
            EnsureAttached();
            return IntPtr.Zero;
        }

        switch (message)
        {
            case WmTimer:
                EnsureAttached();
                return IntPtr.Zero;
            case WmDisplayChange:
            case WmDpiChanged:
                ResetLayouts();
                EnsureAttached();
                return IntPtr.Zero;
            case WmSettingChange:
                var setting = lParam == IntPtr.Zero
                    ? null
                    : Marshal.PtrToStringUni(lParam);
                if (setting is null or "TraySettings" or "ImmersiveColorSet")
                {
                    _themeDark = ReadThemeDark();
                    ResetLayouts();
                    EnsureAttached();
                }
                return IntPtr.Zero;
            case WmThemeChanged:
                _themeDark = ReadThemeDark();
                ResetLayouts();
                EnsureAttached();
                return IntPtr.Zero;
            default:
                return DefWindowProcW(window, message, wParam, lParam);
        }
    }

    private IntPtr StatusWindowProcedure(
        IntPtr window, uint message, UIntPtr wParam, IntPtr lParam)
    {
        if (!_surfacesByWindow.TryGetValue(window, out var surface))
        {
            return DefWindowProcW(window, message, wParam, lParam);
        }

        switch (message)
        {
            case WmMouseActivate:
                return new IntPtr(MaNoActivate);
            case WmSetCursor when _clickEnabled:
                SetCursor(LoadCursorW(IntPtr.Zero, (IntPtr)IdcHand));
                return new IntPtr(1);
            case WmLButtonDown when _clickEnabled:
                _pressedWindow = window;
                SetCapture(window);
                return IntPtr.Zero;
            case WmLButtonUp:
                var pressed = _pressedWindow == window;
                _pressedWindow = IntPtr.Zero;
                if (pressed) ReleaseCapture();
                var x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                var y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                if (pressed && _clickEnabled && _contentAvailable && !_disposed &&
                    GetClientRect(window, out var client) &&
                    x >= 0 && y >= 0 && x < client.Right && y < client.Bottom)
                    _showRequested?.Invoke();
                return IntPtr.Zero;
            case WmCaptureChanged:
                _pressedWindow = IntPtr.Zero;
                return IntPtr.Zero;
            case WmEraseBkgnd:
                return new IntPtr(1);
            case WmPaint:
                ValidateRect(window, IntPtr.Zero);
                return IntPtr.Zero;
            case WmPrintClient:
                if (GetClientRect(window, out var printClient))
                {
                    // A supplied print DC has no taskbar behind it. Use the preview backdrop.
                    Draw(
                        new IntPtr(unchecked((long)wParam.ToUInt64())),
                        printClient,
                        surface,
                        _themeDark ? 0x202020u : 0xF3F3F3u);
                }
                return IntPtr.Zero;
            case WmDpiChanged:
            case WmDpiChangedAfterParent:
                var parent = GetParent(window);
                surface.Dpi = (int)GetDpiForWindow(parent != IntPtr.Zero ? parent : window);
                if (surface.Dpi <= 0) surface.Dpi = 96;
                CreateFonts(surface);
                surface.LastRect = default;
                RepositionAndShow(surface);
                return IntPtr.Zero;
            case WmDisplayChange:
            case WmSettingChange:
            case WmThemeChanged:
                _themeDark = ReadThemeDark();
                surface.LastRect = default;
                RepositionAndShow(surface);
                return IntPtr.Zero;
            default:
                return DefWindowProcW(window, message, wParam, lParam);
        }
    }

    public static bool ReadThemeDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is not int value || value == 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return true;
        }
    }

    private static void DeleteFont(ref IntPtr font)
    {
        if (font == IntPtr.Zero) return;
        DeleteObject(font);
        font = IntPtr.Zero;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);
}
