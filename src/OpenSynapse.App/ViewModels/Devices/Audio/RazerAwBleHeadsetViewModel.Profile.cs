using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerAwBleHeadsetViewModel
{
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;

    public RazerAwBleHeadsetViewModel(
        RazerBleDevice device,
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null)
        : this(
            device,
            cancellationToken => ConnectAsync(device, diagnostic, cancellationToken),
            getProfile,
            saveProfile)
    {
    }

    internal RazerAwBleHeadsetViewModel(
        RazerBleDevice device,
        Func<CancellationToken, Task<RazerAwBleHeadsetService?>> connect,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null)
    {
        _device = device;
        _connect = connect ?? throw new ArgumentNullException(nameof(connect));
        _getProfile = getProfile;
        _saveProfile = saveProfile;
        ShowKnownControls();
    }

    private string ProfileDeviceKey => "ble:" + _device.Id;

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed || _service is null) return;
            _isBusy = true;
            _eqReadback.Invalidate();
            NotifyBusy();
            SetError(string.Empty);
            OperationStatusText = string.Empty;
            await ApplyPersistedProfileCoreAsync(powerSource, cancellationToken);
            await LoadControlsAsync(cancellationToken);
        }
        finally
        {
            _isBusy = false;
            NotifyBusy();
            _sessionGate.Release();
        }
    }

    private async Task ApplyPersistedProfileCoreAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken)
    {
        if (_disposed || _service is null || _getProfile?.Invoke() is not { } document)
        {
            return;
        }

        var descriptor = new DeviceDescriptor(
            ProfileDeviceKey,
            Name,
            0x1532,
            _device.ProductId,
            DeviceAccessState.Available,
            DeviceCapabilityState.PendingValidation,
            0,
            1,
            2,
            "aw-ble",
            DeviceCategory.Headset);
        var applier = new HeadsetPeripheralProfileApplier(
            (_, _) => Task.FromResult<RazerAwBleHeadsetService?>(_service));
        var result = await applier.ApplyAsync(
            new DeviceProfileApplyContext(
                document,
                descriptor,
                powerSource,
                ProfileResolver.Resolve(document, descriptor, powerSource)),
            cancellationToken);
        if (result.Status == ProfileDeviceApplyStatus.Failed)
            SetError(AppStrings.FormatText("AwBleHeadsetErrorWrite", string.Join("; ",
                result.Items.Where(item => item.Status == ProfileSettingApplyStatus.Failed)
                    .Select(item => $"{item.Key}: {item.Error}"))));
    }

    private async Task RunWriteAsync<T>(
        bool canApply,
        Func<RazerAwBleHeadsetService, Task<T>> write,
        Action<T> apply,
        Func<T, CancellationToken, Task<bool>>? persist = null,
        Func<CancellationToken, Task<T>>? readPrevious = null,
        Func<T, CancellationToken, Task>? restorePrevious = null)
    {
        if (!canApply || _disposed || _service is null || _isBusy)
        {
            return;
        }

        _isBusy = true;
        _eqReadback.Invalidate();
        NotifyBusy();
        T? previous = default;
        var hasPrevious = false;
        var writeAttempted = false;
        var entered = false;
        var document = _getProfile?.Invoke();
        var profileName = document?.ActiveProfileName;
        string? recoveryError = null;
        try
        {
            await _sessionGate.WaitAsync();
            entered = true;
            if (_disposed || _service is null) return;
            if (persist is not null && readPrevious is not null)
            {
                previous = await readPrevious(CancellationToken.None);
                hasPrevious = true;
            }

            writeAttempted = true;
            var result = await write(_service);
            apply(result);
            if (persist is not null &&
                (!ReferenceEquals(document, _getProfile?.Invoke()) || document?.ActiveProfileName != profileName ||
                 !await persist(result, CancellationToken.None)))
            {
                await RollbackAsync();
                OperationStatusText = string.Empty;
                ShowWriteError(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
                return;
            }

            OperationStatusText = AppStrings.Text("AwBleHeadsetSaved");
            SetError(string.Empty);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (writeAttempted)
            {
                await RollbackAsync();
            }

            OperationStatusText = string.Empty;
            ShowWriteError(AppStrings.FormatText("AwBleHeadsetErrorWrite", exception.Message));
        }
        catch (OperationCanceledException)
        {
            if (writeAttempted) await RollbackAsync();
            OperationStatusText = string.Empty;
            if (recoveryError is not null) ShowWriteError(string.Empty);
            throw;
        }
        finally
        {
            if (entered && ((!hasPrevious && !writeAttempted) || recoveryError is not null))
            {
                _service?.Dispose();
                _service = null;
                HideControls();
            }
            if (entered) _sessionGate.Release();
            _isBusy = false;
            NotifyBusy();
        }

        async Task RollbackAsync()
        {
            if (!hasPrevious || restorePrevious is null)
            {
                return;
            }

            try
            {
                await restorePrevious(previous!, CancellationToken.None);
                apply(previous!);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                recoveryError = exception.Message;
                if (readPrevious is null) return;
                try { apply(await readPrevious(CancellationToken.None)); }
                catch (Exception readException) when (IsExpected(readException))
                {
                    recoveryError += "; " + readException.Message;
                }
            }
        }

        void ShowWriteError(string message) => SetError(recoveryError is null ? message :
            message + "\n" + AppStrings.FormatText("AwBleHeadsetErrorWrite", recoveryError));
    }

    private Task<bool> PersistHeadsetAsync(
        Action<HeadsetProfileSettings> mutate,
        CancellationToken cancellationToken) =>
        HeadsetProfilePersistence.SaveAsync(
            _getProfile?.Invoke(),
            _saveProfile,
            ProfileDeviceKey,
            mutate,
            cancellationToken);

    private Task<bool> PersistVolumeAsync(byte applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(headset => headset.VolumePercent = applied, cancellationToken);

    private Task<bool> PersistSidetoneAsync(byte applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(headset => headset.SideTone = applied, cancellationToken);

    private Task<bool> PersistGameModeAsync(bool applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(headset => headset.GameModeEnabled = applied, cancellationToken);

    private Task<bool> PersistDndAsync(bool applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(headset => headset.Dnd = applied, cancellationToken);

    private Task<bool> PersistEqPresetAsync(byte applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(
            headset => headset.EqPreset = applied.ToString(CultureInfo.InvariantCulture),
            cancellationToken);

    private Task<bool> PersistAutoPowerOffAsync(int applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(headset => headset.AutoShutdownMinutes = applied, cancellationToken);

    private Task<bool> PersistBassAsync(byte applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(headset => headset.Bass = applied, cancellationToken);

    private Task<bool> PersistHapticsAsync(byte applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(headset => headset.HapticsStrength = applied, cancellationToken);

    private Task<bool> PersistMicEqPresetAsync(byte applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(
            headset => headset.MicEqPreset = applied.ToString(CultureInfo.InvariantCulture),
            cancellationToken);

    private Task<bool> PersistCustomEqAsync(
        CustomEqSnapshot applied,
        CancellationToken cancellationToken) =>
        PersistHeadsetAsync(
            headset =>
            {
                headset.EqPreset = applied.Preset.ToString(CultureInfo.InvariantCulture);
                headset.EqBands = applied.Levels
                    .Select((level, index) => (Level: level, Frequency: CustomEqFrequencies[index]))
                    .ToDictionary(
                        item => item.Frequency.ToString(CultureInfo.InvariantCulture),
                        item => (int)item.Level,
                        StringComparer.OrdinalIgnoreCase);
            },
            cancellationToken);

    private Task<bool> PersistMicCustomEqAsync(
        CustomEqSnapshot applied,
        CancellationToken cancellationToken) =>
        PersistHeadsetAsync(
            headset =>
            {
                headset.MicEqPreset = applied.Preset.ToString(CultureInfo.InvariantCulture);
                headset.MicEqBands = applied.Levels
                    .Select((level, index) => (Level: level, Frequency: MicCustomEqFrequencies[index]))
                    .ToDictionary(
                        item => item.Frequency.ToString(CultureInfo.InvariantCulture),
                        item => (int)item.Level,
                        StringComparer.OrdinalIgnoreCase);
            },
            cancellationToken);

    private Task<bool> PersistChromaBrightnessAsync(byte applied, CancellationToken cancellationToken) =>
        PersistHeadsetAsync(headset => headset.ChromaBrightness = applied, cancellationToken);

    private Task<bool> PersistChromaEffectAsync(
        RazerAwChromaState applied,
        CancellationToken cancellationToken) =>
        PersistHeadsetAsync(
            headset =>
            {
                headset.ChromaEffect = applied.Effect.ToString();
                headset.ChromaParameters ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                headset.ChromaParameters["primary"] = Convert.ToHexString(applied.PrimaryColor);
                headset.ChromaParameters["secondary"] = Convert.ToHexString(applied.SecondaryColor);
            },
            cancellationToken);

    private readonly record struct CustomEqSnapshot(byte Preset, IReadOnlyList<sbyte> Levels);
}
