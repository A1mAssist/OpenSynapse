using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>One entry in the group selector; enum values stay stable for the action encoder.</summary>
public sealed record RazerMappingGroupOption(RazerHidMappingGroup Group, string Name);

internal static class RazerMappingText
{
    private static readonly string[] GroupKeys =
    [
        "RazerMappingGroupKeep",
        "RazerMappingGroupOff",
        "RazerMappingGroupMouseButton",
        "RazerMappingGroupKeyboardKey",
        "RazerMappingGroupDpi",
        "RazerMappingGroupProfile",
        "RazerMappingGroupMediaKey",
        "RazerMappingGroupPowerKey",
        "RazerMappingGroupDoubleClick",
        "RazerMappingGroupScrollWheelMode",
        "RazerMappingGroupDedicatedKey",
        "RazerMappingGroupWindowsShortcut",
        "RazerMappingGroupHyperShiftToggle",
        "RazerMappingGroupMacro",
        "RazerMappingGroupTurboKey",
        "RazerMappingGroupTurboButton",
        "RazerMappingGroupDpiClutch",
        "RazerMappingGroupProfileSpecific",
        "RazerMappingGroupSoftwareProfile",
        "RazerMappingGroupKeymap",
        "RazerMappingGroupGamepadAxis",
        "RazerMappingGroupGamepadButton",
        "RazerMappingGroupSoftwareProfileNavigation",
    ];

    public static IReadOnlyList<RazerMappingGroupOption> GroupOptions(
        bool includeMacro,
        bool hostOnly = false) =>
        GroupKeys
            .Select((key, index) => new RazerMappingGroupOption(
                (RazerHidMappingGroup)index, AppStrings.Text(key)))
            .Where(option => includeMacro || option.Group != RazerHidMappingGroup.Macro)
            // These keys have no firmware assignment; only host-side actions
            // (none, off, software shortcut or software macro) can be saved.
            .Where(option => !hostOnly ||
                option.Group is RazerHidMappingGroup.Keep or
                    RazerHidMappingGroup.Off or
                    RazerHidMappingGroup.WindowsShortcut or
                    RazerHidMappingGroup.SoftwareProfile or
                    RazerHidMappingGroup.SoftwareProfileNavigation or
                    RazerHidMappingGroup.Macro)
            .ToArray();
}

/// <summary>One selectable onboard macro slot.</summary>
public sealed record RazerMacroSlotOption(byte Id, string Name);

/// <summary>One real onboard profile slot reported by the connected device.</summary>
public sealed record RazerOnboardProfileOption(byte Id, string Name);

public sealed partial class RazerHidMappingRowViewModel : INotifyPropertyChanged
{
    private IReadOnlyList<RazerHidMacroOption> _localMacros;
    private readonly bool _canUseSoftwareMacro;
    private readonly bool _macroUnsupported;
    private bool _canUseOnboardMacro;
    private readonly IReadOnlyList<RazerMappingGroupOption> _groupOptions;
    private readonly IRazerMappingActionCatalog _catalog;
    private int _groupIndex;
    private int _optionIndex;
    private int _modifierIndex;
    private double _turboRate = 7;
    private double _profileId = 1;
    private double _dpiClutchX = 800;
    private double _dpiClutchY = 800;
    private int _macroPlaybackIndex;
    private int _macroTargetIndex;
    private double _macroRepeatCount = 1;
    private string _macroErrorText = string.Empty;
    private string _macroSlotWarningText = string.Empty;
    private IReadOnlyList<string> _optionNames = [];
    private IReadOnlyList<RazerMacroSlotOption> _macroSlots = [];
    private int _selectedMacroSlotIndex;
    private string _currentActionText = "--";
    private string _buttonName = string.Empty;
    private IReadOnlyList<string> _softwareProfiles;
    private string? _softwareProfile;
    private bool _refreshingProfileOptions;
    private IReadOnlyList<RazerOnboardProfileOption> _onboardProfileChoices = [];

