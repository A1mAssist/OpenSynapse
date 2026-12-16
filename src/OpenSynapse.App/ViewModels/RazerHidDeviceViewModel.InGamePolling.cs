using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private bool _inGamePollingEnabled;
    private int _selectedInGamePollingWiredRate;
    private int _selectedInGamePollingWirelessRate;
    private bool _inGamePollingLoaded;

    public Visibility InGamePollingVisibility => VisibleWhen(
        NagaV3ProInGamePolling.Supports(Connection.Definition.ProductId) &&
        Has(RazerHidBackendCapability.PollingRateWrite) &&
        PollingOptions.Count > 1);

    public bool InGamePollingEnabled
    {
        get => _inGamePollingEnabled;
        set
        {
            if (SetField(ref _inGamePollingEnabled, value))
            {
                OnPropertyChanged(nameof(CanEditInGamePolling));
                OnPropertyChanged(nameof(CanEditInGamePollingRates));
            }
        }
    }

    public bool CanEditInGamePolling =>
        NagaV3ProInGamePolling.Supports(Connection.Definition.ProductId) &&
        CanUse(RazerHidBackendCapability.PollingRateWrite) &&
        !IsPollingBusy;

    public bool CanEditInGamePollingRates => InGamePollingEnabled && CanEditInGamePolling;

    public IReadOnlyList<string> InGamePollingOptionTexts => PollingOptionTexts;

    public int SelectedInGamePollingWiredRateIndex
    {
        get => IndexOf(PollingOptions, _selectedInGamePollingWiredRate);
        set
        {
            if (value >= 0 && value < PollingOptions.Count)
            {
                SetField(ref _selectedInGamePollingWiredRate, PollingOptions[value]);
            }
        }
    }

    public int SelectedInGamePollingWirelessRateIndex
    {
        get => IndexOf(PollingOptions, _selectedInGamePollingWirelessRate);
        set
        {
            if (value >= 0 && value < PollingOptions.Count)
            {
                SetField(ref _selectedInGamePollingWirelessRate, PollingOptions[value]);
            }
        }
    }

    private void LoadInGamePollingState()
    {
        var mouse = ReadDeviceMouseSettings();
        _inGamePollingEnabled = mouse?.InGamePollingRateEnabled == true;
        _selectedInGamePollingWiredRate = ResolveConfiguredInGameRate(
            mouse?.InGamePollingRateWiredHertz);
        _selectedInGamePollingWirelessRate = ResolveConfiguredInGameRate(
            mouse?.InGamePollingRateWirelessHertz);
        OnPropertyChanged(nameof(InGamePollingEnabled));
        OnPropertyChanged(nameof(SelectedInGamePollingWiredRateIndex));
        OnPropertyChanged(nameof(SelectedInGamePollingWirelessRateIndex));
        _inGamePollingLoaded = true;
    }

    internal bool HasInGamePollingChange(bool enabled, int wiredIndex, int wirelessIndex)
    {
        if (!_inGamePollingLoaded ||
            wiredIndex < 0 || wiredIndex >= PollingOptions.Count ||
            wirelessIndex < 0 || wirelessIndex >= PollingOptions.Count)
        {
            return false;
        }

        var mouse = ReadDeviceMouseSettings();
        var savedEnabled = mouse?.InGamePollingRateEnabled == true;
        var savedWired = ResolveConfiguredInGameRate(mouse?.InGamePollingRateWiredHertz);
        var savedWireless = ResolveConfiguredInGameRate(mouse?.InGamePollingRateWirelessHertz);
        return enabled != savedEnabled ||
            PollingOptions[wiredIndex] != savedWired ||
            PollingOptions[wirelessIndex] != savedWireless;
    }

    [ProfileSetting("input.in-game-polling", DeviceCategory.Unknown, powerScoped: true)]
    public async Task ApplyInGamePollingAsync(
        bool enabled,
        int wiredIndex,
        int wirelessIndex,
        CancellationToken cancellationToken = default)
    {
        if (wiredIndex < 0 || wiredIndex >= PollingOptions.Count ||
            wirelessIndex < 0 || wirelessIndex >= PollingOptions.Count)
        {
            NotifyInGamePollingSelection();
            return;
        }

        var active = _getActiveProfile?.Invoke();
        if (active is null || _saveProfileAsync is null)
        {
            NotifyInGamePollingSelection();
            return;
        }

        var mouse = ResolveDeviceProfileSettings()?.Viper;
        if (mouse is null)
        {
            NotifyInGamePollingSelection();
            return;
        }

        var previousEnabled = mouse.InGamePollingRateEnabled;
        var previousWired = mouse.InGamePollingRateWiredHertz;
        var previousWireless = mouse.InGamePollingRateWirelessHertz;
        var previousUiEnabled = _inGamePollingEnabled;
        var previousUiWired = _selectedInGamePollingWiredRate;
        var previousUiWireless = _selectedInGamePollingWirelessRate;
        var wiredRate = PollingOptions[wiredIndex];
        var wirelessRate = PollingOptions[wirelessIndex];
        try
        {
            await RunWriteAsync(
                RazerHidBackendCapability.PollingRateWrite,
                () => IsPollingBusy,
                value => IsPollingBusy = value,
                async () =>
                {
                    InGamePollingEnabled = enabled;
                    SetInGamePollingSelection(wiredRate, wirelessRate);
                    mouse.InGamePollingRateEnabled = enabled;
                    mouse.InGamePollingRateWiredHertz = wiredRate;
                    mouse.InGamePollingRateWirelessHertz = wirelessRate;
                    var saved = false;
                    Exception? saveFailure = null;
                    try
                    {
                        saved = await _saveProfileAsync(cancellationToken);
                    }
                    catch (InvalidDataException)
                    {
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        saveFailure = exception;
                    }
                    if (saved)
                    {
                        _operationStatusOverride = AppStrings.Text("RazerHidOperationSaved");
                        return;
                    }

                    mouse.InGamePollingRateEnabled = previousEnabled;
                    mouse.InGamePollingRateWiredHertz = previousWired;
                    mouse.InGamePollingRateWirelessHertz = previousWireless;
                    InGamePollingEnabled = previousUiEnabled;
                    SetInGamePollingSelection(previousUiWired, previousUiWireless);
                    if (saveFailure is OperationCanceledException &&
                        cancellationToken.IsCancellationRequested)
                    {
                        throw saveFailure;
                    }
                    throw new RazerHidSettingProfileSaveException(
                        "RazerHid in-game polling setting could not be saved.");
                },
                cancellationToken);
        }
        finally
        {
            NotifyInGamePollingSelection();
        }
    }

    private int ResolveConfiguredInGameRate(int? rate)
    {
        var desired = rate ?? NagaV3ProInGamePolling.DefaultRateHertz;
        var index = IndexOf(PollingOptions, desired);
        if (index >= 0)
        {
            return PollingOptions[index];
        }

        var defaultIndex = IndexOf(PollingOptions, NagaV3ProInGamePolling.DefaultRateHertz);
        return PollingOptions.Count == 0
            ? desired
            : PollingOptions[defaultIndex >= 0 ? defaultIndex : PollingOptions.Count - 1];
    }

    private MouseProfileSettings? ReadDeviceMouseSettings() =>
        _getActiveProfile is null
            ? null
            : ReadProfile(settings => settings.Viper);

    private void SetInGamePollingSelection(int wiredRate, int wirelessRate)
    {
        _selectedInGamePollingWiredRate = wiredRate;
        _selectedInGamePollingWirelessRate = wirelessRate;
        OnPropertyChanged(nameof(SelectedInGamePollingWiredRateIndex));
        OnPropertyChanged(nameof(SelectedInGamePollingWirelessRateIndex));
    }

    private void NotifyInGamePollingSelection()
    {
        OnPropertyChanged(nameof(InGamePollingEnabled));
        OnPropertyChanged(nameof(SelectedInGamePollingWiredRateIndex));
        OnPropertyChanged(nameof(SelectedInGamePollingWirelessRateIndex));
        OnPropertyChanged(nameof(CanEditInGamePollingRates));
    }
}
