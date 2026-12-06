using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Displays;

namespace OpenSynapse.App.ViewModels;

public sealed partial class DisplayWorkspace
{
    private WindowsBladeDisplayColorController? _colorController;
    private BladeDisplayColorSnapshot? _colorSnapshot;
    private bool _colorBusy;
    private int _colorProfileIndex = -1;
    private string _colorStatusText = AppStrings.Text("BladeColorNotRead");

    public IReadOnlyList<DisplayColorProfile> ColorProfiles => _colorSnapshot?.Profiles ?? [];
    public int ColorProfileIndex
    {
        get => _colorProfileIndex;
        set
        {
            if (value >= 0 && value < ColorProfiles.Count && SetField(ref _colorProfileIndex, value))
                OnPropertyChanged(nameof(CanApplyColor));
        }
    }
    public string ColorStatusText { get => _colorStatusText; private set => SetField(ref _colorStatusText, value); }
    public string ColorCurrentProfileText => AppStrings.FormatText("BladeColorCurrent",
        ColorProfiles.FirstOrDefault(profile => string.Equals(profile.Id, _colorSnapshot?.CurrentProfileId,
            StringComparison.OrdinalIgnoreCase))?.Name ??
        (_colorSnapshot?.CurrentProfileId is { } id && id.StartsWith("icc:", StringComparison.Ordinal)
            ? Path.GetFileNameWithoutExtension(id[4..]) : "—"));
    public bool IsColorBusy => _colorBusy;
    public bool CanRefreshColor => !_colorBusy;
    public bool CanChooseColor => !_colorBusy && ColorProfiles.Count > 0 &&
        _colorSnapshot?.State != BladeDisplayColorState.HdrEnabled;
    public bool CanApplyColor => CanChooseColor && ColorProfileIndex >= 0 && ColorProfileIndex < ColorProfiles.Count;
    public bool CanRestoreColor => !_colorBusy && _colorSnapshot?.CanRestoreCalibration == true;
    public bool CanInstallColor => !_colorBusy && _colorSnapshot?.CanInstallComponent == true;
    public Microsoft.UI.Xaml.Visibility RestoreColorVisibility => _colorSnapshot?.CanRestoreCalibration == true
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility InstallColorVisibility => _colorSnapshot?.CanInstallComponent == true
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    private bool IsFactoryColorModel => _deviceDescriptors().Any(device =>
        DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) &&
        WindowsBladeDisplayColorController.UsesFactoryEngine(device.ProductId));

    public Task RefreshColorAsync(CancellationToken cancellationToken) =>
        RunColorOperationAsync(controller => controller.ReadAsync(IsFactoryColorModel, cancellationToken), cancellationToken);

    public Task ApplyColorAsync(CancellationToken cancellationToken)
    {
        if (!CanApplyColor || _colorSnapshot is null || ColorProfileIndex < 0 || ColorProfileIndex >= ColorProfiles.Count)
            return Task.CompletedTask;
        var key = _colorSnapshot.DisplayKey;
        var profile = ColorProfiles[ColorProfileIndex];
        return RunColorOperationAsync(controller =>
            controller.ApplyAsync(key, profile.Id, IsFactoryColorModel, cancellationToken), cancellationToken);
    }

    public Task InstallColorAsync(CancellationToken cancellationToken) => CanInstallColor
        ? RunColorOperationAsync(async controller =>
        {
            await controller.InstallComponentAsync(cancellationToken);
            return await controller.ReadAsync(IsFactoryColorModel, cancellationToken);
        }, cancellationToken) : Task.CompletedTask;

    public Task RestoreColorAsync(CancellationToken cancellationToken) => CanRestoreColor
        ? RunColorOperationAsync(async controller =>
        {
            await controller.RestoreCalibrationAsync(cancellationToken);
            return await controller.ReadAsync(IsFactoryColorModel, cancellationToken);
        }, cancellationToken) : Task.CompletedTask;

    private async Task RunColorOperationAsync(
        Func<WindowsBladeDisplayColorController, Task<BladeDisplayColorSnapshot>> operation, CancellationToken cancellationToken)
    {
        if (_colorBusy || _isDisposed()) return;
        _colorBusy = true;
        ColorStatusText = AppStrings.Text("BladeColorReading");
        NotifyColorState();
        try
        {
            if (_internalDisplayController is not WindowsInternalDisplayController display)
            {
                ColorStatusText = AppStrings.Text("BladeColorNoInternalDisplay");
                return;
            }
            _colorController ??= new WindowsBladeDisplayColorController(display);
            // Both ICC enumeration and the firmware read stay off the dispatcher.
            var snapshot = await Task.Run(() => operation(_colorController), cancellationToken);
            if (!_isDisposed()) ApplyColorSnapshot(snapshot);
        }
        catch (OperationCanceledException)
        {
            ColorStatusText = AppStrings.Text("BladeColorCancelled");
        }
        catch (NoActiveInternalDisplayException)
        {
            ApplyColorSnapshot(new("", [], null, BladeDisplayColorState.NoInternalDisplay, false, false));
        }
        catch (Exception exception) when (BladeDisplayColorHelper.IsExpected(exception))
        {
            _diagnosticLog.TryWrite("display-color", exception.ToString());
            ColorStatusText = AppStrings.FormatText("BladeColorFailed", exception.Message);
        }
        finally
        {
            _colorBusy = false;
            NotifyColorState();
        }
    }

    private void ApplyColorSnapshot(BladeDisplayColorSnapshot snapshot)
    {
        _colorSnapshot = snapshot;
        _colorProfileIndex = snapshot.Profiles.ToList().FindIndex(profile =>
            string.Equals(profile.Id, snapshot.CurrentProfileId, StringComparison.OrdinalIgnoreCase));
        var key = snapshot.State switch
        {
            BladeDisplayColorState.Ready => "BladeColorReady",
            BladeDisplayColorState.IccOnly => "BladeColorIccOnly",
            BladeDisplayColorState.NoProfiles => "BladeColorNoProfiles",
            BladeDisplayColorState.ComponentMissing => "BladeColorComponentMissing",
            BladeDisplayColorState.CalibrationMissing => "BladeColorCalibrationMissing",
            BladeDisplayColorState.HdrEnabled => "BladeColorHdrEnabled",
            BladeDisplayColorState.Unsupported => "BladeColorUnsupported",
            BladeDisplayColorState.NoInternalDisplay => "BladeColorNoInternalDisplay",
            _ => "BladeColorEngineFailed",
        };
        ColorStatusText = AppStrings.Text(key);
        if (snapshot.Error is { Length: > 0 } error)
        {
            _diagnosticLog.TryWrite("display-color", $"{snapshot.State}: {error}");
            if (snapshot.State == BladeDisplayColorState.Failed)
                ColorStatusText = AppStrings.FormatText("BladeColorFailed", error);
        }
        OnPropertyChanged(nameof(ColorProfiles));
        OnPropertyChanged(nameof(ColorProfileIndex));
        OnPropertyChanged(nameof(ColorCurrentProfileText));
    }

    private void NotifyColorState()
    {
        foreach (var property in new[] { nameof(IsColorBusy), nameof(CanRefreshColor), nameof(CanChooseColor), nameof(CanApplyColor),
            nameof(CanInstallColor), nameof(CanRestoreColor), nameof(InstallColorVisibility), nameof(RestoreColorVisibility) })
            OnPropertyChanged(property);
    }

#if DEBUG
    internal void SetColorPreviewSnapshot(BladeDisplayColorSnapshot snapshot)
    {
        ApplyColorSnapshot(snapshot);
        NotifyColorState();
    }
#endif
}
