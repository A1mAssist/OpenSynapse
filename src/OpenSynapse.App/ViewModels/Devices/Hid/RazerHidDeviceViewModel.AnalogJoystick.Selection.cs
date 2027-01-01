namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private byte? _selectedAnalogJoystickKeyId;

    public byte? SelectedAnalogJoystickKeyId => _selectedAnalogJoystickKeyId;

    public AnalogJoystickKeyViewModel? SelectedAnalogJoystickRow
    {
        get => _analogJoystickRows.FirstOrDefault(row => row.KeyId == _selectedAnalogJoystickKeyId);
        set
        {
            if (value is not null && _analogJoystickRows.Contains(value))
            {
                SelectAnalogJoystickKey(value.KeyId);
            }
        }
    }

    public bool HasSelectedAnalogJoystickRow => SelectedAnalogJoystickRow is not null;
    public string AnalogJoystickSelectionHintText => AppStrings.Text("GamepadRemapSelectionHint");
    public string AnalogJoystickAllMappingsText => AppStrings.Text("GamepadRemapAllMappings");

    public string SelectedAnalogJoystickKeyText
    {
        get
        {
            var key = _analogKeyKeys.FirstOrDefault(key => key.KeyId == _selectedAnalogJoystickKeyId);
            return key is null
                ? AppStrings.Text("GamepadRemapPhysicalKey")
                : AppStrings.FormatText(SupportedAnalogJoystickKeyIds.Contains(key.KeyId)
                    ? "GamepadRemapSelectedKey"
                    : "GamepadRemapUnsupportedKey", key.Label);
        }
    }

    public void SelectAnalogJoystickKey(byte keyId)
    {
        if (!_analogKeyKeys.Any(key => key.KeyId == keyId) ||
            _selectedAnalogJoystickKeyId == keyId)
        {
            return;
        }

        _selectedAnalogJoystickKeyId = keyId;
        NotifyAnalogJoystickSelectionChanged();
    }

    internal void FocusAnalogJoystickKey(byte keyId)
    {
        if (_analogKeyKeys.Any(key => key.KeyId == keyId)) SelectAnalogJoystickKey(keyId);
        else if (_selectedAnalogJoystickKeyId.HasValue)
        {
            _selectedAnalogJoystickKeyId = null;
            NotifyAnalogJoystickSelectionChanged();
        }
    }

    private void NotifyAnalogJoystickSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedAnalogJoystickKeyId));
        OnPropertyChanged(nameof(SelectedAnalogJoystickRow));
        OnPropertyChanged(nameof(HasSelectedAnalogJoystickRow));
        OnPropertyChanged(nameof(SelectedAnalogJoystickKeyText));
    }
}
