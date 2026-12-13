using Microsoft.UI.Xaml;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerLaylaViewModel
{
    private bool _hasOled;
    private double _oledBrightness = 100;
    private int _oledRollerIndex;
    private double _oledLowBattery = 20;
    private int _oledLanguageIndex;
    private int _oledTimeToHomeIndex = 2;
    private int _oledScreensaverModeIndex;
    private int _oledScreensaverItemIndex;

    public bool HasOled => _hasOled;

    public Visibility OledVisibility =>
        _hasOled ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<string> OledRollerOptions => ["Standard", "Reverse"];

    public IReadOnlyList<string> OledLanguageOptions =>
        ["English", "简体中文", "日本語", "Deutsch", "한국어", "Français"];

    public IReadOnlyList<string> OledTimeToHomeOptions =>
        ["Never", "5 s", "10 s", "15 s", "20 s"];

    public IReadOnlyList<string> OledScreensaverModeOptions => ["Off", "Screensaver"];

    public IReadOnlyList<string> OledScreensaverItemOptions => ["1", "2", "3"];

    public double OledBrightness
    {
        get => _oledBrightness;
        set
        {
            if (!SetOledField(ref _oledBrightness, Math.Clamp(value, 0, 100))) return;
            PropertyChanged?.Invoke(this, new(nameof(OledBrightnessText)));
        }
    }

    public string OledBrightnessText => $"{Math.Round(OledBrightness)}";

    public int OledRollerIndex
    {
        get => _oledRollerIndex;
        set => SetOledField(ref _oledRollerIndex, Math.Clamp(value, 0, 1));
    }

    public double OledLowBattery
    {
        get => _oledLowBattery;
        set
        {
            if (!SetOledField(ref _oledLowBattery, Math.Clamp(value, 0, 100))) return;
            PropertyChanged?.Invoke(this, new(nameof(OledLowBatteryText)));
        }
    }

    public string OledLowBatteryText => $"{Math.Round(OledLowBattery)}%";

    public int OledLanguageIndex
    {
        get => _oledLanguageIndex;
        set => SetOledField(ref _oledLanguageIndex, Math.Clamp(value, 0, 5));
    }

    public int OledTimeToHomeIndex
    {
        get => _oledTimeToHomeIndex;
        set => SetOledField(ref _oledTimeToHomeIndex, Math.Clamp(value, 0, 4));
    }

    public int OledScreensaverModeIndex
    {
        get => _oledScreensaverModeIndex;
        set => SetOledField(ref _oledScreensaverModeIndex, Math.Clamp(value, 0, 1));
    }

    public int OledScreensaverItemIndex
    {
        get => _oledScreensaverItemIndex;
        set => SetOledField(ref _oledScreensaverItemIndex, Math.Clamp(value, 0, 2));
    }

    private bool SetOledField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
        return true;
    }

    private async Task LoadOledCoreAsync(CancellationToken cancellationToken)
    {
        if (_service is null) return;
        try
        {
            var state = await _service.ReadOledStateAsync(cancellationToken).ConfigureAwait(false);
            _hasOled = state.Brightness is not null ||
                state.RollerDirection is not null ||
                state.Language is not null;
            if (state.Brightness is { } brightness) OledBrightness = brightness;
            if (state.RollerDirection is { } roller) OledRollerIndex = roller;
            if (state.LowBatteryPercent is { } lowBattery) OledLowBattery = lowBattery;
            if (state.Language is { } language) OledLanguageIndex = language;
            if (state.TimeToHome is { } timeToHome) OledTimeToHomeIndex = timeToHome;
            if (state.ScreensaverMode is { } mode) OledScreensaverModeIndex = mode;
            if (state.ScreensaverItem is { } item) OledScreensaverItemIndex = item;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or NotSupportedException)
        {
            _diagnostic?.Invoke($"Control Pod OLED read failed: {exception.Message}");
            _hasOled = false;
        }

        PropertyChanged?.Invoke(this, new(nameof(OledVisibility)));
        PropertyChanged?.Invoke(this, new(nameof(HasOled)));
        PropertyChanged?.Invoke(this, new(nameof(OledBrightnessText)));
        PropertyChanged?.Invoke(this, new(nameof(OledLowBatteryText)));
    }

    public async Task ApplyOledAsync(CancellationToken cancellationToken = default)
    {
        if (_service is null) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        SetBusy(true);
        try
        {
            await _service.SetOledBrightnessAsync(
                (int)Math.Round(OledBrightness), linked.Token).ConfigureAwait(false);
            await _service.SetOledRollerDirectionAsync(
                OledRollerIndex, linked.Token).ConfigureAwait(false);
            await _service.SetOledLowBatteryPercentAsync(
                (int)Math.Round(OledLowBattery), linked.Token).ConfigureAwait(false);
            await _service.SetOledLanguageAsync(
                OledLanguageIndex, linked.Token).ConfigureAwait(false);
            await _service.SetOledTimeToHomeAsync(
                OledTimeToHomeIndex, linked.Token).ConfigureAwait(false);
            await _service.SetOledScreensaverAsync(
                OledScreensaverModeIndex, OledScreensaverItemIndex, linked.Token).ConfigureAwait(false);
            SetError(string.Empty);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or NotSupportedException)
        {
            SetError(exception.Message);
        }
        finally
        {
            SetBusy(false);
            _gate.Release();
        }
    }
}