    internal RazerHidMappingRowViewModel(
        byte buttonId,
        IReadOnlyList<RazerHidMacroOption> localMacros,
        bool canUseOnboardMacro,
        bool canUseSoftwareMacro,
        IRazerMappingActionCatalog catalog,
        bool hostOnly = false,
        IReadOnlyList<string>? softwareProfiles = null,
        IReadOnlyList<RazerOnboardProfileOption>? onboardProfiles = null)
    {
        _localMacros = localMacros;
        _softwareProfiles = softwareProfiles ?? [];
        _onboardProfileChoices = onboardProfiles ?? [];
        IsHostOnly = hostOnly;
        _canUseOnboardMacro = canUseOnboardMacro && localMacros.Count > 0 && !hostOnly;
        _macroUnsupported = !canUseSoftwareMacro && !canUseOnboardMacro;
        // Software macros come from the local library, so the group must stay visible
        // before the first macro exists; CanApply still needs a real macro.
        _canUseSoftwareMacro = canUseSoftwareMacro;
        _macroTargetIndex = _canUseOnboardMacro ? (int)MacroExecutionTarget.Onboard : (int)MacroExecutionTarget.Software;
        _catalog = catalog;
        _groupOptions = RazerMappingText.GroupOptions(
            _canUseOnboardMacro || _canUseSoftwareMacro, hostOnly)
            .Where(option => option.Group is RazerHidMappingGroup.SoftwareProfile or
                    RazerHidMappingGroup.SoftwareProfileNavigation
                ? canUseSoftwareMacro &&
                  (option.Group == RazerHidMappingGroup.SoftwareProfileNavigation || softwareProfiles is not null)
                : catalog.SupportsGroup(option.Group))
            .Where(option => catalog is not RazerNagaMappingActionCatalog || canUseSoftwareMacro ||
                option.Group != RazerHidMappingGroup.WindowsShortcut).ToArray();
        ButtonId = buttonId;
        var buttonName = catalog.DescribeButton(buttonId);
        ButtonNameIsFallback = buttonName.StartsWith("Button ", StringComparison.Ordinal);
        ButtonName = RazerMappingButtonNames.Localize(buttonName);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public byte ButtonId { get; }
    public bool IsHostOnly { get; }
    public string ButtonName
    {
        get => _buttonName;
        private set
        {
            if (_buttonName == value) return;
            _buttonName = value;
            OnPropertyChanged();
        }
    }

    internal void SetButtonName(string name) => ButtonName = RazerMappingButtonNames.Localize(name);

    /// <summary>Option index the row was last loaded or applied with.</summary>
    internal int LoadedOptionIndex { get; set; } = -1;

    internal bool ButtonNameIsFallback { get; }

    internal static void ApplyButtonNames(
        IEnumerable<RazerHidMappingRowViewModel> rows,
        IReadOnlyDictionary<byte, string>? names,
        ushort productId = 0)
    {
        foreach (var row in rows)
        {
            // Firmware-key-id keyboards reuse low ids such as 100 for real keys
            // (numpad *), so the private report codes must not rename those rows.
            if (productId != 0 &&
                RazerLegacyMouseMappingCatalog.Find(productId) is null &&
                !RazerHuntsmanV3ProKeys.UsesFirmwareKeyIds(productId) &&
                !RazerNagaSideButtonResolver.IsNagaProduct(productId, null) &&
                RazerPrivateKeyCatalog.IsPrivate(productId, row.ButtonId))
            {
                row.SetButtonName(RazerPrivateKeyCatalog.Describe(productId, row.ButtonId));
                continue;
            }

            if (!row.ButtonNameIsFallback) continue;
            if (names is not null && names.TryGetValue(row.ButtonId, out var name))
            {
                row.SetButtonName(name);
            }
        }
    }
    public IReadOnlyList<string> GroupNames => _groupOptions.Select(option => option.Name).ToArray();
    public IReadOnlyList<string> ModifierNames => RazerHidMappingActions.ModifierNames
        .Select(RazerMappingActionNames.Localize).ToArray();
    public string CurrentActionText
    {
        get => _currentActionText;
        internal set
        {
            if (_currentActionText == value) return;
            _currentActionText = value;
            OnPropertyChanged();
        }
    }

    public string SelectedActionText
    {
        get
        {
            if (Group == RazerHidMappingGroup.Keep) return CurrentActionText;
            if (Group == RazerHidMappingGroup.SoftwareProfile)
                return _softwareProfile is { } profile
                    ? AppStrings.FormatText("RazerMappingSoftwareProfileApplied", profile)
                    : CurrentActionText;
            if (Group == RazerHidMappingGroup.SoftwareProfileNavigation)
                return SoftwareNavigation is { } navigation
                    ? RazerMappingActionNames.SoftwareProfileNavigationName(navigation)
                    : CurrentActionText;
            if (Group == RazerHidMappingGroup.Macro)
            {
                if (_optionIndex < 0 || _optionIndex >= _localMacros.Count) return CurrentActionText;
                var name = _localMacros[_optionIndex].Name;
                if (MacroTarget == MacroExecutionTarget.Software)
                    return HasMacroError ? MacroErrorText : AppStrings.FormatText("RazerMappingMacroSoftwareApplied", name);
                return (RazerHidMacroPlayback)_macroPlaybackIndex switch
                {
                    RazerHidMacroPlayback.Repeat =>
                        AppStrings.FormatText("RazerMappingMacroCurrentRepeat", name, MacroRepeatCount),
                    RazerHidMacroPlayback.Once => AppStrings.FormatText("RazerMappingMacroCurrentOnce", name),
                    RazerHidMacroPlayback.Hold => AppStrings.FormatText("RazerMappingMacroCurrentHold", name),
                    RazerHidMacroPlayback.Toggle => AppStrings.FormatText("RazerMappingMacroCurrentToggle", name),
                    _ => AppStrings.FormatText("RazerMappingMacroCurrentSequence", name),
                };
            }
            return CreateAction() is { } action
                ? RazerMappingActionNames.Localize(_catalog.Describe(action.FunctionId, action.Data))
                : CurrentActionText;
        }
    }

    public IReadOnlyList<string> OptionNames
    {
        get => _optionNames;
        private set
        {
            _optionNames = value;
            OnPropertyChanged();
        }
    }

    public RazerHidMappingGroup Group => (RazerHidMappingGroup)_groupIndex;

    public int GroupOptionIndex
    {
        get
        {
            for (var index = 0; index < _groupOptions.Count; index++)
            {
                if ((int)_groupOptions[index].Group == _groupIndex) return index;
            }
            return 0;
        }
        set
        {
            if (_groupOptions.Count == 0) return;
            // ComboBox pushes -1 while its items are being replaced. Clamping
            // that to 0 would rewrite a loaded macro row as "Keep" and the next
            // save would clear the macro that the row still owns.
            if (value < 0 || value >= _groupOptions.Count) return;
            var group = (int)_groupOptions[value].Group;
            if (_groupIndex == group) return;
            GroupIndex = group;
        }
    }

    public int GroupIndex
    {
        get => _groupIndex;
        set
        {
            if (_groupIndex == value) return;
            _groupIndex = value;
            _optionIndex = 0;
            if (Group == RazerHidMappingGroup.SoftwareProfile)
            {
                _softwareProfile ??= _softwareProfiles.FirstOrDefault();
                RefreshSoftwareProfiles(_softwareProfiles);
            }
            else if (Group == RazerHidMappingGroup.SoftwareProfileNavigation)
            {
                OptionNames = SoftwareProfileNavigationNames;
            }
            else
            {
                OptionNames = _catalog.OptionNames(Group, _localMacros);
            }
            SetMacroValidation(string.Empty);
            SetMacroSlotWarning(string.Empty);
            OnPropertyChanged();
            OnPropertyChanged(nameof(OptionIndex));
            OnPropertyChanged(nameof(ActionHeader));
            OnPropertyChanged(nameof(ModifierVisibility));
            OnPropertyChanged(nameof(TurboRateVisibility));
            OnPropertyChanged(nameof(ProfileIdVisibility));
            OnPropertyChanged(nameof(ProfileChoiceVisibility));
            OnPropertyChanged(nameof(ProfileChoiceNames));
            OnPropertyChanged(nameof(SelectedProfileChoiceIndex));
            OnPropertyChanged(nameof(SoftwareNavigation));
            OnPropertyChanged(nameof(DpiClutchVisibility));
            OnPropertyChanged(nameof(OptionVisibility));
            OnPropertyChanged(nameof(MacroPlaybackVisibility));
            OnPropertyChanged(nameof(MacroRepeatVisibility));
            OnPropertyChanged(nameof(MacroSlotVisibility));
            OnPropertyChanged(nameof(MacroNoSlotVisibility));
            OnPropertyChanged(nameof(MacroTargetVisibility));
            OnPropertyChanged(nameof(MacroSectionVisibility));
            OnPropertyChanged(nameof(AdvancedSectionVisibility));
            OnPropertyChanged(nameof(SoftwareTriggerVisibility));
            OnPropertyChanged(nameof(OnboardBehaviorVisibility));
            OnPropertyChanged(nameof(MacroSoftwareHintVisibility));
            OnPropertyChanged(nameof(MacroOnboardHintVisibility));
            OnPropertyChanged(nameof(DedicatedKeyHintVisibility));
            OnPropertyChanged(nameof(MacroCreateHintVisibility));
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(CanSelectAction));
            OnPropertyChanged(nameof(SoftwareProfileHintVisibility));
            OnPropertyChanged(nameof(GroupOptionIndex));
            OnGamepadGroupChanged();
        }
    }

