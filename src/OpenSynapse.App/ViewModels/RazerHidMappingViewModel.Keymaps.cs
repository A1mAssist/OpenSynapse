using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    private IReadOnlyList<RazerKeypadKeymapInfo> _keymapInfos = [];
    private RazerKeypadKeymapSet? _keymapSet;
    private int _selectedKeymapIndex = -1;
    private string _newKeymapName = string.Empty;
    private bool _updatingKeymaps;

    public bool SupportsKeymaps => _transport.SupportsKeymaps;

    public Visibility KeymapVisibility => SupportsKeymaps ? Visibility.Visible : Visibility.Collapsed;

    public ObservableCollection<string> KeymapNames { get; } = [];

    public int SelectedKeymapIndex
    {
        get => _selectedKeymapIndex;
        set
        {
            if (_updatingKeymaps || value == _selectedKeymapIndex ||
                value < 0 || value >= _keymapInfos.Count)
            {
                return;
            }

            _selectedKeymapIndex = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanRemoveSelectedKeymap));
            OnPropertyChanged(nameof(CanRenameSelectedKeymap));
            if (_loaded && !IsBusy)
            {
                _ = SwitchKeymapAsync(_keymapInfos[value].Id);
            }
        }
    }

    public string NewKeymapName
    {
        get => _newKeymapName;
        set
        {
            var next = value ?? string.Empty;
            if (_newKeymapName == next)
            {
                return;
            }

            _newKeymapName = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanRenameSelectedKeymap));
        }
    }

    public bool CanManageKeymaps => SupportsKeymaps && !IsBusy;

    public bool CanRenameSelectedKeymap =>
        CanManageKeymaps && _selectedKeymapIndex >= 0 &&
        _selectedKeymapIndex < _keymapInfos.Count &&
        !string.IsNullOrWhiteSpace(NewKeymapName);

    public bool CanRemoveSelectedKeymap =>
        CanManageKeymaps && _keymapInfos.Count > 1 &&
        _selectedKeymapIndex >= 0 && _selectedKeymapIndex < _keymapInfos.Count;

    private async Task RefreshKeymapsAsync(
        CancellationToken cancellationToken,
        string? _ = null)
    {
        if (!SupportsKeymaps)
        {
            return;
        }

        var set = await _transport.GetKeymapsAsync(cancellationToken).ConfigureAwait(true);
        if (set is not { Keymaps.Count: > 0 })
        {
            return;
        }

        var activeId = set.ActiveKeymapId ?? set.Keymaps[0].Id;
        _keymapSet = set;
        var activeIndex = 0;
        for (var index = 0; index < set.Keymaps.Count; index++)
        {
            if (string.Equals(set.Keymaps[index].Id, activeId, StringComparison.Ordinal))
            {
                activeIndex = index;
                break;
            }
        }

        var keymapInfos = set.Keymaps
            .Select(keymap => new RazerKeypadKeymapInfo(
                keymap.Id,
                string.IsNullOrWhiteSpace(keymap.Name) ? keymap.Id : keymap.Name))
            .ToArray();
        _keymapInfos = keymapInfos;
        _updatingKeymaps = true;
        try
        {
            KeymapNames.Clear();
            foreach (var keymap in keymapInfos)
            {
                KeymapNames.Add(keymap.Name);
            }

            _selectedKeymapIndex = activeIndex;
            OnPropertyChanged(nameof(SelectedKeymapIndex));
        }
        finally
        {
            _updatingKeymaps = false;
        }

        OnPropertyChanged(nameof(CanRenameSelectedKeymap));
        OnPropertyChanged(nameof(CanRemoveSelectedKeymap));
    }

    private RazerKeypadKeymapDefinition? ActiveKeymapDefinition()
    {
        if (_keymapSet is not { Keymaps.Count: > 0 } set) return null;
        var active = set.ActiveKeymapId;
        return (string.IsNullOrWhiteSpace(active)
            ? null
            : set.Keymaps.FirstOrDefault(keymap => string.Equals(keymap.Id, active, StringComparison.Ordinal)))
            ?? set.Keymaps[0];
    }

    private void UpdateKeymapGamepadBindings(
        string keymapId,
        IReadOnlyList<RazerKeypadGamepadBinding> bindings)
    {
        if (_keymapSet is not { Keymaps.Count: > 0 } set) return;
        _keymapSet = new RazerKeypadKeymapSet(
            set.Keymaps.Select(keymap => string.Equals(keymap.Id, keymapId, StringComparison.Ordinal)
                ? keymap with { GamepadBindings = bindings.Select(binding => binding.Copy()).ToArray() }
                : keymap).ToArray(),
            set.ActiveKeymapId);
    }

    public async Task AddKeymapAsync()
    {
        if (!CanManageKeymaps)
        {
            return;
        }

        var requestedName = string.IsNullOrWhiteSpace(NewKeymapName) ? null : NewKeymapName.Trim();
        var succeeded = false;
        await RunKeymapMutationAsync(async token =>
        {
            await _transport.AddKeymapAsync(requestedName, token).ConfigureAwait(true);
            succeeded = true;
        }).ConfigureAwait(true);
        if (succeeded)
        {
            NewKeymapName = string.Empty;
            await ReadAsync().ConfigureAwait(true);
        }
    }

    public async Task RenameKeymapAsync()
    {
        if (!CanRenameSelectedKeymap)
        {
            return;
        }

        var id = _keymapInfos[_selectedKeymapIndex].Id;
        var name = NewKeymapName.Trim();
        var succeeded = false;
        await RunKeymapMutationAsync(async token =>
        {
            await _transport.RenameKeymapAsync(id, name, token).ConfigureAwait(true);
            succeeded = true;
        }).ConfigureAwait(true);
        if (succeeded)
        {
            NewKeymapName = string.Empty;
        }
    }

    public async Task RemoveKeymapAsync()
    {
        if (!CanRemoveSelectedKeymap)
        {
            return;
        }

        var id = _keymapInfos[_selectedKeymapIndex].Id;
        var succeeded = false;
        await RunKeymapMutationAsync(async token =>
        {
            await _transport.RemoveKeymapAsync(id, token).ConfigureAwait(true);
            succeeded = true;
        }).ConfigureAwait(true);
        if (succeeded)
        {
            await ReadAsync().ConfigureAwait(true);
        }
    }

    private async Task SwitchKeymapAsync(string id)
    {
        if (!SupportsKeymaps || IsBusy)
        {
            return;
        }

        var succeeded = false;
        await RunKeymapMutationAsync(async token =>
        {
            await _transport.SelectKeymapAsync(id, token).ConfigureAwait(true);
            succeeded = true;
        }, reloadAfterBusy: false).ConfigureAwait(true);
        if (succeeded)
        {
            await ReadAsync().ConfigureAwait(true);
        }
        else
        {
            try { await RefreshKeymapsAsync(CancellationToken.None).ConfigureAwait(true); }
            catch (Exception exception) when (IsExpected(exception)) { }
        }
    }

    private async Task RunKeymapMutationAsync(
        Func<CancellationToken, Task> mutation,
        bool reloadAfterBusy = true)
    {
        IsBusy = true;
        ErrorText = string.Empty;
        try
        {
            await mutation(CancellationToken.None).ConfigureAwait(true);
            await RefreshKeymapsAsync(CancellationToken.None).ConfigureAwait(true);
            if (reloadAfterBusy)
            {
                OnPropertyChanged(nameof(CanApply));
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = MappingErrorText(exception);
            _log?.Invoke($"mapping keymap operation failed: {exception}");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
