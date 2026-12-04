using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    public Task ApplyActuationAsync(bool allKeys = false, CancellationToken cancellationToken = default)
    {
        if (IsBusy || _readStarting != 0 || !_canWrite || !_loaded ||
            SelectedRow is not { CanEditActuation: true } selected) return Task.CompletedTask;
        var targets = allKeys ? Rows.Where(row => OpenSynapse.Windows.Devices.RazerHidDeviceService
            .IsAnalogMappingKey(_productId, row.ButtonId)).ToArray() : [selected];
        return ApplyActuationToKeysAsync(targets.Select(row => row.ButtonId).ToArray(), Mode,
            selected.ActuationMillimeters, cancellationToken);
    }

    internal async Task<bool> ApplyActuationToKeysAsync(IReadOnlyList<byte> buttons, byte mode,
        double millimeters, CancellationToken cancellationToken = default)
    {
        if (IsBusy || _readStarting != 0 || !_canWrite || buttons.Count == 0) return false;
        if (_mappingProfileSaver is null)
        {
            ErrorText = AppStrings.Text("MacroSaveFailed");
            return false;
        }
        var backups = new List<(byte Button, RazerAnalogActuation Value)>();
        var mappings = new List<OpenSynapse.Core.Profiles.ButtonMappingProfile>();
        var attempted = 0;
        var saved = false;
        IsMappingOperationActive = true;
        IsBusy = true;
        foreach (var row in Rows) row.SetActuationBusy(true);
        try
        {
            ErrorText = string.Empty;
            StatusText = string.Empty;
            var value = RazerAnalogActuationCatalog.Create(_productId, millimeters);
            await _transport.RunInMappingModeAsync(async token =>
            {
                var table = await _transport.GetActuationsAsync(buttons, token)
                    .ConfigureAwait(true);
                foreach (var button in buttons)
                {
                    var assignment = await _transport.GetAssignmentAsync(button, mode, token).ConfigureAwait(true);
                    var actual = assignment.Actuation ?? (table.TryGetValue(button, out var band) ? band : (RazerAnalogActuation?)null)
                        ?? throw new InvalidDataException(AppStrings.Text("MappingActuationReadRequired"));
                    backups.Add((button, actual));
                    mappings.Add(ToProfileMapping(button, mode, assignment with { Actuation = value }));
                }
                foreach (var button in buttons)
                {
                    // A device may accept the write and fail its readback.
                    attempted++;
                    await _transport.SetActuationAsync(button, mode, value, token).ConfigureAwait(true);
                }
            }, cancellationToken, forWrite: true).ConfigureAwait(true);
            await _mappingProfileSaver(mappings, cancellationToken).ConfigureAwait(true);
            saved = true;
            foreach (var row in Rows.Where(row => buttons.Contains(row.ButtonId))) row.ConfigureActuation(_productId, value);
            if (_mappingCompletedAsync is not null) await _mappingCompletedAsync(cancellationToken).ConfigureAwait(true);
            if (_afterApplyAsync is not null) await _afterApplyAsync(cancellationToken).ConfigureAwait(true);
            StatusText = AppStrings.FormatText("RazerHidMappingSavedCount", buttons.Count);
            return true;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException or OperationCanceledException)
        {
            ErrorText = MappingErrorText(exception);
            _log?.Invoke($"mapping actuation save failed: {exception}");
            return false;
        }
        finally
        {
            if (!saved)
                foreach (var backup in backups.Take(attempted).Reverse())
                {
                    using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try
                    {
                        await _transport.SetActuationAsync(backup.Button, mode, backup.Value, restore.Token)
                            .ConfigureAwait(true);
                        Rows.FirstOrDefault(row => row.ButtonId == backup.Button)?.ConfigureActuation(_productId, backup.Value);
                    }
                    catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException or OperationCanceledException)
                    {
                        ErrorText += Environment.NewLine + MappingErrorText(exception);
                        _log?.Invoke($"actuation restore button={backup.Button}: {exception}");
                    }
                }
            foreach (var row in Rows) row.SetActuationBusy(false);
            IsBusy = false;
            IsMappingOperationActive = false;
        }
    }
}