    public int OptionIndex
    {
        get => _optionIndex;
        set
        {
            // ComboBox pushes -1 while its item list is being replaced. Do not
            // let that wipe the macro selection the row already loaded.
            if (_refreshingProfileOptions || value < 0 || (_optionNames.Count > 0 && value >= _optionNames.Count))
            {
                return;
            }

            if (_optionIndex == value) return;
            _optionIndex = value;
            if (Group == RazerHidMappingGroup.SoftwareProfile && value < _optionNames.Count)
                _softwareProfile = _optionNames[value];
            OnPropertyChanged();
            OnPropertyChanged(nameof(SoftwareNavigation));
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(CanSelectAction));
            OnPropertyChanged(nameof(SoftwareProfileHint));
            OnGamepadOptionChanged();
        }
    }

    public int ModifierIndex
    {
        get => _modifierIndex;
        set
        {
            if (value < 0 || value >= RazerHidMappingActions.ModifierNames.Count || _modifierIndex == value) return;
            _modifierIndex = value;
            OnPropertyChanged();
        }
    }

    public double TurboRate
    {
        get => _turboRate;
        set
        {
            var normalized = double.IsFinite(value)
                ? Math.Clamp(Math.Round(value), 1, RazerTurboBindingResolver.MaximumRate)
                : _turboRate;
            if (_turboRate == normalized) return;
            _turboRate = normalized;
            OnPropertyChanged();
        }
    }

    public double TurboRateMaximum => RazerTurboBindingResolver.MaximumRate;

    public double ProfileId
    {
        get => _profileId;
        set
        {
            var normalized = double.IsFinite(value) ? Math.Clamp(Math.Round(value), 1, 255) : _profileId;
            if (_profileId == normalized) return;
            _profileId = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProfileChoiceNames));
            OnPropertyChanged(nameof(SelectedProfileChoiceIndex));
        }
    }

    private IReadOnlyList<RazerOnboardProfileOption> EffectiveOnboardProfileChoices()
    {
        if (_onboardProfileChoices.Count == 0) return _onboardProfileChoices;
        if (Group != RazerHidMappingGroup.ProfileSpecific ||
            _profileId < 1 || _profileId > byte.MaxValue) return _onboardProfileChoices;
        var id = (byte)_profileId;
        if (_onboardProfileChoices.Any(choice => choice.Id == id)) return _onboardProfileChoices;
        return [.._onboardProfileChoices, new RazerOnboardProfileOption(
            id, id.ToString(System.Globalization.CultureInfo.InvariantCulture))];
    }

    public IReadOnlyList<string> ProfileChoiceNames =>
        EffectiveOnboardProfileChoices().Select(choice => choice.Name).ToArray();

    public int SelectedProfileChoiceIndex
    {
        get
        {
            if (Group != RazerHidMappingGroup.ProfileSpecific) return -1;
            var choices = EffectiveOnboardProfileChoices();
            var id = (byte)Math.Clamp(Math.Round(_profileId), 1, byte.MaxValue);
            for (var index = 0; index < choices.Count; index++)
            {
                if (choices[index].Id == id) return index;
            }
            return -1;
        }
        set
        {
            if (Group != RazerHidMappingGroup.ProfileSpecific || value < 0) return;
            var choices = EffectiveOnboardProfileChoices();
            if (value >= choices.Count) return;
            if (choices[value].Id == (byte)Math.Clamp(Math.Round(_profileId), 1, byte.MaxValue)) return;
            ProfileId = choices[value].Id;
        }
    }

    internal void SetOnboardProfileChoices(IReadOnlyList<RazerOnboardProfileOption> choices)
    {
        if (_onboardProfileChoices.SequenceEqual(choices)) return;
        _onboardProfileChoices = choices;
        OnPropertyChanged(nameof(ProfileChoiceVisibility));
        OnPropertyChanged(nameof(ProfileIdVisibility));
        OnPropertyChanged(nameof(ProfileChoiceNames));
        OnPropertyChanged(nameof(SelectedProfileChoiceIndex));
        OnPropertyChanged(nameof(AdvancedSectionVisibility));
    }

    public double DpiClutchX
    {
        get => _dpiClutchX;
        set => SetDpi(ref _dpiClutchX, value);
    }

    public double DpiClutchY
    {
        get => _dpiClutchY;
        set => SetDpi(ref _dpiClutchY, value);
    }

    public double DpiClutchMaximum => _catalog is RazerLegacyMouseMappingActionCatalog legacy
        ? legacy.MaximumClutchDpi : 30000;

    public bool CanUseSoftwareMacro => _canUseSoftwareMacro;

    public bool CanUseOnboardMacro => _canUseOnboardMacro;

    public MacroExecutionTarget MacroTarget => (MacroExecutionTarget)_macroTargetIndex;

    public int MacroTargetIndex
    {
        get => _macroTargetIndex;
        set
        {
            var target = (MacroExecutionTarget)Math.Clamp(value, 0, 1);
            if (target == MacroExecutionTarget.Software && !_canUseSoftwareMacro)
            {
                target = MacroExecutionTarget.Onboard;
            }
            else if (target == MacroExecutionTarget.Onboard && !_canUseOnboardMacro)
            {
                target = MacroExecutionTarget.Software;
            }

            var normalized = (int)target;
            if (_macroTargetIndex == normalized) return;
            _macroTargetIndex = normalized;
            SetMacroValidation(string.Empty);
            SetMacroSlotWarning(string.Empty);
            OnPropertyChanged();
            OnPropertyChanged(nameof(MacroTarget));
            OnPropertyChanged(nameof(MacroSectionVisibility));
            OnPropertyChanged(nameof(MacroPlaybackVisibility));
            OnPropertyChanged(nameof(MacroRepeatVisibility));
            OnPropertyChanged(nameof(MacroSlotVisibility));
            OnPropertyChanged(nameof(MacroNoSlotVisibility));
            OnPropertyChanged(nameof(SoftwareTriggerVisibility));
            OnPropertyChanged(nameof(OnboardBehaviorVisibility));
            OnPropertyChanged(nameof(MacroSoftwareHintVisibility));
            OnPropertyChanged(nameof(MacroOnboardHintVisibility));
            OnPropertyChanged(nameof(CanApply));
        }
    }

    public IReadOnlyList<string> MacroTargetOptions => AppStrings.Texts(
        "RazerMappingMacroTargetSoftware", "RazerMappingMacroTargetOnboard");

    public IReadOnlyList<string> MacroPlaybackOptions => AppStrings.Texts(
        "RazerMappingMacroPlaybackOnce", "RazerMappingMacroPlaybackRepeat",
        "RazerMappingMacroPlaybackHold", "RazerMappingMacroPlaybackToggle",
        "RazerMappingMacroPlaybackSequence");

    public int MacroPlaybackIndex
    {
        get => _macroPlaybackIndex;
        set
        {
            if (value < 0) return;
            var clamped = Math.Clamp(value, 0, MacroPlaybackOptions.Count - 1);
            if (_macroPlaybackIndex == clamped) return;
            _macroPlaybackIndex = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MacroRepeatVisibility));
        }
    }

    public double MacroRepeatCount
    {
        get => _macroRepeatCount;
        set
        {
            var normalized = double.IsFinite(value)
                ? Math.Clamp(Math.Round(value), 1, byte.MaxValue)
                : _macroRepeatCount;
            if (_macroRepeatCount == normalized) return;
            _macroRepeatCount = normalized;
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<RazerMacroSlotOption> MacroSlots
    {
        get => _macroSlots;
        private set
        {
            _macroSlots = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MacroSlotNames));
            OnPropertyChanged(nameof(MacroSlotVisibility));
            OnPropertyChanged(nameof(MacroNoSlotVisibility));
            OnPropertyChanged(nameof(CanApply));
        }
    }

    public IReadOnlyList<string> MacroSlotNames => MacroSlots.Select(slot => slot.Name).ToArray();

    public int SelectedMacroSlotIndex
    {
        get => _selectedMacroSlotIndex;
        set
        {
            if (value < 0) return;
            var clamped = Math.Clamp(value, 0, Math.Max(0, MacroSlots.Count - 1));
            if (_selectedMacroSlotIndex == clamped) return;
            _selectedMacroSlotIndex = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApply));
        }
    }

    public byte? AssignedMacroSlot { get; private set; }

    /// <summary>The software macro this row showed on the last read.</summary>
    internal string? SoftwareMacroId { get; set; }

    internal string? SoftwareProfile => _softwareProfile;

    private static IReadOnlyList<string> SoftwareProfileNavigationNames =>
        ProfileSwitchActionCatalog.NavigationKinds
            .Select(RazerMappingActionNames.SoftwareProfileNavigationName).ToArray();

    internal ProfileSwitchKind? SoftwareNavigation =>
        Group == RazerHidMappingGroup.SoftwareProfileNavigation &&
        _optionIndex >= 0 && _optionIndex < ProfileSwitchActionCatalog.NavigationKinds.Count
            ? ProfileSwitchActionCatalog.NavigationKinds[_optionIndex]
            : null;

    internal void UseSoftwareProfile(string profileName)
    {
        _softwareProfile = profileName;
        GroupIndex = (int)RazerHidMappingGroup.SoftwareProfile;
        RefreshSoftwareProfiles(_softwareProfiles);
    }

    internal void UseSoftwareNavigation(ProfileSwitchKind kind)
    {
        var kinds = ProfileSwitchActionCatalog.NavigationKinds;
        var index = 0;
        while (index < kinds.Count && kinds[index] != kind) index++;
        if (index >= kinds.Count) return;
        GroupIndex = (int)RazerHidMappingGroup.SoftwareProfileNavigation;
        if (Group == RazerHidMappingGroup.SoftwareProfileNavigation)
        {
            if (_optionNames.Count != kinds.Count)
                OptionNames = SoftwareProfileNavigationNames;
            OptionIndex = index;
        }
    }

    internal void RefreshSoftwareProfiles(IReadOnlyList<string> profiles)
    {
        _softwareProfiles = profiles;
        if (Group == RazerHidMappingGroup.SoftwareProfileNavigation)
        {
            OnPropertyChanged(nameof(SoftwareProfileHint));
            return;
        }
        if (Group != RazerHidMappingGroup.SoftwareProfile) return;
        var names = profiles.ToList();
        if (_softwareProfile is not null && !names.Contains(_softwareProfile, StringComparer.Ordinal))
            names.Add(_softwareProfile);
        _refreshingProfileOptions = true;
        try
        {
            _optionIndex = names.FindIndex(name => StringComparer.Ordinal.Equals(name, _softwareProfile));
            OptionNames = names;
            OnPropertyChanged(nameof(OptionIndex));
        }
        finally { _refreshingProfileOptions = false; }
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanSelectAction));
        OnPropertyChanged(nameof(SoftwareProfileHint));
    }

    public Visibility SoftwareProfileHintVisibility => Group is RazerHidMappingGroup.SoftwareProfile or
        RazerHidMappingGroup.SoftwareProfileNavigation
        ? Visibility.Visible : Visibility.Collapsed;

    public string SoftwareProfileHint => Group == RazerHidMappingGroup.SoftwareProfileNavigation
        ? _softwareProfiles.Count < 2
            ? AppStrings.Text("RazerMappingSoftwareProfileNavNeedsTwo")
            : AppStrings.Text("RazerMappingSoftwareProfileNavHint")
        : HasSoftwareProfileTarget
            ? AppStrings.Text("RazerMappingSoftwareProfileHint")
            : AppStrings.FormatText("RazerMappingSoftwareProfileMissing", _softwareProfile ?? string.Empty);

    internal bool HasSoftwareProfileTarget => _softwareProfile is not null &&
        _softwareProfiles.Contains(_softwareProfile, StringComparer.Ordinal);

    public bool CanSelectAction => IsAssignmentReadable;

    internal void RefreshMacroOptions(
        IReadOnlyList<RazerHidMacroOption> macros, int selectedIndex, int loadedIndex)
    {
        _localMacros = macros;
        if (Group == RazerHidMappingGroup.Macro)
        {
            OptionNames = _catalog.OptionNames(Group, macros);
            // Deleted selections stay empty even when a new macro occupies the old index.
            _optionIndex = selectedIndex;
            LoadedOptionIndex = loadedIndex;
            OnPropertyChanged(nameof(OptionIndex));
        }
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(MacroCreateHintVisibility));
    }

    public byte SelectedMacroSlotId => MacroSlots.Count == 0
        ? (byte)0
        : MacroSlots[Math.Clamp(_selectedMacroSlotIndex, 0, MacroSlots.Count - 1)].Id;

    public Visibility ModifierVisibility => _groupIndex == (int)RazerHidMappingGroup.KeyboardKey ||
        _groupIndex == (int)RazerHidMappingGroup.TurboKey
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility TurboRateVisibility => _groupIndex == (int)RazerHidMappingGroup.TurboKey ||
        _groupIndex == (int)RazerHidMappingGroup.TurboButton
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility ProfileChoiceVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.ProfileSpecific && _onboardProfileChoices.Count > 0
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility ProfileIdVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.ProfileSpecific && _onboardProfileChoices.Count == 0
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility DpiClutchVisibility => _groupIndex == (int)RazerHidMappingGroup.DpiClutch
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility MacroTargetVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.Macro && _canUseSoftwareMacro && _canUseOnboardMacro
            ? Visibility.Visible
            : Visibility.Collapsed;
    /// <summary>Whether the whole macro section applies to this row.</summary>
    public Visibility MacroSectionVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.Macro && (_canUseOnboardMacro || _canUseSoftwareMacro)
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility DedicatedKeyHintVisibility => Group == RazerHidMappingGroup.RazerKey
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MacroCreateHintVisibility => Group == RazerHidMappingGroup.Macro && _localMacros.Count == 0
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AdvancedSectionVisibility =>
        TurboRateVisibility == Visibility.Visible || ProfileIdVisibility == Visibility.Visible ||
        ProfileChoiceVisibility == Visibility.Visible ||
        DpiClutchVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SoftwareTriggerVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.Macro && MacroTarget == MacroExecutionTarget.Software
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility OnboardBehaviorVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.Macro && MacroTarget == MacroExecutionTarget.Onboard
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility MacroPlaybackVisibility => OnboardBehaviorVisibility;
    public Visibility MacroRepeatVisibility =>
        OnboardBehaviorVisibility == Visibility.Visible &&
        _macroPlaybackIndex == (int)RazerHidMacroPlayback.Repeat
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility MacroSoftwareHintVisibility => SoftwareTriggerVisibility;
    public Visibility MacroOnboardHintVisibility => OnboardBehaviorVisibility;
    public Visibility MacroUnsupportedVisibility =>
        _macroUnsupported ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MacroErrorVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.Macro && _macroErrorText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    public string MacroErrorText => _macroErrorText;
    public Visibility MacroSlotWarningVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.Macro && _macroSlotWarningText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    public string MacroSlotWarningText => _macroSlotWarningText;
    public Visibility OptionVisibility => _groupIndex == (int)RazerHidMappingGroup.Keep
        ? Visibility.Collapsed
        : Visibility.Visible;
    public Visibility MacroSlotVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.Macro &&
        MacroTarget == MacroExecutionTarget.Onboard && _canUseOnboardMacro && MacroSlots.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility MacroNoSlotVisibility =>
        _groupIndex == (int)RazerHidMappingGroup.Macro &&
        MacroTarget == MacroExecutionTarget.Onboard && _canUseOnboardMacro && MacroSlots.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    public string ActionHeader => Group == RazerHidMappingGroup.Macro
        ? AppStrings.Text("RazerMappingMacroHeader")
        : Group == RazerHidMappingGroup.SoftwareProfile
        ? AppStrings.Text("RazerMappingSoftwareProfileTarget")
        : AppStrings.Text("RazerMappingActionColumn");
    public bool CanApply => IsAssignmentReadable && _groupIndex > 0 &&
        (Group == RazerHidMappingGroup.SoftwareProfile
            ? _canUseSoftwareMacro && HasSoftwareProfileTarget
            : Group == RazerHidMappingGroup.SoftwareProfileNavigation
            ? _canUseSoftwareMacro && SoftwareNavigation is not null
            : _catalog.SupportsGroup(Group)) &&
        (_catalog is not RazerNagaMappingActionCatalog ||
         Group != RazerHidMappingGroup.WindowsShortcut || _canUseSoftwareMacro) &&
        (Group != RazerHidMappingGroup.Macro ||
         _optionIndex >= 0 && _optionIndex < _localMacros.Count &&
         !HasMacroError &&
         (MacroTarget == MacroExecutionTarget.Software
             ? _canUseSoftwareMacro
             : _canUseOnboardMacro && MacroSlots.Count > 0));

    /// <summary>
    /// A row the device would not answer is not in this device's table (the button list can
    /// carry ids the key table does not have). Writing it would land on another entry, so the
    /// row stays read-only.
    /// </summary>
    internal bool IsAssignmentReadable { get; private set; } = true;

    internal void SetAssignmentReadable(bool readable)
    {
        if (IsAssignmentReadable == readable) return;
        IsAssignmentReadable = readable;
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanSelectAction));
    }

    public bool HasMacroError => _macroErrorText.Length > 0;

    internal void SetMacroValidation(string message)
    {
        if (string.Equals(_macroErrorText, message, StringComparison.Ordinal)) return;
        _macroErrorText = message;
        OnPropertyChanged(nameof(MacroErrorText));
        OnPropertyChanged(nameof(SelectedActionText));
        OnPropertyChanged(nameof(MacroErrorVisibility));
        OnPropertyChanged(nameof(CanApply));
    }

    internal void SetMacroSlotWarning(string message)
    {
        if (string.Equals(_macroSlotWarningText, message, StringComparison.Ordinal)) return;
        _macroSlotWarningText = message;
        OnPropertyChanged(nameof(MacroSlotWarningText));
        OnPropertyChanged(nameof(MacroSlotWarningVisibility));
    }

    internal void SetOnboardAvailability(bool available)
    {
        var normalized = available && _localMacros.Count > 0;
        if (_canUseOnboardMacro == normalized) return;
        _canUseOnboardMacro = normalized;
        if (!normalized && MacroTarget == MacroExecutionTarget.Onboard && _canUseSoftwareMacro)
        {
            _macroTargetIndex = (int)MacroExecutionTarget.Software;
        }

        OnPropertyChanged(nameof(CanUseOnboardMacro));
        OnPropertyChanged(nameof(MacroSectionVisibility));
        OnPropertyChanged(nameof(MacroTargetIndex));
        OnPropertyChanged(nameof(MacroTarget));
        OnPropertyChanged(nameof(MacroTargetVisibility));
        OnPropertyChanged(nameof(MacroPlaybackVisibility));
        OnPropertyChanged(nameof(MacroRepeatVisibility));
        OnPropertyChanged(nameof(MacroSlotVisibility));
        OnPropertyChanged(nameof(MacroNoSlotVisibility));
        OnPropertyChanged(nameof(SoftwareTriggerVisibility));
        OnPropertyChanged(nameof(OnboardBehaviorVisibility));
        OnPropertyChanged(nameof(MacroSoftwareHintVisibility));
        OnPropertyChanged(nameof(MacroOnboardHintVisibility));
        OnPropertyChanged(nameof(CanApply));
        if (!normalized && !_canUseSoftwareMacro && Group == RazerHidMappingGroup.Macro)
        {
            GroupIndex = 0;
        }
    }

    internal void SetMacroSlots(
        IReadOnlyList<RazerMacroSlotOption> freeSlots,
        byte? assignedSlot,
        byte? preferredSlot)
    {
        AssignedMacroSlot = assignedSlot;
        var slots = freeSlots.ToList();
        if (assignedSlot is { } assigned && slots.All(slot => slot.Id != assigned))
        {
            slots.Insert(0, new RazerMacroSlotOption(assigned, FormatSlotName(assigned)));
        }

        MacroSlots = slots;
        var selected = assignedSlot is { } current
            ? slots.FindIndex(slot => slot.Id == current)
            : preferredSlot is { } preferred
                ? slots.FindIndex(slot => slot.Id == preferred)
                : 0;
        SelectedMacroSlotIndex = Math.Max(0, selected);
    }

    public RazerHidMappingAction? CreateAction() =>
        Group switch
        {
            RazerHidMappingGroup.Macro when MacroTarget == MacroExecutionTarget.Onboard =>
                RazerHidMappingActions.CreateMacroAction(
                SelectedMacroSlotId,
                (RazerHidMacroPlayback)_macroPlaybackIndex,
                checked((int)MacroRepeatCount)),
            RazerHidMappingGroup.Macro => null,
            RazerHidMappingGroup.SoftwareProfile => null,
            RazerHidMappingGroup.SoftwareProfileNavigation => null,
            RazerHidMappingGroup.Keep => null,
            var group => _catalog.CreateAction(
                group,
                _optionIndex,
                RazerHidMappingActions.ModifierMasks[Math.Clamp(
                    _modifierIndex, 0, RazerHidMappingActions.ModifierMasks.Count - 1)],
                null,
                checked((int)TurboRate),
                checked((int)ProfileId),
                checked((int)DpiClutchX),
                checked((int)DpiClutchY),
                (RazerHidMacroPlayback)_macroPlaybackIndex,
                checked((int)MacroRepeatCount)),
        };

    /// <summary>
    /// Win+Tab as a keyboard chord writes firmware id 101, which cycles apps
    /// rather than opening Task View; a raw chord keeps Win held instead.
    /// </summary>
    internal bool IsWindowsTabChord =>
        Group == RazerHidMappingGroup.KeyboardKey &&
        CreateAction() is { FunctionId: RazerHidMappingFunctions.Win8ShortcutsKey, Data: [101] };

    internal bool IsWindowsGameBarChord =>
        Group == RazerHidMappingGroup.KeyboardKey &&
        CreateAction() is { FunctionId: RazerHidMappingFunctions.Win8ShortcutsKey, Data: [100] };

    internal bool TryGetHostWindowsChord(out byte modifierMask, out byte hidUsage)
    {
        modifierMask = 0;
        hidUsage = 0;
        if (Group != RazerHidMappingGroup.KeyboardKey ||
            CreateAction() is not { FunctionId: RazerHidMappingFunctions.KeyCode } action ||
            action.Data.Length < 2 || (action.Data[0] & 0x08) == 0)
        {
            return false;
        }

        modifierMask = action.Data[0];
        hidUsage = action.Data[1];
        return true;
    }

    /// <summary>
    /// Shows a host-played Win chord as the keyboard modifier selection that
    /// created it, rather than as an unrelated raw firmware assignment.
    /// </summary>
    internal bool UseSoftwareChord(byte modifierMask, byte hidUsage)
    {
        var option = RazerHidMappingActions.KeyOptionIndex(hidUsage);
        var modifier = RazerHidMappingActions.ModifierOptionIndex(modifierMask);
        if (option < 0 || modifier < 0)
        {
            return false;
        }

        GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
        OptionIndex = option;
        ModifierIndex = modifier;
        return true;
    }

    internal void UseSoftwareShortcut(string actionId)
    {
        GroupIndex = (int)RazerHidMappingGroup.WindowsShortcut;
        OptionIndex = SoftwareShortcutCatalog.IndexOf(actionId);
    }

    private static string FormatSlotName(byte id) => AppStrings.FormatText("RazerMappingMacroSlot", id);

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name is nameof(CurrentActionText) or nameof(GroupIndex) or nameof(OptionIndex) or
            nameof(OptionNames) or nameof(ModifierIndex) or nameof(TurboRate) or nameof(ProfileId) or
            nameof(DpiClutchX) or nameof(DpiClutchY) or nameof(MacroTargetIndex) or
            nameof(MacroPlaybackIndex) or nameof(MacroRepeatCount))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedActionText)));
    }

    private void SetDpi(ref double field, double value, [CallerMemberName] string? name = null)
    {
        var normalized = double.IsFinite(value)
            ? Math.Clamp(Math.Round(value / 50) * 50, 100, 30000)
            : field;
        if (field == normalized) return;
        field = normalized;
        OnPropertyChanged(name);
    }
}
