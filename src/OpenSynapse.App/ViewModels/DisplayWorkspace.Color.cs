using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Displays;

namespace OpenSynapse.App.ViewModels;

public sealed partial class DisplayWorkspace
{
    private WindowsBladeDisplayColorController? _colorController;
    private BladeDisplayColorSnapshot? _colorSnapshot;
    private bool _colorBusy;
#if DEBUG
    private bool _colorPreview;
#endif
    private int _colorProfileIndex = -1;
    private string _colorStatusText = AppStrings.Text("BladeColorNotRead");

    public IReadOnlyList<DisplayColorProfile> ColorProfiles => _colorSnapshot?.Profiles ?? [];
    public int ColorProfileIndex
    {
        get => _colorProfileIndex;
        set
        {
            if (value >= 0 && value < ColorProfiles.Count && SetField(ref _colorProfileIndex, value))
            {
                OnPropertyChanged(nameof(CanApplyColor));
                OnPropertyChanged(nameof(ShowCurrentColorProfile));
            }
        }
    }
    public string ColorStatusText { get => _colorStatusText; private set => SetField(ref _colorStatusText, value); }
    public string ColorCurrentProfileText => AppStrings.FormatText("BladeColorCurrent",
        ColorProfiles.FirstOrDefault(profile => string.Equals(profile.Id, _colorSnapshot?.CurrentProfileId,
            StringComparison.OrdinalIgnoreCase))?.Name ??
        (_colorSnapshot?.CurrentProfileId is { } id && id.StartsWith("icc:", StringComparison.Ordinal)
            ? Path.GetFileNameWithoutExtension(id[4..]) : "—"));
    public bool IsColorBusy => _colorBusy;
    private bool IsColorPreview =>
#if DEBUG
        _colorPreview;
#else
        false;
#endif
    public bool CanRefreshColor => !_colorBusy && !IsColorPreview && !_isDisposed();
    public bool HasColorProfiles => ColorProfiles.Count > 0;
    public bool ShowCurrentColorProfile => _colorSnapshot?.CurrentProfileId is not null &&
        (!HasColorProfiles || ColorProfileIndex >= 0);
    public bool CanChooseColor => CanRefreshColor && HasColorProfiles &&
        _colorSnapshot?.State is not (BladeDisplayColorState.HdrEnabled or BladeDisplayColorState.Failed);
    public bool CanApplyColor => CanChooseColor && ColorProfileIndex >= 0 && ColorProfileIndex < ColorProfiles.Count &&
        !string.Equals(ColorProfiles[ColorProfileIndex].Id, _colorSnapshot?.CurrentProfileId, StringComparison.OrdinalIgnoreCase);
    public bool CanRestoreColor => CanRefreshColor && _colorSnapshot?.CanRestoreCalibration == true;
    public bool CanInstallColor => CanRefreshColor && _colorSnapshot?.CanInstallComponent == true;
    public Microsoft.UI.Xaml.Visibility RestoreColorVisibility => _colorSnapshot?.CanRestoreCalibration == true
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility InstallColorVisibility => _colorSnapshot?.CanInstallComponent == true
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    private bool IsFactoryColorModel => _deviceDescriptors().Any(device =>
        DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) &&
        WindowsBladeDisplayColorController.UsesFactoryEngine(device.ProductId));

    public Task RefreshColorAsync(CancellationToken cancellationToken = default) =>
        RunColorOperationAsync(controller => controller.ReadAsync(IsFactoryColorModel, cancellationToken), cancellationToken);

    public Task ApplyColorAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplyColor || _colorSnapshot is null || ColorProfileIndex < 0 || ColorProfileIndex >= ColorProfiles.Count)
            return Task.CompletedTask;
        var key = _colorSnapshot.DisplayKey;
        var profile = ColorProfiles[ColorProfileIndex];
        return RunColorOperationAsync(controller =>
            controller.ApplyAsync(key, profile.Id, IsFactoryColorModel, cancellationToken), cancellationToken);
    }

    public Task InstallColorAsync(CancellationToken cancellationToken = default) => CanInstallColor
        ? RunColorOperationAsync(async controller =>
        {
            await controller.InstallComponentAsync(cancellationToken);
            return await controller.ReadAsync(IsFactoryColorModel, cancellationToken);
        }, cancellationToken) : Task.CompletedTask;

    public Task RestoreColorAsync(CancellationToken cancellationToken = default) => CanRestoreColor
        ? RunColorOperationAsync(async controller =>
        {
            await controller.RestoreCalibrationAsync(_colorSnapshot!.DisplayKey, cancellationToken);
            return await controller.ReadAsync(IsFactoryColorModel, cancellationToken);
        }, cancellationToken) : Task.CompletedTask;

    private async Task RunColorOperationAsync(
        Func<WindowsBladeDisplayColorController, Task<BladeDisplayColorSnapshot>> operation, CancellationToken cancellationToken)
    {
        if (!CanRefreshColor) return;
        _colorBusy = true;
        ColorStatusText = AppStrings.Text("BladeColorReading");
        NotifyColorState();
        try
        {
            if (_colorController is null && _internalDisplayController is not WindowsInternalDisplayController)
            {
                ColorStatusText = AppStrings.Text("BladeColorNoInternalDisplay");
                return;
            }
            _colorController ??= new WindowsBladeDisplayColorController((WindowsInternalDisplayController)_internalDisplayController!);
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
            ApplyColorSnapshot(new("", [], null, BladeDisplayColorState.Failed, false, false));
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
            ColorStatusText += Environment.NewLine + (snapshot.State == BladeDisplayColorState.Failed
                ? AppStrings.FormatText("BladeColorFailed", error) : error);
        }
        OnPropertyChanged(nameof(ColorProfiles));
        OnPropertyChanged(nameof(ColorProfileIndex));
        OnPropertyChanged(nameof(ColorCurrentProfileText));
        OnPropertyChanged(nameof(HasColorProfiles));
        OnPropertyChanged(nameof(ShowCurrentColorProfile));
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
        _colorPreview = true;
        ApplyColorSnapshot(snapshot);
        NotifyColorState();
    }
#endif
}
