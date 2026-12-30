using System.ComponentModel;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerGamepadService
{
    private readonly SemaphoreSlim _calibrationGate = new(1, 1);

    public ushort ProductId => _productId;
    public bool SupportsCalibration => RazerGamepadCalibrationRules.Supports(_productId);

    public Task<RazerGamepadRawInput> ReadRawInputAsync(CancellationToken cancellationToken = default) =>
        ReadRawInputCoreAsync(cancellationToken);

    private async Task<RazerGamepadRawInput> ReadRawInputCoreAsync(CancellationToken cancellationToken) =>
        RazerGamepadProtocol.ReadRawInput(
            await QueryAsync(
                RazerGamepadProtocol.CreateGetRawInputRequest,
                "read raw input",
                cancellationToken).ConfigureAwait(false));

    public Task<RazerGamepadCalibration> ReadCalibrationSnapshotAsync(
        CancellationToken cancellationToken = default) =>
        ReadCalibrationAsync(RazerGamepadCalibrationControl.LeftJoystick, cancellationToken);

    public async Task<RazerGamepadCalibrationWriteResult> SetCalibrationAsync(
        RazerGamepadCalibrationControl control,
        IReadOnlyList<ushort> blockValues,
        CancellationToken cancellationToken = default)
    {
        RequireCalibrationSupport();
        if (control is not (
            RazerGamepadCalibrationControl.LeftJoystick or
            RazerGamepadCalibrationControl.RightJoystick or
            RazerGamepadCalibrationControl.LeftTrigger or
            RazerGamepadCalibrationControl.RightTrigger))
        {
            throw new ArgumentOutOfRangeException(nameof(control));
        }

        ArgumentNullException.ThrowIfNull(blockValues);
        var part = RazerGamepadCalibrationRules.PartFor(control);
        var (_, count) = RazerGamepadCalibrationRules.Slice(part);
        if (blockValues.Count != count)
        {
            throw new ArgumentException(
                $"{part} calibration requires {count} values.", nameof(blockValues));
        }

        var desiredBlock = blockValues.ToArray();
        RazerGamepadCalibrationRules.ValidateBlock(_productId, part, desiredBlock);

        await _calibrationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = await ReadCalibrationAsync(control, cancellationToken).ConfigureAwait(false);
            var desiredValues = RazerGamepadCalibrationRules.Merge(previous.Values, part, desiredBlock);
            if (RazerGamepadCalibrationRules.Extract(previous.Values, part).SequenceEqual(desiredBlock))
            {
                return new(previous, Changed: false);
            }

            var actual = await WriteCalibrationCoreAsync(
                previous,
                desiredValues,
                [control],
                cancellationToken).ConfigureAwait(false);
            return new(actual, Changed: true);
        }
        finally
        {
            _calibrationGate.Release();
        }
    }

    public async Task<RazerGamepadCalibrationWriteResult> SetCalibrationSnapshotAsync(
        RazerGamepadCalibration desired,
        CancellationToken cancellationToken = default)
    {
        RequireCalibrationSupport();
        ArgumentNullException.ThrowIfNull(desired);
        if (desired.Values.Count != RazerGamepadProtocol.CalibrationValueCount)
        {
            throw new ArgumentException($"Calibration must contain {RazerGamepadProtocol.CalibrationValueCount} values.", nameof(desired));
        }

        var desiredValues = desired.Values.ToArray();
        RazerGamepadCalibrationRules.ValidateFull(_productId, desiredValues);

        await _calibrationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = await ReadCalibrationAsync(
                RazerGamepadCalibrationControl.LeftJoystick,
                cancellationToken).ConfigureAwait(false);
            var changedControls = new List<RazerGamepadCalibrationControl>();
            foreach (var control in CalibrationControls)
            {
                var part = RazerGamepadCalibrationRules.PartFor(control);
                if (!RazerGamepadCalibrationRules.Extract(previous.Values, part)
                        .SequenceEqual(RazerGamepadCalibrationRules.Extract(desiredValues, part)))
                {
                    changedControls.Add(control);
                }
            }

            if (changedControls.Count == 0)
            {
                return new(previous, Changed: false);
            }

            var actual = await WriteCalibrationCoreAsync(
                previous,
                desiredValues,
                changedControls,
                cancellationToken).ConfigureAwait(false);
            return new(actual, Changed: true);
        }
        finally
        {
            _calibrationGate.Release();
        }
    }

    private static readonly RazerGamepadCalibrationControl[] CalibrationControls =
    [
        RazerGamepadCalibrationControl.LeftJoystick,
        RazerGamepadCalibrationControl.RightJoystick,
        RazerGamepadCalibrationControl.LeftTrigger,
        RazerGamepadCalibrationControl.RightTrigger,
    ];

    private async Task<RazerGamepadCalibration> WriteCalibrationCoreAsync(
        RazerGamepadCalibration previous,
        ushort[] desiredValues,
        IReadOnlyList<RazerGamepadCalibrationControl> controls,
        CancellationToken cancellationToken)
    {
        var attempted = new List<RazerGamepadCalibrationControl>();
        try
        {
            foreach (var control in controls)
            {
                var part = RazerGamepadCalibrationRules.PartFor(control);
                var desiredBlock = RazerGamepadCalibrationRules.Extract(desiredValues, part);
                attempted.Add(control);
                await QueryAsync(
                    transaction => RazerGamepadProtocol.CreateSetCalibrationRequest(
                        transaction,
                        RazerGamepadCalibrationRules.ForControl(control, desiredValues)),
                    $"set calibration {part}",
                    cancellationToken).ConfigureAwait(false);

                var readback = await ReadCalibrationAsync(control, cancellationToken).ConfigureAwait(false);
                var actualBlock = RazerGamepadCalibrationRules.Extract(readback.Values, part);
                if (!actualBlock.SequenceEqual(desiredBlock))
                {
                    throw new InvalidOperationException(
                        $"{part} calibration readback did not match the requested range.");
                }

                RazerGamepadCalibrationRules.ValidateBlock(_productId, part, actualBlock);
            }

            var final = await ReadCalibrationAsync(
                RazerGamepadCalibrationControl.LeftJoystick,
                cancellationToken).ConfigureAwait(false);
            foreach (var control in controls)
            {
                var part = RazerGamepadCalibrationRules.PartFor(control);
                var expectedBlock = RazerGamepadCalibrationRules.Extract(desiredValues, part);
                var finalBlock = RazerGamepadCalibrationRules.Extract(final.Values, part);
                if (!finalBlock.SequenceEqual(expectedBlock))
                {
                    throw new InvalidOperationException(
                        $"{part} calibration differed in the final snapshot.");
                }
            }

            return final;
        }
        catch (Exception original)
        {
            var recoveryErrors = new List<string>();
            foreach (var control in attempted.AsEnumerable().Reverse())
            {
                var part = RazerGamepadCalibrationRules.PartFor(control);
                var previousBlock = RazerGamepadCalibrationRules.Extract(previous.Values, part);
                var restoreValues = RazerGamepadCalibrationRules.Merge(
                    desiredValues,
                    part,
                    previousBlock);
                try
                {
                    await QueryAsync(
                        transaction => RazerGamepadProtocol.CreateSetCalibrationRequest(
                            transaction,
                            RazerGamepadCalibrationRules.ForControl(control, restoreValues)),
                        $"restore calibration {part}",
                        CancellationToken.None).ConfigureAwait(false);
                    var restored = await ReadCalibrationAsync(control, CancellationToken.None).ConfigureAwait(false);
                    var restoredBlock = RazerGamepadCalibrationRules.Extract(restored.Values, part);
                    if (!restoredBlock.SequenceEqual(previousBlock))
                    {
                        throw new InvalidOperationException("Restored calibration readback did not match.");
                    }
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _diagnostic?.Invoke($"gamepad restore calibration {part} failed: {exception.Message}");
                    recoveryErrors.Add($"{part}: {exception.Message}");
                }
            }

            if (recoveryErrors.Count == 0)
            {
                try
                {
                    var snapshot = await ReadCalibrationAsync(
                        RazerGamepadCalibrationControl.LeftJoystick,
                        CancellationToken.None).ConfigureAwait(false);
                    foreach (var control in attempted)
                    {
                        var part = RazerGamepadCalibrationRules.PartFor(control);
                        if (!RazerGamepadCalibrationRules.Extract(snapshot.Values, part)
                                .SequenceEqual(RazerGamepadCalibrationRules.Extract(previous.Values, part)))
                        {
                            recoveryErrors.Add($"{part}: restored snapshot differs from the previous calibration.");
                        }
                    }
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    recoveryErrors.Add($"snapshot: {exception.Message}");
                }
            }

            var restoredOk = recoveryErrors.Count == 0;
            var recoveryText = restoredOk
                ? "Previous calibration was restored."
                : $"Restoring the previous calibration failed: {string.Join("; ", recoveryErrors)}";
            throw new RazerGamepadCalibrationWriteException(
                $"Calibration write failed: {original.Message}. {recoveryText}",
                original,
                restoredOk,
                restoredOk ? null : string.Join("; ", recoveryErrors),
                previous);
        }
    }

    private void RequireCalibrationSupport()
    {
        if (!SupportsCalibration)
        {
            throw new NotSupportedException(
                $"Razer product 0x{_productId:X4} has no Wolverine V4 calibration flow.");
        }
    }
}
