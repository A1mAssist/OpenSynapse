using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private RazerCommandDialRuntimeHost? _commandDialHost;
    private Func<CancellationToken, Task<RazerCommandDialSettings>>? _commandDialLoader;
    private Func<RazerCommandDialSettings, CancellationToken, Task>? _commandDialSaver;
    private RazerCommandDialSettings _commandDialSettings =
        RazerCommandDialProfile.Defaults();
    private bool _isCommandDialBusy;
    private string _commandDialStatusText = string.Empty;
    private RazerHidCommandDialCustomModeRowViewModel? _selectedCommandDialCustomMode;
    private RazerHidCommandDialModeChoiceViewModel? _selectedCommandDialModeChoice;

    public ObservableCollection<RazerHidCommandDialCustomModeRowViewModel> CommandDialCustomModes { get; } = [];
    public ObservableCollection<RazerHidCommandDialModeChoiceViewModel> CommandDialModeChoices { get; } = [];

    public Visibility CommandDialCustomVisibility => VisibleWhen(
        RazerCommandDialProfile.Supports(Connection.Definition.ProductId) &&
        Has(RazerHidBackendCapability.KnobRead) &&
        Has(RazerHidBackendCapability.KnobWrite));

    public bool IsCommandDialBusy
    {
        get => _isCommandDialBusy;
        private set
        {
            if (!SetField(ref _isCommandDialBusy, value)) return;
            OnPropertyChanged(nameof(CanEditCommandDial));
        }
    }

    public bool CanEditCommandDial =>
        CommandDialCustomVisibility == Visibility.Visible &&
        Has(RazerHidBackendCapability.KnobWrite) &&
        !IsCommandDialBusy;

    public string CommandDialStatusText
    {
        get => _commandDialStatusText;
        private set
        {
            if (SetField(ref _commandDialStatusText, value))
                OnPropertyChanged(nameof(CommandDialStatusVisibility));
        }
    }

    public Visibility CommandDialStatusVisibility =>
        VisibleWhen(!string.IsNullOrWhiteSpace(CommandDialStatusText));

    public RazerHidCommandDialCustomModeRowViewModel? SelectedCommandDialCustomMode
    {
        get => _selectedCommandDialCustomMode;
        set => SetField(ref _selectedCommandDialCustomMode, value);
    }

    public RazerHidCommandDialModeChoiceViewModel? SelectedCommandDialModeChoice
    {
        get => _selectedCommandDialModeChoice;
        set => SetField(ref _selectedCommandDialModeChoice, value);
    }

    internal void AttachCommandDial(
        RazerCommandDialRuntimeHost host,
        Func<CancellationToken, Task<RazerCommandDialSettings>> loader,
        Func<RazerCommandDialSettings, CancellationToken, Task> saver)
    {
        _commandDialHost = host;
        _commandDialLoader = loader;
        _commandDialSaver = saver;
        ReloadCommandDialFromProfile();
    }

    /// <summary>
    /// Rebuilds the custom-mode editor from the active profile. Called after the
    /// knob card loads hardware stages and whenever a host runtime changes state.
    /// </summary>
    internal void ReloadCommandDialFromProfile(string? selectCustomUid = null)
    {
        if (!RazerCommandDialProfile.Supports(Connection.Definition.ProductId))
        {
            CommandDialCustomModes.Clear();
            CommandDialModeChoices.Clear();
            CommandDialStatusText = string.Empty;
            return;
        }

        var deviceSettings = PeekDeviceProfileSettings();
        var fallback = (byte)(deviceSettings?.Keyboard?.KnobMode ?? 0);
        if (!RazerCommandDialProfile.TryRead(
                deviceSettings, Connection.Definition.ProductId, fallback,
                out var loaded, out var error) ||
            loaded is null)
        {
            loaded = RazerCommandDialProfile.Defaults(fallback);
            CommandDialStatusText = error ?? AppStrings.Text("RazerHidKnobCustomInvalidSettings");
        }
        _commandDialSettings = loaded;

        var table = KnobModeTable;
        if (table is null) return;
        var stages = KnobStages.Select(row => row.ToStage()).ToArray();
        var builtIns = RazerCommandDialProfile.GetBuiltInModes(table, stages);
        var previousChoiceUid = SelectedCommandDialModeChoice?.Uid;
        var previousCustomUid = selectCustomUid ?? SelectedCommandDialCustomMode?.Uid;

        CommandDialModeChoices.Clear();
        foreach (var builtIn in builtIns)
        {
            if (table.Find(builtIn.ModeId) is not { } definition) continue;
            var uid = RazerCommandDialProfile.BuiltInUid(builtIn.ModeId);
            CommandDialModeChoices.Add(new RazerHidCommandDialModeChoiceViewModel(
                uid,
                AppStrings.Text(definition.ResourceKey),
                IsCustom: false,
                builtIn.IsEnabled,
                string.Equals(uid, _commandDialSettings.ActiveModeUid,
                    StringComparison.OrdinalIgnoreCase)));
        }
        var macros = _localMacros?.Invoke() ?? [];
        CommandDialCustomModes.Clear();
        foreach (var mode in _commandDialSettings.CustomModes)
        {
            CommandDialModeChoices.Add(new RazerHidCommandDialModeChoiceViewModel(
                mode.Uid,
                mode.Name,
                IsCustom: true,
                mode.IsEnabled,
                string.Equals(mode.Uid, _commandDialSettings.ActiveModeUid,
                    StringComparison.OrdinalIgnoreCase)));
            CommandDialCustomModes.Add(new RazerHidCommandDialCustomModeRowViewModel(
                mode, macros, isActive: string.Equals(
                    mode.Uid, _commandDialSettings.ActiveModeUid,
                    StringComparison.OrdinalIgnoreCase)));
        }
        SelectedCommandDialModeChoice =
            CommandDialModeChoices.FirstOrDefault(choice =>
                string.Equals(choice.Uid, previousChoiceUid, StringComparison.OrdinalIgnoreCase))
            ?? CommandDialModeChoices.FirstOrDefault(choice => choice.IsActive)
            ?? CommandDialModeChoices.FirstOrDefault();
        SelectedCommandDialCustomMode =
            CommandDialCustomModes.FirstOrDefault(row =>
                string.Equals(row.Uid, previousCustomUid, StringComparison.OrdinalIgnoreCase))
            ?? CommandDialCustomModes.FirstOrDefault();
        OnPropertyChanged(nameof(CanEditCommandDial));
        OnPropertyChanged(nameof(CommandDialCustomVisibility));
    }

    internal void RefreshCommandDialLocalization() => ReloadCommandDialFromProfile();

    public async Task AddCommandDialCustomModeAsync(CancellationToken cancellationToken = default)
    {
        string? addedUid = null;
        await RunCommandDialWriteAsync(async token =>
        {
            var current = await LoadCommandDialSettingsForEditAsync(token);
            if (current.CustomModes.Count >= RazerCommandDialProfile.MaxCustomModes)
                return AppStrings.FormatText(
                    "RazerHidKnobCustomModeLimit", RazerCommandDialProfile.MaxCustomModes);
            var ordinal = NextCustomModeOrdinal(current);
            var mode = new RazerCommandDialCustomMode
            {
                Uid = RazerCommandDialProfile.CreateCustomUid(),
                Name = AppStrings.FormatText("RazerHidKnobCustomModeDefaultName", ordinal),
                IsEnabled = true,
                Left = RazerCommandDialAction.Disabled,
                Right = RazerCommandDialAction.Disabled,
            };
            var next = current.Clone();
            next.CustomModes.Add(mode);
            await PersistCommandDialSettingsAsync(next, token);
            addedUid = mode.Uid;
            return null;
        }, cancellationToken);
        if (addedUid is not null)
            ReloadCommandDialFromProfile(addedUid);
    }

    public async Task SaveCommandDialCustomModeAsync(
        RazerHidCommandDialCustomModeRowViewModel? row,
        CancellationToken cancellationToken = default)
    {
        if (row is null) return;
        var savedUid = row.Uid;
        await RunCommandDialWriteAsync(async token =>
        {
            var current = await LoadCommandDialSettingsForEditAsync(token);
            var index = current.CustomModes.FindIndex(mode =>
                string.Equals(mode.Uid, row.Uid, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                return AppStrings.Text("RazerHidKnobCustomModeMissing");
            var name = row.Name.Trim();
            if (name.Length == 0)
                return AppStrings.Text("RazerHidKnobCustomInvalidName");
            if (!row.Left.IsValid || !row.Right.IsValid)
                return AppStrings.Text("RazerHidKnobCustomInvalidAction");
            var next = current.Clone();
            next.CustomModes[index] = row.ToMode() with { Name = name };
            await PersistCommandDialSettingsAsync(next, token);
            return null;
        }, cancellationToken);
        ReloadCommandDialFromProfile(savedUid);
    }

    public async Task DeleteCommandDialCustomModeAsync(
        RazerHidCommandDialCustomModeRowViewModel? row,
        CancellationToken cancellationToken = default)
    {
        if (row is null) return;
        await RunCommandDialWriteAsync(async token =>
        {
            var current = await LoadCommandDialSettingsForEditAsync(token);
            if (!current.CustomModes.Any(mode =>
                    string.Equals(mode.Uid, row.Uid, StringComparison.OrdinalIgnoreCase)))
                return AppStrings.Text("RazerHidKnobCustomModeMissing");
            var next = current.Clone();
            next.CustomModes.RemoveAll(mode =>
                string.Equals(mode.Uid, row.Uid, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(next.ActiveModeUid, row.Uid, StringComparison.OrdinalIgnoreCase))
                next.ActiveModeUid = FirstEnabledBuiltInUid();
            await PersistCommandDialSettingsAsync(next, token);
            return null;
        }, cancellationToken);
        ReloadCommandDialFromProfile();
    }

    public async Task ResetCommandDialCustomModesAsync(CancellationToken cancellationToken = default)
    {
        await RunCommandDialWriteAsync(async token =>
        {
            var current = await LoadCommandDialSettingsForEditAsync(token);
            var next = current.Clone();
            next.CustomModes.Clear();
            next.ActiveModeUid = FirstEnabledBuiltInUid();
            await PersistCommandDialSettingsAsync(next, token);
            return null;
        }, cancellationToken);
        ReloadCommandDialFromProfile();
    }

    public async Task ApplyCommandDialActiveModeAsync(CancellationToken cancellationToken = default)
    {
        var choice = SelectedCommandDialModeChoice;
        if (choice is null) return;
        var targetUid = choice.Uid;
        await RunCommandDialWriteAsync(async token =>
        {
            var current = await LoadCommandDialSettingsForEditAsync(token);
            if (RazerCommandDialProfile.TryParseBuiltInModeId(targetUid, out var builtInModeId))
            {
                if (RazerKnobProtocol.GetModeTable(Connection.Definition.ProductId)?
                        .Find(builtInModeId) is null)
                    return AppStrings.Text("RazerHidKnobCustomModeMissing");
                var row = KnobStages.FirstOrDefault(stage => stage.ModeId == builtInModeId);
                if (row is { IsEnabled: false })
                    return AppStrings.Text("RazerHidKnobCustomModeDisabled");
            }
            else
            {
                var mode = RazerCommandDialProfile.FindCustom(current, targetUid);
                if (mode is null)
                    return AppStrings.Text("RazerHidKnobCustomModeMissing");
                if (!mode.IsEnabled)
                    return AppStrings.Text("RazerHidKnobCustomModeDisabled");
            }
            var next = current.Clone();
            next.ActiveModeUid = targetUid;
            await PersistCommandDialSettingsAsync(next, token);
            return null;
        }, cancellationToken);
        ReloadCommandDialFromProfile();
    }

    private async Task RunCommandDialWriteAsync(
        Func<CancellationToken, Task<string?>> operation,
        CancellationToken cancellationToken)
    {
        if (!CanEditCommandDial) return;
        IsCommandDialBusy = true;
        CommandDialStatusText = string.Empty;
        try
        {
            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterOperation(
                Connection.Definition.ProductId, InstanceId);
            var error = await operation(cancellationToken).ConfigureAwait(true);
            if (error is not null)
            {
                CommandDialStatusText = error;
                return;
            }
            ReloadCommandDialFromProfile();
            CommandDialStatusText = AppStrings.Text("RazerHidKnobCustomSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (InvalidDataException)
        {
            CommandDialStatusText = AppStrings.Text("RazerHidKnobCustomInvalidSettings");
        }
        catch (Exception)
        {
            CommandDialStatusText = AppStrings.Text("RazerHidKnobCustomSaveFailed");
        }
        finally
        {
            IsCommandDialBusy = false;
        }
    }

    private async Task<RazerCommandDialSettings> LoadCommandDialSettingsForEditAsync(
        CancellationToken token)
    {
        if (_commandDialLoader is not null)
            return await _commandDialLoader(token).ConfigureAwait(true);
        ReloadCommandDialFromProfile();
        return _commandDialSettings.Clone();
    }

    private async Task PersistCommandDialSettingsAsync(
        RazerCommandDialSettings next, CancellationToken token)
    {
        var normalized = RazerCommandDialProfile.NormalizeAndValidate(
            next, Connection.Definition.ProductId);
        if (_commandDialSaver is not null)
        {
            await _commandDialSaver(normalized, token).ConfigureAwait(true);
        }
        else
        {
            var previous = RazerCommandDialProfile.Capture(PeekDeviceProfileSettings());
            await SaveProfileAsync(
                settings => RazerCommandDialProfile.Write(
                    settings, normalized, Connection.Definition.ProductId),
                settings => RazerCommandDialProfile.Restore(settings, previous),
                null,
                null,
                token).ConfigureAwait(true);
            if (_commandDialHost is not null)
            {
                try
                {
                    await _commandDialHost.ConfigureAsync(
                        Connection,
                        normalized,
                        KnobStages.Select(row => row.ToStage()).ToArray(),
                        _localMacros?.Invoke() ?? [],
                        token).ConfigureAwait(true);
                }
                catch (Exception exception) when (
                    exception is not OperationCanceledException)
                {
                    _log?.Invoke($"command dial runtime apply failed: {exception.Message}");
                }
            }
        }
        _commandDialSettings = normalized;
    }

    private DeviceProfileSettings? PeekDeviceProfileSettings()
    {
        if (_getActiveProfile is null) return null;
        var key = ProfileResolver.GetDeviceKey(Connection.ToDescriptor());
        return _getActiveProfile().Devices.TryGetValue(key, out var settings)
            ? settings
            : null;
    }

    private int NextCustomModeOrdinal(RazerCommandDialSettings settings)
    {
        for (var ordinal = 1; ordinal <= RazerCommandDialProfile.MaxCustomModes + 1; ordinal++)
        {
            var candidate = AppStrings.FormatText(
                "RazerHidKnobCustomModeDefaultName", ordinal);
            if (!settings.CustomModes.Any(mode =>
                    string.Equals(mode.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                return ordinal;
        }
        return settings.CustomModes.Count + 1;
    }

    private string FirstEnabledBuiltInUid()
    {
        var table = KnobModeTable;
        if (table is not null)
        {
            var stages = KnobStages.Select(row => row.ToStage()).ToArray();
            var enabled = RazerCommandDialProfile.GetBuiltInModes(table, stages)
                .FirstOrDefault(mode => mode.IsEnabled);
            if (table.Find(enabled.ModeId) is not null && enabled.IsEnabled)
                return RazerCommandDialProfile.BuiltInUid(enabled.ModeId);
        }
        return RazerCommandDialProfile.BuiltInUid(0);
    }

    // Used by ApplyKnobAsync so applying the built-in stage table also ends a
    // custom host mode and records the selected built-in mode in Extras.
    private static void WriteBuiltInActiveMode(
        DeviceProfileSettings profileSettings, byte modeId)
    {
        if (!RazerCommandDialProfile.TryRead(
                profileSettings, RazerCommandDialProfile.SupportedProductId,
                modeId, out var current, out _) ||
            current is null ||
            !RazerCommandDialProfile.HasStoredSettings(profileSettings.Extras))
            return;
        var next = current.Clone();
        next.ActiveModeUid = RazerCommandDialProfile.BuiltInUid(modeId);
        _ = RazerCommandDialProfile.Write(
            profileSettings, next, RazerCommandDialProfile.SupportedProductId);
    }

    internal async Task SyncCommandDialAfterKnobApplyAsync(
        IReadOnlyList<RazerKnobStage> stages, CancellationToken token)
    {
        if (_commandDialHost is null ||
            !RazerCommandDialProfile.Supports(Connection.Definition.ProductId))
            return;
        ReloadCommandDialFromProfile();
        try
        {
            await _commandDialHost.ConfigureAsync(
                Connection,
                _commandDialSettings,
                stages,
                _localMacros?.Invoke() ?? [],
                token).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log?.Invoke($"command dial runtime sync failed: {exception.Message}");
        }
    }
}

public sealed record RazerHidCommandDialModeChoiceViewModel(
    string Uid, string DisplayName, bool IsCustom, bool IsEnabled, bool IsActive);

public sealed record RazerHidKnobActionKindOption(
    RazerCommandDialActionKind Kind, string Label);
public sealed record RazerHidKnobKeyOption(int VirtualKey, string Label, bool Extended);
public sealed record RazerHidKnobMouseOption(
    RazerCommandDialMouseButton Button, string Label);
public sealed record RazerHidKnobMediaOption(
    RazerCommandDialMediaKey Key, string Label);
public sealed record RazerHidKnobMacroOption(string MacroId, string Label);

public sealed class RazerHidCommandDialCustomModeRowViewModel : INotifyPropertyChanged
{
    private string _name;
    private bool _isEnabled;

    internal RazerHidCommandDialCustomModeRowViewModel(
        RazerCommandDialCustomMode mode,
        IReadOnlyList<MacroDefinition> macros,
        bool isActive)
    {
        Uid = mode.Uid;
        _name = mode.Name;
        _isEnabled = mode.IsEnabled;
        IsActive = isActive;
        Left = new RazerHidKnobActionEditorViewModel(mode.Left, macros);
        Right = new RazerHidKnobActionEditorViewModel(mode.Right, macros);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Uid { get; }
    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value ?? string.Empty))
                PropertyChanged?.Invoke(this, new(nameof(DisplayName)));
        }
    }
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Uid : Name;
    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetField(ref _isEnabled, value);
    }
    public bool IsActive { get; }
    public RazerHidKnobActionEditorViewModel Left { get; }
    public RazerHidKnobActionEditorViewModel Right { get; }

    internal RazerCommandDialCustomMode ToMode() => new()
    {
        Uid = Uid,
        Name = Name.Trim(),
        IsEnabled = IsEnabled,
        Left = Left.ToAction(),
        Right = Right.ToAction(),
    };

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new(name!));
        return true;
    }
}

public sealed class RazerHidKnobActionEditorViewModel : INotifyPropertyChanged
{
    private static readonly IReadOnlyList<RazerHidKnobKeyOption> KeyChoices = BuildKeyChoices();
    private RazerCommandDialActionKind _kind;
    private int _selectedKeyIndex;
    private bool _extended;
    private bool _control;
    private bool _shift;
    private bool _alt;
    private bool _windows;
    private int _selectedMouseIndex;
    private int _selectedMediaIndex;
    private int _selectedMacroIndex;
    private readonly IReadOnlyList<RazerHidKnobMacroOption> _macroOptions;
    private readonly IReadOnlyList<RazerHidKnobActionKindOption> _kindOptions;
    private readonly IReadOnlyList<RazerHidKnobMouseOption> _mouseOptions;
    private readonly IReadOnlyList<RazerHidKnobMediaOption> _mediaOptions;

    internal RazerHidKnobActionEditorViewModel(
        RazerCommandDialAction action, IReadOnlyList<MacroDefinition> macros)
    {
        _kind = action.Kind;
        _kindOptions = BuildKindOptions();
        _mouseOptions = BuildMouseOptions();
        _mediaOptions = BuildMediaOptions();
        _macroOptions = macros.Select(macro => new RazerHidKnobMacroOption(
            macro.Id, string.IsNullOrWhiteSpace(macro.Name) ? macro.Id : macro.Name)).ToArray();
        _selectedKeyIndex = action.Kind == RazerCommandDialActionKind.Keyboard
            ? FindKeyIndex(action.VirtualKey)
            : 0;
        _extended = action.Extended;
        _control = (action.Modifiers & RazerCommandDialModifiers.Control) != 0;
        _shift = (action.Modifiers & RazerCommandDialModifiers.Shift) != 0;
        _alt = (action.Modifiers & RazerCommandDialModifiers.Alt) != 0;
        _windows = (action.Modifiers & RazerCommandDialModifiers.Windows) != 0;
        _selectedMouseIndex = Math.Max(0, _mouseOptions.ToList()
            .FindIndex(option => option.Button == action.MouseButton));
        _selectedMediaIndex = Math.Max(0, _mediaOptions.ToList()
            .FindIndex(option => option.Key == action.MediaKey));
        _selectedMacroIndex = action.Kind == RazerCommandDialActionKind.Macro
            ? _macroOptions.ToList().FindIndex(option =>
                string.Equals(option.MacroId, action.MacroId, StringComparison.Ordinal))
            : 0;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public IReadOnlyList<RazerHidKnobActionKindOption> KindOptions => _kindOptions;
    public IReadOnlyList<RazerHidKnobKeyOption> KeyOptions => KeyChoices;
    public IReadOnlyList<RazerHidKnobMouseOption> MouseOptions => _mouseOptions;
    public IReadOnlyList<RazerHidKnobMediaOption> MediaOptions => _mediaOptions;
    public IReadOnlyList<RazerHidKnobMacroOption> MacroOptions => _macroOptions;
    public bool HasMacros => _macroOptions.Count > 0;

    public RazerCommandDialActionKind Kind => _kind;
    public int KindIndex
    {
        get => _kindOptions.ToList().FindIndex(option => option.Kind == _kind);
        set
        {
            if (value < 0 || value >= _kindOptions.Count) return;
            if (_kind == _kindOptions[value].Kind) return;
            _kind = _kindOptions[value].Kind;
            Notify(nameof(Kind));
            Notify(nameof(KindIndex));
            Notify(nameof(IsValid));
            NotifySectionVisibility();
        }
    }

    public Visibility KeyboardVisibility =>
        VisibleWhen(_kind == RazerCommandDialActionKind.Keyboard);
    public Visibility MouseVisibility =>
        VisibleWhen(_kind == RazerCommandDialActionKind.MouseButton);
    public Visibility MediaVisibility =>
        VisibleWhen(_kind == RazerCommandDialActionKind.Media);
    public Visibility MacroVisibility =>
        VisibleWhen(_kind == RazerCommandDialActionKind.Macro);

    public int SelectedKeyIndex
    {
        get => _selectedKeyIndex;
        set
        {
            if (value < -1 || value >= KeyChoices.Count) return;
            if (_selectedKeyIndex == value) return;
            _selectedKeyIndex = value;
            if (value >= 0) _extended = KeyChoices[value].Extended;
            Notify(nameof(SelectedKeyIndex));
            Notify(nameof(Extended));
            Notify(nameof(IsValid));
        }
    }
    public bool Extended
    {
        get => _extended;
        set => SetField(ref _extended, value);
    }
    public bool Control
    {
        get => _control;
        set => SetField(ref _control, value);
    }
    public bool Shift
    {
        get => _shift;
        set => SetField(ref _shift, value);
    }
    public bool Alt
    {
        get => _alt;
        set => SetField(ref _alt, value);
    }
    public bool Windows
    {
        get => _windows;
        set => SetField(ref _windows, value);
    }

    public int SelectedMouseIndex
    {
        get => _selectedMouseIndex;
        set
        {
            if (value < -1 || value >= _mouseOptions.Count) return;
            if (_selectedMouseIndex == value) return;
            _selectedMouseIndex = value;
            Notify(nameof(SelectedMouseIndex));
            Notify(nameof(IsValid));
        }
    }
    public int SelectedMediaIndex
    {
        get => _selectedMediaIndex;
        set
        {
            if (value < -1 || value >= _mediaOptions.Count) return;
            if (_selectedMediaIndex == value) return;
            _selectedMediaIndex = value;
            Notify(nameof(SelectedMediaIndex));
            Notify(nameof(IsValid));
        }
    }
    public int SelectedMacroIndex
    {
        get => _selectedMacroIndex;
        set
        {
            if (value < -1 || value >= _macroOptions.Count) return;
            if (_selectedMacroIndex == value) return;
            _selectedMacroIndex = value;
            Notify(nameof(SelectedMacroIndex));
            Notify(nameof(IsValid));
        }
    }

    public bool IsValid => _kind switch
    {
        RazerCommandDialActionKind.Disabled => true,
        RazerCommandDialActionKind.Keyboard =>
            _selectedKeyIndex >= 0 && _selectedKeyIndex < KeyChoices.Count,
        RazerCommandDialActionKind.MouseButton =>
            _selectedMouseIndex >= 0 && _selectedMouseIndex < _mouseOptions.Count,
        RazerCommandDialActionKind.Media =>
            _selectedMediaIndex >= 0 && _selectedMediaIndex < _mediaOptions.Count,
        RazerCommandDialActionKind.Macro =>
            _selectedMacroIndex >= 0 && _selectedMacroIndex < _macroOptions.Count,
        _ => false,
    };

    internal RazerCommandDialAction ToAction()
    {
        var modifiers = RazerCommandDialModifiers.None;
        if (_control) modifiers |= RazerCommandDialModifiers.Control;
        if (_shift) modifiers |= RazerCommandDialModifiers.Shift;
        if (_alt) modifiers |= RazerCommandDialModifiers.Alt;
        if (_windows) modifiers |= RazerCommandDialModifiers.Windows;
        return _kind switch
        {
            RazerCommandDialActionKind.Keyboard when
                _selectedKeyIndex >= 0 && _selectedKeyIndex < KeyChoices.Count =>
                RazerCommandDialAction.FromKeyboard(
                    KeyChoices[_selectedKeyIndex].VirtualKey, modifiers, _extended),
            RazerCommandDialActionKind.MouseButton when
                _selectedMouseIndex >= 0 && _selectedMouseIndex < _mouseOptions.Count =>
                RazerCommandDialAction.FromMouse(_mouseOptions[_selectedMouseIndex].Button),
            RazerCommandDialActionKind.Media when
                _selectedMediaIndex >= 0 && _selectedMediaIndex < _mediaOptions.Count =>
                RazerCommandDialAction.FromMedia(_mediaOptions[_selectedMediaIndex].Key),
            RazerCommandDialActionKind.Macro when
                _selectedMacroIndex >= 0 && _selectedMacroIndex < _macroOptions.Count =>
                RazerCommandDialAction.FromMacro(_macroOptions[_selectedMacroIndex].MacroId),
            _ => RazerCommandDialAction.Disabled,
        };
    }

    private int FindKeyIndex(int virtualKey)
    {
        for (var index = 0; index < KeyChoices.Count; index++)
        {
            if (KeyChoices[index].VirtualKey == virtualKey) return index;
        }
        return -1;
    }

    private void NotifySectionVisibility()
    {
        Notify(nameof(KeyboardVisibility));
        Notify(nameof(MouseVisibility));
        Notify(nameof(MediaVisibility));
        Notify(nameof(MacroVisibility));
    }

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new(name!));

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }

    private static Visibility VisibleWhen(bool visible) =>
        visible ? Visibility.Visible : Visibility.Collapsed;

    private static IReadOnlyList<RazerHidKnobActionKindOption> BuildKindOptions() =>
    [
        new(RazerCommandDialActionKind.Disabled, AppStrings.Text("RazerMappingActionOff")),
        new(RazerCommandDialActionKind.Keyboard, AppStrings.Text("RazerMappingActionKeyboardKey")),
        new(RazerCommandDialActionKind.MouseButton, AppStrings.Text("RazerMappingActionMouseButton")),
        new(RazerCommandDialActionKind.Media, AppStrings.Text("RazerHidKnobCustomActionMedia")),
        new(RazerCommandDialActionKind.Macro, AppStrings.Text("RazerMappingActionMacro")),
    ];

    private static IReadOnlyList<RazerHidKnobMouseOption> BuildMouseOptions() =>
    [
        new(RazerCommandDialMouseButton.Left, AppStrings.Text("RazerHidKnobMouseLeft")),
        new(RazerCommandDialMouseButton.Right, AppStrings.Text("RazerHidKnobMouseRight")),
        new(RazerCommandDialMouseButton.Middle, AppStrings.Text("RazerHidKnobMouseMiddle")),
        new(RazerCommandDialMouseButton.Back, AppStrings.Text("RazerHidKnobMouseBack")),
        new(RazerCommandDialMouseButton.Forward, AppStrings.Text("RazerHidKnobMouseForward")),
    ];

    private static IReadOnlyList<RazerHidKnobMediaOption> BuildMediaOptions() =>
    [
        new(RazerCommandDialMediaKey.Mute, AppStrings.Text("RazerHidKnobMediaMute")),
        new(RazerCommandDialMediaKey.VolumeDown, AppStrings.Text("RazerHidKnobMediaVolumeDown")),
        new(RazerCommandDialMediaKey.VolumeUp, AppStrings.Text("RazerHidKnobMediaVolumeUp")),
        new(RazerCommandDialMediaKey.PlayPause, AppStrings.Text("RazerHidKnobMediaPlayPause")),
        new(RazerCommandDialMediaKey.NextTrack, AppStrings.Text("RazerHidKnobMediaNext")),
        new(RazerCommandDialMediaKey.PreviousTrack, AppStrings.Text("RazerHidKnobMediaPrevious")),
    ];

    private static IReadOnlyList<RazerHidKnobKeyOption> BuildKeyChoices()
    {
        var keys = new List<RazerHidKnobKeyOption>();
        for (var letter = 'A'; letter <= 'Z'; letter++)
            keys.Add(new(letter, letter.ToString(), false));
        for (var digit = 0; digit <= 9; digit++)
            keys.Add(new(0x30 + digit, digit.ToString(), false));
        for (var index = 1; index <= 12; index++)
            keys.Add(new(0x6F + index, $"F{index}", false));
        keys.AddRange(
        [
            new(0x08, "Backspace", false),
            new(0x09, "Tab", false),
            new(0x0D, "Enter", false),
            new(0x1B, "Esc", false),
            new(0x20, "Space", false),
            new(0x14, "Caps Lock", false),
            new(0x2C, "Print Screen", true),
            new(0x21, "Page Up", true),
            new(0x22, "Page Down", true),
            new(0x23, "End", true),
            new(0x24, "Home", true),
            new(0x25, "Left Arrow", true),
            new(0x26, "Up Arrow", true),
            new(0x27, "Right Arrow", true),
            new(0x28, "Down Arrow", true),
            new(0x2D, "Insert", true),
            new(0x2E, "Delete", true),
            new(0xBA, ";", false),
            new(0xBB, "+", false),
            new(0xBC, ",", false),
            new(0xBD, "-", false),
            new(0xBE, ".", false),
            new(0xBF, "/", false),
            new(0xC0, "`", false),
            new(0xDB, "[", false),
            new(0xDC, "\\", false),
            new(0xDD, "]", false),
            new(0xDE, "'", false),
        ]);
        return keys;
    }
}
