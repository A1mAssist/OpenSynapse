using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed class WirelessArgbLedViewModel : INotifyPropertyChanged
{
    private readonly Action<WirelessArgbLedViewModel>? _changed;
    private Color _color;

    internal WirelessArgbLedViewModel(
        byte index,
        Color color,
        Action<WirelessArgbLedViewModel>? changed = null)
    {
        Index = index;
        _color = color;
        _changed = changed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public byte Index { get; }
    public string Label => AppStrings.FormatText("RazerArgbLedLabel", Index + 1);
    public Color Color
    {
        get => _color;
        set
        {
            if (_color == value) return;
            _color = value;
            PropertyChanged?.Invoke(this, new(nameof(Color)));
            PropertyChanged?.Invoke(this, new(nameof(Brush)));
            _changed?.Invoke(this);
        }
    }
    public Brush Brush => new SolidColorBrush(Color);
    public void RefreshLocalization() =>
        PropertyChanged?.Invoke(this, new(string.Empty));
}

public sealed class WirelessArgbPortViewModel : INotifyPropertyChanged
{
    private readonly Color _defaultColor;
    private readonly Color[] _colors = new Color[RazerWirelessArgbProtocol.MaxColorsPerPort];
    private Color _color;
    private int _ledCount;
    private bool _loading;

    internal WirelessArgbPortViewModel(
        byte index,
        Color color)
    {
        Index = index;
        _color = color;
        _defaultColor = color;
        Array.Fill(_colors, color);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal Action<WirelessArgbPortViewModel>? Changed { get; set; }
    public byte Index { get; }
    public string Label => AppStrings.FormatText("RazerWirelessArgbPortLabel", Index + 1);
    public double MaxLedCount => RazerWirelessArgbProtocol.MaxColorsPerPort;
    public ObservableCollection<WirelessArgbLedViewModel> Leds { get; } = new();

    /// <summary>Used by the single-color fallback when LED counts are unavailable.</summary>
    public Color Color
    {
        get => _color;
        set
        {
            if (_color == value) return;
            _color = value;
            PropertyChanged?.Invoke(this, new(nameof(Color)));
        }
    }

    public int LedCount
    {
        get => _ledCount;
        set
        {
            var clamped = Math.Clamp(value, 0, RazerWirelessArgbProtocol.MaxColorsPerPort);
            if (_ledCount == clamped) return;
            _ledCount = clamped;
            RebuildLeds();
            PropertyChanged?.Invoke(this, new(nameof(LedCount)));
            if (!_loading) Changed?.Invoke(this);
        }
    }

    internal void Load(ReadOnlySpan<Color> colors, int count)
    {
        _loading = true;
        try
        {
            Array.Fill(_colors, _defaultColor);
            var copy = Math.Min(
                count,
                Math.Min(colors.Length, RazerWirelessArgbProtocol.MaxColorsPerPort));
            for (var index = 0; index < copy; index++) _colors[index] = colors[index];
            _ledCount = Math.Clamp(count, 0, RazerWirelessArgbProtocol.MaxColorsPerPort);
            RebuildLeds();
            PropertyChanged?.Invoke(this, new(nameof(LedCount)));
        }
        finally
        {
            _loading = false;
        }
    }

    internal Color[] GetColors(int count)
    {
        var result = new Color[count];
        Array.Copy(_colors, result, Math.Min(count, _colors.Length));
        return result;
    }

    internal Color GetColor(int index) =>
        (uint)index < RazerWirelessArgbProtocol.MaxColorsPerPort ? _colors[index] : _defaultColor;

    internal void Fill(Color color)
    {
        for (var index = 0; index < Leds.Count; index++) Leds[index].Color = color;
    }

    public void RefreshLocalization()
    {
        PropertyChanged?.Invoke(this, new(string.Empty));
        foreach (var led in Leds) led.RefreshLocalization();
    }

    private void RebuildLeds()
    {
        Leds.Clear();
        for (var index = 0; index < _ledCount; index++)
        {
            Leds.Add(new WirelessArgbLedViewModel((byte)index, _colors[index], OnLedChanged));
        }
    }

    private void OnLedChanged(WirelessArgbLedViewModel led)
    {
        _colors[led.Index] = led.Color;
        if (!_loading) Changed?.Invoke(this);
    }
}

public sealed partial class RazerChromaViewModel
{
    private const int WirelessStripLayout = 0;
    private const int WirelessFanLayout = 1;
    private RazerWirelessArgbService? _wirelessArgb;
    private RazerWirelessArgbConnection? _wirelessArgbConnection;
    private bool _wirelessArgbCountsKnown;
    private bool _wirelessArgbAdvancedSupported;
    private Color[]? _lastValidWirelessSimpleColors;
    private int _selectedWirelessArgbLayoutIndex;
    private int _selectedWirelessArgbPortIndex;
    private int _selectedWirelessArgbLedIndex;
    private bool _wirelessLoading;
    private readonly int[][] _wirelessCounts = [new int[3], new int[3]];
    private readonly bool[] _wirelessLayoutInitialized = [false, false];
    private readonly Color[][][] _wirelessColors = CreateWirelessColorLayouts();

    public ObservableCollection<WirelessArgbPortViewModel> WirelessArgbPorts { get; } =
        new()
        {
            new(0, Color.FromArgb(255, 255, 0, 0)),
            new(1, Color.FromArgb(255, 0, 255, 0)),
            new(2, Color.FromArgb(255, 0, 0, 255)),
        };

    public Visibility WirelessArgbVisibility =>
        _wirelessArgbConnection is not null &&
        (!_wirelessArgbCountsKnown || _wirelessArgbAdvancedSupported)
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility WirelessArgbAdvancedVisibility =>
        _wirelessArgbConnection is not null && _wirelessArgbAdvancedSupported
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility WirelessArgbSimpleVisibility =>
        _wirelessArgbConnection is not null &&
        !_wirelessArgbAdvancedSupported &&
        !_wirelessArgbCountsKnown
            ? Visibility.Visible
            : Visibility.Collapsed;
    public bool CanApplyWirelessArgb =>
        !IsBusy &&
        _wirelessArgbConnection is not null &&
        (_wirelessArgbAdvancedSupported
            ? _wirelessLayoutInitialized[_selectedWirelessArgbLayoutIndex]
            : !_wirelessArgbCountsKnown);
    public IReadOnlyList<string> WirelessArgbLayoutOptions =>
        [
            AppStrings.Text("RazerWirelessArgbLayoutStrip"),
            AppStrings.Text("RazerWirelessArgbLayoutFan"),
        ];

    public int SelectedWirelessArgbLayoutIndex
    {
        get => _selectedWirelessArgbLayoutIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, 1);
            if (_selectedWirelessArgbLayoutIndex == clamped) return;
            SyncWirelessLayoutFromPorts();
            _selectedWirelessArgbLayoutIndex = clamped;
            LoadWirelessLayoutIntoPorts(clamped);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApplyWirelessArgb));
            OnPropertyChanged(nameof(SelectedWirelessArgbLedColor));
        }
    }

    public Color SelectedWirelessArgbLedColor
    {
        get
        {
            if (_selectedWirelessArgbPortIndex >= 0 &&
                _selectedWirelessArgbPortIndex < WirelessArgbPorts.Count)
            {
                var port = WirelessArgbPorts[_selectedWirelessArgbPortIndex];
                if ((uint)_selectedWirelessArgbLedIndex < (uint)port.Leds.Count)
                {
                    return port.Leds[_selectedWirelessArgbLedIndex].Color;
                }

                return port.Color;
            }

            return Color.FromArgb(255, 0, 0, 0);
        }
        set
        {
            if (_wirelessLoading ||
                _selectedWirelessArgbPortIndex < 0 ||
                _selectedWirelessArgbPortIndex >= WirelessArgbPorts.Count)
            {
                return;
            }

            var port = WirelessArgbPorts[_selectedWirelessArgbPortIndex];
            if ((uint)_selectedWirelessArgbLedIndex < (uint)port.Leds.Count)
            {
                port.Leds[_selectedWirelessArgbLedIndex].Color = value;
                OnPropertyChanged();
            }
            else
            {
                port.Color = value;
                OnPropertyChanged();
            }
        }
    }

    private async Task LoadWirelessArgbAsync(CancellationToken cancellationToken)
    {
        if (!RazerChromaStandardService.IsWirelessArgbProduct(_connection.ProductId)) return;

        foreach (var port in WirelessArgbPorts) port.Changed = OnWirelessPortChanged;
        _wirelessArgb ??= new(_diagnostic);
        _wirelessArgbConnection = await RazerWirelessArgbService.FindAsync(
            _connection,
            _diagnostic,
            cancellationToken);
        _wirelessArgbCountsKnown = false;
        _wirelessArgbAdvancedSupported = false;
        if (_wirelessArgbConnection is { } connection)
        {
            int[]? counts = null;
            try
            {
                counts = await _wirelessArgb.ReadLedCountsAsync(connection, cancellationToken);
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or InvalidOperationException or
                    NotSupportedException or TimeoutException or UnauthorizedAccessException or
                    System.ComponentModel.Win32Exception or ArgumentException)
            {
                _diagnostic?.Invoke(
                    $"wireless-argb LED count query unavailable: {exception.Message}");
            }

            _wirelessArgbCountsKnown = counts is { Length: 3 };
            _wirelessArgbAdvancedSupported =
                counts is { Length: 3 } && counts.Any(count => count > 0);
            if (_wirelessArgbAdvancedSupported)
            {
                InitializeWirelessLayouts(counts!, null);
                _selectedWirelessArgbLayoutIndex = WirelessStripLayout;
                LoadWirelessLayoutIntoPorts(_selectedWirelessArgbLayoutIndex);
            }
        }

        OnPropertyChanged(nameof(WirelessArgbVisibility));
        OnPropertyChanged(nameof(WirelessArgbAdvancedVisibility));
        OnPropertyChanged(nameof(WirelessArgbSimpleVisibility));
        OnPropertyChanged(nameof(WirelessArgbLayoutOptions));
        OnPropertyChanged(nameof(SelectedWirelessArgbLayoutIndex));
        OnPropertyChanged(nameof(SelectedWirelessArgbLedColor));
        OnPropertyChanged(nameof(CanApplyWirelessArgb));
    }

    [ProfileSetting("chroma.wireless-argb", DeviceCategory.Lighting)]
    public async Task ApplyWirelessArgbAsync(CancellationToken cancellationToken = default)
    {
        if (_wirelessArgbConnection is not { } connection ||
            _wirelessArgb is not { } service ||
            !BeginOperation())
        {
            return;
        }

        var previousLayoutIndex = _selectedWirelessArgbLayoutIndex;
        var previousCounts = _wirelessCounts
            .Select(counts => counts.ToArray())
            .ToArray();
        var previousColors = _wirelessColors
            .Select(layout => layout.Select(port => port.ToArray()).ToArray())
            .ToArray();
        var previousInitialized = _wirelessLayoutInitialized.ToArray();
        var previousSimpleColors = WirelessArgbPorts.Select(port => port.Color).ToArray();
        var previousValidSimpleColors = _lastValidWirelessSimpleColors?.ToArray();
        service.TryGetLastValidLayout(connection, out var previousValidLayout);
        RazerChromaStandardState? previousEffect = null;

        var wroteCustomMode = false;
        var layoutWriteAttempted = false;
        var simpleWriteAttempted = false;
        try
        {
            try
            {
                previousEffect = await OpenService().ReadStateAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                _diagnostic?.Invoke($"wireless-argb previous effect unavailable: {exception.Message}");
            }

            if (_wirelessArgbAdvancedSupported)
            {
                SyncWirelessLayoutFromPorts();
                var counts = _wirelessCounts[_selectedWirelessArgbLayoutIndex].ToArray();
                var frames = BuildWirelessFrames(_selectedWirelessArgbLayoutIndex, counts);
                await OpenService().SetCustomFrameModeAsync(cancellationToken).ConfigureAwait(false);
                wroteCustomMode = true;
                layoutWriteAttempted = true;
                await service.ApplyLayoutAsync(connection, counts, frames, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await OpenService().SetCustomFrameModeAsync(cancellationToken).ConfigureAwait(false);
                wroteCustomMode = true;
                simpleWriteAttempted = true;
                foreach (var port in WirelessArgbPorts)
                {
                    await service.SetPortColorAsync(
                        connection,
                        port.Index,
                        new RazerHidColor(port.Color.R, port.Color.G, port.Color.B),
                        cancellationToken).ConfigureAwait(false);
                }
            }

            var layout = BuildWirelessProfileLayout();
            if (!await PeripheralProfileStore.SaveAsync(
                    _getProfile?.Invoke(),
                    _saveProfile,
                    ProfileDeviceKey,
                    device =>
                    {
                        device.Chroma ??= new ChromaProfileSettings();
                        device.Chroma.WirelessArgb ??= new ChromaWirelessArgbProfileSettings();
                        device.Chroma.WirelessArgb.CustomFrameActive = true;
                        device.Chroma.WirelessArgb.IsStripMode =
                            _selectedWirelessArgbLayoutIndex == WirelessStripLayout;
                        if (_selectedWirelessArgbLayoutIndex == WirelessStripLayout)
                        {
                            device.Chroma.WirelessArgb.Strip = layout;
                        }
                        else
                        {
                            device.Chroma.WirelessArgb.Fan = layout;
                        }
                    },
                    cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }

            if (!_wirelessArgbAdvancedSupported)
            {
                _lastValidWirelessSimpleColors = WirelessArgbPorts
                    .Select(port => port.Color)
                    .ToArray();
            }

            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (layoutWriteAttempted || simpleWriteAttempted)
            {
                await RestoreWirelessSnapshotAsync(
                    connection,
                    service,
                    previousLayoutIndex,
                    previousCounts,
                    previousColors,
                    previousInitialized,
                    previousValidLayout,
                    previousSimpleColors,
                    previousValidSimpleColors,
                    previousEffect).ConfigureAwait(false);
            }
            else if (wroteCustomMode)
            {
                await RestoreWirelessEffectAsync(previousEffect).ConfigureAwait(false);
            }

            OperationStatusText = string.Empty;
        }
        catch (Exception exception) when (exception is OperationCanceledException || IsExpectedException(exception))
        {
            if (layoutWriteAttempted || simpleWriteAttempted)
            {
                await RestoreWirelessSnapshotAsync(
                    connection,
                    service,
                    previousLayoutIndex,
                    previousCounts,
                    previousColors,
                    previousInitialized,
                    previousValidLayout,
                    previousSimpleColors,
                    previousValidSimpleColors,
                    previousEffect).ConfigureAwait(false);
            }
            else if (wroteCustomMode)
            {
                await RestoreWirelessEffectAsync(previousEffect).ConfigureAwait(false);
            }

            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanApplyWirelessArgb));
        }
    }

    public void SelectWirelessArgbLed(WirelessArgbLedViewModel led)
    {
        ArgumentNullException.ThrowIfNull(led);
        for (var portIndex = 0; portIndex < WirelessArgbPorts.Count; portIndex++)
        {
            var port = WirelessArgbPorts[portIndex];
            if (!port.Leds.Contains(led)) continue;
            _selectedWirelessArgbPortIndex = portIndex;
            _selectedWirelessArgbLedIndex = led.Index;
            OnPropertyChanged(nameof(SelectedWirelessArgbLedColor));
            return;
        }
    }

    public void FillWirelessArgbPort()
    {
        if (_selectedWirelessArgbPortIndex >= 0 &&
            _selectedWirelessArgbPortIndex < WirelessArgbPorts.Count)
        {
            WirelessArgbPorts[_selectedWirelessArgbPortIndex].Fill(SelectedWirelessArgbLedColor);
            OnPropertyChanged(nameof(SelectedWirelessArgbLedColor));
        }
    }

    public void ClearWirelessArgbPort()
    {
        if (_selectedWirelessArgbPortIndex >= 0 &&
            _selectedWirelessArgbPortIndex < WirelessArgbPorts.Count)
        {
            WirelessArgbPorts[_selectedWirelessArgbPortIndex].Fill(
                Color.FromArgb(255, 0, 0, 0));
            OnPropertyChanged(nameof(SelectedWirelessArgbLedColor));
        }
    }

    private async Task RestoreWirelessProfileAsync(
        ProfileDocument document,
        DeviceDescriptor descriptor,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken)
    {
        if (_wirelessArgbConnection is not { } connection ||
            _wirelessArgb is not { } service)
        {
            return;
        }

        var settings = ProfileResolver.ResolveWithDeviceKey(
            document,
            descriptor,
            powerSource,
            ProfileDeviceKey).Chroma.WirelessArgb;
        if (settings is null) return;
        if (settings.Strip is null && settings.Fan is null) return;
        if (settings.CustomFrameActive == false)
        {
            LoadWirelessProfileUiWithoutApplying(settings);
            return;
        }

        var requested = settings.IsStripMode == false ? WirelessFanLayout : WirelessStripLayout;
        var fallback = requested == WirelessStripLayout ? WirelessFanLayout : WirelessStripLayout;
        var layoutIndex = requested;
        var layout = layoutIndex == WirelessStripLayout ? settings.Strip : settings.Fan;
        if (layout is null)
        {
            // Profiles saved before both shape slots existed may only contain the
            // other slot. Use it, but never silently substitute another slot when
            // the requested slot exists and is malformed.
            layoutIndex = fallback;
            layout = fallback == WirelessStripLayout ? settings.Strip : settings.Fan;
            if (layout is null) return;
        }

        if (_wirelessArgbAdvancedSupported &&
            TryValidateWirelessAdvancedLayout(layout, out var counts))
        {
            await RestoreWirelessAdvancedProfileCoreAsync(
                connection,
                service,
                settings,
                layoutIndex,
                counts,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (TryDecodeWirelessSimpleLayout(layout, out var colors))
        {
            if (_wirelessArgbAdvancedSupported)
            {
                var currentCounts = _wirelessCounts[layoutIndex].ToArray();
                if (currentCounts.Any(count => count > 0))
                {
                    var expanded = ExpandWirelessSimpleLayout(colors, currentCounts);
                    if (TryValidateWirelessAdvancedLayout(expanded, out var expandedCounts))
                    {
                        var effective = new ChromaWirelessArgbProfileSettings
                        {
                            CustomFrameActive = true,
                            IsStripMode = settings.IsStripMode,
                            Strip = layoutIndex == WirelessStripLayout ? expanded : settings.Strip,
                            Fan = layoutIndex == WirelessFanLayout ? expanded : settings.Fan,
                        };
                        await RestoreWirelessAdvancedProfileCoreAsync(
                            connection,
                            service,
                            effective,
                            layoutIndex,
                            expandedCounts,
                            cancellationToken).ConfigureAwait(false);
                        return;
                    }
                }
            }

            await RestoreWirelessSimpleProfileCoreAsync(
                connection,
                service,
                layoutIndex,
                colors,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var shape = layoutIndex == WirelessStripLayout ? "strip" : "fan";
        throw new InvalidDataException(_wirelessArgbAdvancedSupported
            ? $"The saved wireless ARGB {shape} layout is incomplete or invalid."
            : $"The saved wireless ARGB {shape} layout needs a complete single-color fallback while LED counts are unavailable.");
    }

    private void LoadWirelessProfileUiWithoutApplying(ChromaWirelessArgbProfileSettings settings)
    {
        var requested = settings.IsStripMode == false ? WirelessFanLayout : WirelessStripLayout;
        var fallback = requested == WirelessStripLayout ? WirelessFanLayout : WirelessStripLayout;
        if (_wirelessArgbAdvancedSupported)
        {
            var deviceCounts = _wirelessCounts.Select(counts => counts.ToArray()).ToArray();
            var initialized = new bool[2];
            for (var layoutIndex = 0; layoutIndex < 2; layoutIndex++)
            {
                var saved = layoutIndex == WirelessStripLayout ? settings.Strip : settings.Fan;
                if (saved is null) continue;
                if (TryValidateWirelessAdvancedLayout(saved, out var counts))
                {
                    InitializeWirelessLayout(layoutIndex, counts, saved);
                    initialized[layoutIndex] = true;
                }
                else if (TryDecodeWirelessSimpleLayout(saved, out var colors) &&
                    deviceCounts[layoutIndex].Any(count => count > 0))
                {
                    var expanded = ExpandWirelessSimpleLayout(colors, deviceCounts[layoutIndex]);
                    if (TryValidateWirelessAdvancedLayout(expanded, out var expandedCounts))
                    {
                        InitializeWirelessLayout(layoutIndex, expandedCounts, expanded);
                        initialized[layoutIndex] = true;
                    }
                }
            }

            var selected = initialized[requested]
                ? requested
                : initialized[fallback] ? fallback : -1;
            if (selected < 0) return;
            _selectedWirelessArgbLayoutIndex = selected;
            LoadWirelessLayoutIntoPorts(selected);
        }
        else
        {
            var selected = requested;
            var saved = selected == WirelessStripLayout ? settings.Strip : settings.Fan;
            if (saved is null || !TryDecodeWirelessSimpleLayout(saved, out var colors))
            {
                selected = fallback;
                saved = selected == WirelessStripLayout ? settings.Strip : settings.Fan;
                if (saved is null || !TryDecodeWirelessSimpleLayout(saved, out colors))
                {
                    return;
                }
            }

            _selectedWirelessArgbLayoutIndex = selected;
            for (var port = 0; port < WirelessArgbPorts.Count; port++)
            {
                WirelessArgbPorts[port].Color = colors[port];
            }
        }

        OnPropertyChanged(nameof(SelectedWirelessArgbLayoutIndex));
        OnPropertyChanged(nameof(SelectedWirelessArgbLedColor));
        OnPropertyChanged(nameof(CanApplyWirelessArgb));
    }

    private async Task RestoreWirelessAdvancedProfileCoreAsync(
        RazerWirelessArgbConnection connection,
        RazerWirelessArgbService service,
        ChromaWirelessArgbProfileSettings settings,
        int selectedIndex,
        int[] selectedCounts,
        CancellationToken cancellationToken)
    {
        var previousLayoutIndex = _selectedWirelessArgbLayoutIndex;
        var previousCounts = _wirelessCounts.Select(counts => counts.ToArray()).ToArray();
        var previousColors = _wirelessColors
            .Select(layout => layout.Select(port => port.ToArray()).ToArray())
            .ToArray();
        var previousInitialized = _wirelessLayoutInitialized.ToArray();
        var previousSimpleColors = WirelessArgbPorts.Select(port => port.Color).ToArray();

        RazerChromaStandardState? previousEffect = null;
        try
        {
            previousEffect = await OpenService().ReadStateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"wireless-argb replay previous effect unavailable: {exception.Message}");
        }

        if (TryValidateWirelessAdvancedLayout(settings.Strip, out _))
        {
            InitializeWirelessLayout(WirelessStripLayout, settings.Strip!.LedCounts!.ToArray(), settings.Strip);
        }

        if (TryValidateWirelessAdvancedLayout(settings.Fan, out _))
        {
            InitializeWirelessLayout(WirelessFanLayout, settings.Fan!.LedCounts!.ToArray(), settings.Fan);
        }

        _selectedWirelessArgbLayoutIndex = selectedIndex;
        LoadWirelessLayoutIntoPorts(selectedIndex);
        if (!selectedCounts.Any(count => count > 0))
        {
            OnPropertyChanged(string.Empty);
            return;
        }

        var counts = _wirelessCounts[selectedIndex].ToArray();
        var frames = BuildWirelessFrames(selectedIndex, counts);
        var wroteCustomMode = false;
        try
        {
            await OpenService().SetCustomFrameModeAsync(cancellationToken).ConfigureAwait(false);
            wroteCustomMode = true;
            await service.ApplyLayoutAsync(connection, counts, frames, cancellationToken)
                .ConfigureAwait(false);
            OnPropertyChanged(string.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (wroteCustomMode)
            {
                await RestoreWirelessEffectAsync(previousEffect).ConfigureAwait(false);
            }

            RestoreWirelessUiSnapshot(
                previousLayoutIndex,
                previousCounts,
                previousColors,
                previousInitialized,
                previousSimpleColors);
            throw;
        }
        catch (Exception exception) when (exception is OperationCanceledException || IsExpectedException(exception))
        {
            if (wroteCustomMode)
            {
                await RestoreWirelessEffectAsync(previousEffect).ConfigureAwait(false);
            }

            RestoreWirelessUiSnapshot(
                previousLayoutIndex,
                previousCounts,
                previousColors,
                previousInitialized,
                previousSimpleColors);
            _diagnostic?.Invoke($"wireless-argb replay failed: {exception.Message}");
            ErrorText = exception.Message;
        }
    }

    private async Task RestoreWirelessSimpleProfileCoreAsync(
        RazerWirelessArgbConnection connection,
        RazerWirelessArgbService service,
        int selectedIndex,
        Color[] colors,
        CancellationToken cancellationToken)
    {
        var previousLayoutIndex = _selectedWirelessArgbLayoutIndex;
        var previousColors = WirelessArgbPorts.Select(port => port.Color).ToArray();
        var previousValidColors = _lastValidWirelessSimpleColors?.ToArray();
        RazerChromaStandardState? previousEffect = null;
        try
        {
            previousEffect = await OpenService().ReadStateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"wireless-argb simple replay previous effect unavailable: {exception.Message}");
        }

        try
        {
            await OpenService().SetCustomFrameModeAsync(cancellationToken).ConfigureAwait(false);
            await SendWirelessSimpleColorsAsync(connection, service, colors, cancellationToken)
                .ConfigureAwait(false);
            _lastValidWirelessSimpleColors = colors.ToArray();
            _selectedWirelessArgbLayoutIndex = selectedIndex;
            for (var port = 0; port < WirelessArgbPorts.Count; port++)
            {
                WirelessArgbPorts[port].Color = colors[port];
            }

            OnPropertyChanged(string.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await RestoreWirelessSimpleUiAndOutputAsync(
                connection,
                service,
                previousLayoutIndex,
                previousColors,
                previousValidColors,
                previousEffect).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (exception is OperationCanceledException || IsExpectedException(exception))
        {
            await RestoreWirelessSimpleUiAndOutputAsync(
                connection,
                service,
                previousLayoutIndex,
                previousColors,
                previousValidColors,
                previousEffect).ConfigureAwait(false);
            _diagnostic?.Invoke($"wireless-argb simple replay failed: {exception.Message}");
            ErrorText = exception.Message;
        }
    }

    private void InitializeWirelessLayouts(
        int[] counts,
        ChromaWirelessArgbLayoutProfile? strip)
    {
        InitializeWirelessLayout(WirelessStripLayout, counts.ToArray(), strip);
        InitializeWirelessLayout(WirelessFanLayout, counts.ToArray(), null);
    }

    private void InitializeWirelessLayout(
        int layoutIndex,
        int[] counts,
        ChromaWirelessArgbLayoutProfile? source)
    {
        _wirelessLoading = true;
        try
        {
            var colors = CreateWirelessPortColors();
            var safeCounts = new int[3];
            for (var port = 0; port < 3; port++)
            {
                safeCounts[port] = Math.Clamp(
                    counts[port], 0, RazerWirelessArgbProtocol.MaxColorsPerPort);
                if (source?.Frames?.TryGetValue(
                        port.ToString(CultureInfo.InvariantCulture), out var encoded) == true &&
                    TryDecodeWirelessColors(encoded, out var decoded))
                {
                    var copy = Math.Min(decoded.Length, RazerWirelessArgbProtocol.MaxColorsPerPort);
                    Array.Copy(decoded, colors[port], copy);
                }
            }

            Array.Copy(safeCounts, _wirelessCounts[layoutIndex], safeCounts.Length);
            for (var port = 0; port < 3; port++)
            {
                Array.Copy(
                    colors[port],
                    _wirelessColors[layoutIndex][port],
                    RazerWirelessArgbProtocol.MaxColorsPerPort);
            }

            _wirelessLayoutInitialized[layoutIndex] = true;
        }
        finally
        {
            _wirelessLoading = false;
        }
    }

    private void LoadWirelessLayoutIntoPorts(int layoutIndex)
    {
        _wirelessLoading = true;
        try
        {
            for (var port = 0; port < WirelessArgbPorts.Count; port++)
            {
                WirelessArgbPorts[port].Load(
                    _wirelessColors[layoutIndex][port],
                    _wirelessCounts[layoutIndex][port]);
            }
        }
        finally
        {
            _wirelessLoading = false;
        }

        _selectedWirelessArgbPortIndex = Enumerable.Range(0, WirelessArgbPorts.Count)
            .FirstOrDefault(index => WirelessArgbPorts[index].Leds.Count > 0, 0);
        _selectedWirelessArgbLedIndex = 0;
    }

    private void SyncWirelessLayoutFromPorts()
    {
        for (var port = 0; port < WirelessArgbPorts.Count; port++)
        {
            _wirelessCounts[_selectedWirelessArgbLayoutIndex][port] = WirelessArgbPorts[port].LedCount;
            var colors = WirelessArgbPorts[port].GetColors(RazerWirelessArgbProtocol.MaxColorsPerPort);
            Array.Copy(
                colors,
                _wirelessColors[_selectedWirelessArgbLayoutIndex][port],
                colors.Length);
        }
    }

    private void OnWirelessPortChanged(WirelessArgbPortViewModel port)
    {
        if (_wirelessLoading) return;
        var index = _selectedWirelessArgbLayoutIndex;
        _wirelessCounts[index][port.Index] = port.LedCount;
        var colors = port.GetColors(RazerWirelessArgbProtocol.MaxColorsPerPort);
        Array.Copy(colors, _wirelessColors[index][port.Index], colors.Length);
        _wirelessLayoutInitialized[index] = true;
        OnPropertyChanged(nameof(CanApplyWirelessArgb));
    }

    private Dictionary<int, IReadOnlyList<RazerHidColor>> BuildWirelessFrames(
        int layoutIndex,
        int[] counts)
    {
        var frames = new Dictionary<int, IReadOnlyList<RazerHidColor>>();
        for (var port = 0; port < RazerWirelessArgbProtocol.PortCount; port++)
        {
            var count = counts[port];
            if (count == 0) continue;
            var colors = new RazerHidColor[count];
            for (var index = 0; index < count; index++)
            {
                var color = _wirelessColors[layoutIndex][port][index];
                colors[index] = new RazerHidColor(color.R, color.G, color.B);
            }

            frames[port] = colors;
        }

        return frames;
    }

    private ChromaWirelessArgbLayoutProfile BuildWirelessProfileLayout()
    {
        if (!_wirelessArgbAdvancedSupported)
        {
            return new ChromaWirelessArgbLayoutProfile
            {
                Frames = WirelessArgbPorts.ToDictionary(
                    port => port.Index.ToString(CultureInfo.InvariantCulture),
                    port => Convert.ToBase64String(
                        [port.Color.R, port.Color.G, port.Color.B]),
                    StringComparer.OrdinalIgnoreCase),
            };
        }

        SyncWirelessLayoutFromPorts();
        var layoutIndex = _selectedWirelessArgbLayoutIndex;
        var counts = _wirelessCounts[layoutIndex].ToArray();
        var frames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var port = 0; port < RazerWirelessArgbProtocol.PortCount; port++)
        {
            var count = counts[port];
            if (count == 0) continue;
            var bytes = new byte[count * 3];
            for (var index = 0; index < count; index++)
            {
                var color = _wirelessColors[layoutIndex][port][index];
                bytes[index * 3] = color.R;
                bytes[(index * 3) + 1] = color.G;
                bytes[(index * 3) + 2] = color.B;
            }

            frames[port.ToString(CultureInfo.InvariantCulture)] =
                Convert.ToBase64String(bytes);
        }

        return new ChromaWirelessArgbLayoutProfile
        {
            LedCounts = counts.ToList(),
            Frames = frames,
        };
    }

    private static ChromaWirelessArgbLayoutProfile ExpandWirelessSimpleLayout(
        Color[] colors,
        int[] counts)
    {
        var frames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var port = 0; port < RazerWirelessArgbProtocol.PortCount; port++)
        {
            var count = counts[port];
            if (count <= 0) continue;
            var color = colors[port];
            var bytes = new byte[count * 3];
            for (var led = 0; led < count; led++)
            {
                bytes[led * 3] = color.R;
                bytes[(led * 3) + 1] = color.G;
                bytes[(led * 3) + 2] = color.B;
            }

            frames[port.ToString(CultureInfo.InvariantCulture)] =
                Convert.ToBase64String(bytes);
        }

        return new ChromaWirelessArgbLayoutProfile
        {
            LedCounts = counts.ToList(),
            Frames = frames,
        };
    }

    private async Task RestoreWirelessSnapshotAsync(
        RazerWirelessArgbConnection connection,
        RazerWirelessArgbService service,
        int previousLayoutIndex,
        int[][] previousCounts,
        Color[][][] previousColors,
        bool[] previousInitialized,
        RazerWirelessArgbLayout? previousValidLayout,
        Color[] previousSimpleColors,
        Color[]? previousValidSimpleColors,
        RazerChromaStandardState? previousEffect)
    {
        try
        {
            if (_wirelessArgbAdvancedSupported)
            {
                try
                {
                    if (previousValidLayout is not null)
                    {
                        try
                        {
                            await service.ApplyLayoutAsync(
                                connection,
                                previousValidLayout.LedCounts,
                                previousValidLayout.Frames,
                                CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (
                            exception is OperationCanceledException || IsExpectedException(exception))
                        {
                            _diagnostic?.Invoke(
                                $"wireless-argb previous layout restore failed: {exception.Message}");
                        }
                    }
                    else
                    {
                        _diagnostic?.Invoke(
                            "wireless-argb advanced layout rollback skipped: no previous valid layout was captured.");
                    }
                }
                finally
                {
                    await RestoreWirelessEffectAsync(previousEffect).ConfigureAwait(false);
                }
            }
            else
            {
                try
                {
                    if (previousValidSimpleColors is { } restoreColors)
                    {
                        await SendWirelessSimpleColorsAsync(
                            connection,
                            service,
                            restoreColors,
                            CancellationToken.None).ConfigureAwait(false);
                        _lastValidWirelessSimpleColors = restoreColors.ToArray();
                    }
                    else
                    {
                        _diagnostic?.Invoke(
                            "wireless-argb simple rollback skipped: no previous valid output was captured.");
                    }
                }
                finally
                {
                    await RestoreWirelessEffectAsync(previousEffect).ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception) when (
            exception is OperationCanceledException || IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"wireless-argb rollback failed: {exception.Message}");
        }
        finally
        {
            RestoreWirelessUiSnapshot(
                previousLayoutIndex,
                previousCounts,
                previousColors,
                previousInitialized,
                previousSimpleColors);
        }
    }

    private void RestoreWirelessUiSnapshot(
        int previousLayoutIndex,
        int[][] previousCounts,
        Color[][][] previousColors,
        bool[] previousInitialized,
        Color[] previousSimpleColors)
    {
        _selectedWirelessArgbLayoutIndex = previousLayoutIndex;
        for (var layout = 0; layout < 2; layout++)
        {
            Array.Copy(previousCounts[layout], _wirelessCounts[layout], 3);
            _wirelessLayoutInitialized[layout] = previousInitialized[layout];
            for (var port = 0; port < 3; port++)
            {
                Array.Copy(
                    previousColors[layout][port],
                    _wirelessColors[layout][port],
                    RazerWirelessArgbProtocol.MaxColorsPerPort);
            }
        }

        for (var port = 0; port < WirelessArgbPorts.Count; port++)
        {
            WirelessArgbPorts[port].Color = previousSimpleColors[port];
        }

        LoadWirelessLayoutIntoPorts(previousLayoutIndex);
        OnPropertyChanged(nameof(SelectedWirelessArgbLayoutIndex));
        OnPropertyChanged(nameof(SelectedWirelessArgbLedColor));
        OnPropertyChanged(nameof(CanApplyWirelessArgb));
    }

    private async Task RestoreWirelessSimpleUiAndOutputAsync(
        RazerWirelessArgbConnection connection,
        RazerWirelessArgbService service,
        int previousLayoutIndex,
        Color[] previousColors,
        Color[]? previousValidColors,
        RazerChromaStandardState? previousEffect)
    {
        try
        {
            if (previousValidColors is { } restoreColors)
            {
                await SendWirelessSimpleColorsAsync(
                    connection,
                    service,
                    restoreColors,
                    CancellationToken.None).ConfigureAwait(false);
                _lastValidWirelessSimpleColors = restoreColors.ToArray();
            }
            else
            {
                _diagnostic?.Invoke(
                    "wireless-argb simple rollback skipped: no previous valid output was captured.");
            }
        }
        catch (Exception exception) when (
            exception is OperationCanceledException || IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"wireless-argb simple rollback failed: {exception.Message}");
        }
        finally
        {
            await RestoreWirelessEffectAsync(previousEffect).ConfigureAwait(false);
        }

        _selectedWirelessArgbLayoutIndex = previousLayoutIndex;
        for (var port = 0; port < WirelessArgbPorts.Count; port++)
        {
            WirelessArgbPorts[port].Color = previousColors[port];
        }

        OnPropertyChanged(nameof(SelectedWirelessArgbLayoutIndex));
        OnPropertyChanged(nameof(SelectedWirelessArgbLedColor));
        OnPropertyChanged(nameof(CanApplyWirelessArgb));
    }

    private static async Task SendWirelessSimpleColorsAsync(
        RazerWirelessArgbConnection connection,
        RazerWirelessArgbService service,
        IReadOnlyList<Color> colors,
        CancellationToken cancellationToken)
    {
        if (colors.Count != RazerWirelessArgbProtocol.PortCount)
        {
            throw new ArgumentException("Wireless ARGB needs one simple color per port.", nameof(colors));
        }

        for (var port = 0; port < colors.Count; port++)
        {
            var color = colors[port];
            await service.SetPortColorAsync(
                connection,
                (byte)port,
                new RazerHidColor(color.R, color.G, color.B),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool TryValidateWirelessAdvancedLayout(
        ChromaWirelessArgbLayoutProfile? layout,
        out int[] counts)
    {
        counts = [];
        if (layout?.LedCounts is not { } declared ||
            declared.Count != RazerWirelessArgbProtocol.PortCount)
        {
            return false;
        }

        var parsed = new int[RazerWirelessArgbProtocol.PortCount];
        for (var port = 0; port < parsed.Length; port++)
        {
            var count = declared[port];
            if (count is < 0 or > RazerWirelessArgbProtocol.MaxColorsPerPort)
            {
                return false;
            }

            parsed[port] = count;
        }

        for (var port = 0; port < parsed.Length; port++)
        {
            var count = parsed[port];
            if (count == 0) continue;
            if (layout!.Frames is null ||
                !layout.Frames.TryGetValue(
                    port.ToString(CultureInfo.InvariantCulture), out var encoded) ||
                !TryDecodeWirelessColors(encoded, out var decoded) ||
                decoded.Length != count)
            {
                return false;
            }
        }

        counts = parsed;
        return true;
    }

    private static bool TryDecodeWirelessSimpleLayout(
        ChromaWirelessArgbLayoutProfile? layout,
        out Color[] colors)
    {
        colors = [];
        if (layout?.Frames is null || layout.LedCounts is not null) return false;
        var parsed = new Color[RazerWirelessArgbProtocol.PortCount];
        for (var port = 0; port < parsed.Length; port++)
        {
            if (!layout.Frames.TryGetValue(
                    port.ToString(CultureInfo.InvariantCulture), out var encoded) ||
                !TryDecodeWirelessColors(encoded, out var decoded) ||
                decoded.Length != 1)
            {
                return false;
            }

            parsed[port] = decoded[0];
        }

        colors = parsed;
        return true;
    }

    private async Task RestoreWirelessEffectAsync(RazerChromaStandardState? previousEffect)
    {
        if (previousEffect?.Effect is not { } effect ||
            effect == RazerChromaEffect.CustomFrame)
        {
            return;
        }
        try
        {
            var colors = previousEffect.Colors.ToArray();
            await OpenService().SetEffectAsync(effect, colors, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is OperationCanceledException || IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"wireless-argb effect restore failed: {exception.Message}");
        }
    }

    private static bool TryDecodeWirelessColors(string encoded, out Color[] colors)
    {
        colors = [];
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            if (bytes.Length == 0 || bytes.Length % 3 != 0 ||
                bytes.Length / 3 > RazerWirelessArgbProtocol.MaxColorsPerPort)
            {
                return false;
            }

            var parsed = new Color[bytes.Length / 3];
            for (var index = 0; index < parsed.Length; index++)
            {
                parsed[index] = Color.FromArgb(
                    255,
                    bytes[index * 3],
                    bytes[(index * 3) + 1],
                    bytes[(index * 3) + 2]);
            }

            colors = parsed;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static Color[][][] CreateWirelessColorLayouts()
    {
        var layouts = new Color[2][][];
        for (var layout = 0; layout < layouts.Length; layout++)
        {
            layouts[layout] = CreateWirelessPortColors();
        }

        return layouts;
    }

    private static Color[][] CreateWirelessPortColors()
    {
        var defaults = new[]
        {
            Color.FromArgb(255, 255, 0, 0),
            Color.FromArgb(255, 0, 255, 0),
            Color.FromArgb(255, 0, 0, 255),
        };
        var ports = new Color[3][];
        for (var port = 0; port < ports.Length; port++)
        {
            ports[port] = new Color[RazerWirelessArgbProtocol.MaxColorsPerPort];
            Array.Fill(ports[port], defaults[port]);
        }

        return ports;
    }
}
