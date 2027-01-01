using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    private static bool SameGamepadBindingsInUi(
        IReadOnlyList<RazerKeypadGamepadBinding> left,
        IReadOnlyList<RazerKeypadGamepadBinding> right)
    {
        if (left.Count != right.Count) return false;
        var map = left.ToDictionary(binding => (binding.ButtonId, binding.Mode));
        foreach (var binding in right)
        {
            if (!map.TryGetValue((binding.ButtonId, binding.Mode), out var previous) ||
                previous.KeymapId != binding.KeymapId ||
                previous.Axis != binding.Axis ||
                previous.Direction != binding.Direction ||
                previous.Button != binding.Button ||
                previous.CurveMode != binding.CurveMode ||
                Math.Abs(previous.DeadZonePercent - binding.DeadZonePercent) > 0.0001 ||
                !(previous.Points ?? []).SequenceEqual(binding.Points ?? []))
            {
                return false;
            }
        }

        return true;
    }

    private async Task RestoreGamepadBindingsSafeAsync(
        string keymapId,
        IReadOnlyList<RazerKeypadGamepadBinding> bindings)
    {
        if (!SupportsKeymaps || _productId != RazerKeypadInputCatalog.ProductId) return;
        try
        {
            await _transport.ReplaceGamepadBindingsAsync(
                keymapId, bindings, CancellationToken.None).ConfigureAwait(true);
            UpdateKeymapGamepadBindings(keymapId, bindings);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _log?.Invoke($"mapping gamepad binding restore failed: {exception}");
        }
    }
}
