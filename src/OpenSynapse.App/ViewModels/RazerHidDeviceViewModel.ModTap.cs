using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private bool _isModTapBusy;
    private bool _modTapKnown;
    private bool _modTapEnabled;
    private bool _confirmedModTapEnabled;
    private byte? _modTapProfileId;
    private DateTimeOffset _nextModTapRead;
    private string _modTapStatusText = AppStrings.Text("RazerModTapReading");

    public Visibility ModTapVisibility => VisibleWhen(
        Has(RazerHidBackendCapability.ModTapRead) &&
        Has(RazerHidBackendCapability.ModTapWrite));

    public bool IsModTapBusy
    {
        get => _isModTapBusy;
        private set => SetBusy(ref _isModTapBusy, value, nameof(CanReadModTap), canWriteProperty: nameof(CanEditModTap));
    }

    public bool CanReadModTap =>
        Has(RazerHidBackendCapability.ModTapRead) && !IsModTapBusy;

    public bool CanEditModTap =>
        CanUse(RazerHidBackendCapability.ModTapWrite) &&
        Has(RazerHidBackendCapability.ModTapRead) &&
        _modTapKnown && !IsModTapBusy;

    public bool ModTapEnabled
    {
        get => _modTapEnabled;
        set => SetField(ref _modTapEnabled, value);
    }

    public string ModTapStatusText
    {
        get => _modTapStatusText;
        private set => SetField(ref _modTapStatusText, value);
    }

    public Task LoadModTapAsync(CancellationToken cancellationToken = default) =>
        LoadModTapAsync(false, cancellationToken);

    private async Task LoadModTapAsync(bool syncWorkingCopy, CancellationToken token)
    {
        if (!CanReadModTap) return;

        IsModTapBusy = true;
        _modTapKnown = false;
        _modTapProfileId = null;
        try
        {
            if (syncWorkingCopy && CanUse(RazerHidBackendCapability.ModTapWrite) &&
                RazerHidDeviceService.UsesOnboardProfilePointer(Connection.Definition.ProductId))
            {
                var result = await RazerKeyboardModTap.ApplyAsync(_service, Connection, null, ActiveOnboardProfileId, token);
                if (result.Slot == ActiveOnboardProfileId) ShowModTap(result.Slot, result.Enabled);
                return;
            }

            var slot = await _service.ResolveActiveProfileIdAsync(Connection, false, token);
            var layout = await _service.GetKeyboardLayoutIdAsync(Connection, token);
            var keys = RazerKeyboardModTap.GetKeyIds(Connection.Definition.ProductId, layout);
            var table = await RazerKeyboardModTap.ReadAsync(_service, Connection, slot, keys, token);
            token.ThrowIfCancellationRequested();
            ShowModTap(slot, RazerKeyboardModTap.IsEnabled(table));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ModTapStatusText = AppStrings.Text("RazerModTapUnavailable");
            HandleOptionalFailure(exception, RazerHidBackendCapability.ModTapRead);
        }
        finally
        {
            _nextModTapRead = DateTimeOffset.UtcNow.AddSeconds(30);
            IsModTapBusy = false;
        }
    }

    // A bad assignment or a UI exception belongs to the card, not to the HID endpoint.
    private static bool IsModTapChannelFailure(Exception error) =>
        error is IOException or Win32Exception or UnauthorizedAccessException or RazerEndpointContentionException ||
        unchecked((uint)error.HResult) is 0x8007048F or 0x8007045D; // DEVICE_NOT_CONNECTED, IO_DEVICE

    private void ShowModTap(byte slot, bool enabled)
    {
        _modTapProfileId = slot;
        _modTapKnown = true;
        ModTapEnabled = _confirmedModTapEnabled = enabled;
        ModTapStatusText = AppStrings.Text(enabled ? "RazerModTapStatusOn" : "RazerModTapStatusOff");
    }

    [ProfileSetting("keyboard.mod-tap", DeviceCategory.Keyboard, powerScoped: true)]
    public Task ApplyModTapAsync(CancellationToken cancellationToken = default) =>
        RunZoneWriteAsync(
            () => CanEditModTap,
            () => IsModTapBusy,
            value => IsModTapBusy = value,
            async () =>
            {
                if (_modTapProfileId is not { } editedSlot) return;
                var desired = ModTapEnabled;
                var previous = _confirmedModTapEnabled;
                var profile = _getActiveProfile?.Invoke();
                var saved = ReadProfile(settings => settings.Keyboard.ModTapEnabled, profile);
                try
                {
                    var result = await RazerKeyboardModTap.ApplyAsync(_service, Connection, desired, editedSlot, cancellationToken);
                    ShowModTap(result.Slot, result.Enabled);
                    if (result.Slot != editedSlot) return; // Drop a pending edit after a physical slot change.
                    await SaveProfileAsync(
                        settings => settings.Keyboard.ModTapEnabled = desired,
                        settings => settings.Keyboard.ModTapEnabled = saved,
                        () => ShowModTap(editedSlot, previous), result.Restore, cancellationToken, profile);
                }
                catch (Exception error)
                {
                    ModTapEnabled = _confirmedModTapEnabled = previous;
                    if (error is AggregateException or RazerHidSettingProfileSaveException { RollbackFailed: true })
                    {
                        _modTapKnown = false;
                        _modTapProfileId = null;
                        ModTapStatusText = AppStrings.Text("RazerModTapUnavailable");
                    }
                    throw;
                }
            },
            cancellationToken);
}
