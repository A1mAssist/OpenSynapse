using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed partial class DisplayWorkspace
{
    private Func<BladeProfileSettings>? _brightnessBladeProfile;

    internal void AttachBrightnessProfile(Func<BladeProfileSettings>? getProfile) =>
        _brightnessBladeProfile = getProfile;

    private async Task WriteDesiredInternalDisplayBrightnessAsync()
    {
        double? baselinePercent = null;
        try
        {
            while (!_isDisposed())
            {
                double requested;
                double lastConfirmedPercent;
                lock (_internalDisplayBrightnessGate)
                {
                    if (_desiredInternalDisplayBrightness is not double desired)
                    {
                        break;
                    }
                    requested = desired;
                    _desiredInternalDisplayBrightness = null;
                    _internalDisplayBrightnessInFlight = requested;
                    lastConfirmedPercent = _confirmedInternalDisplayBrightnessPercent;
                }

                var savingProfile = false;
                try
                {
                    baselinePercent ??= lastConfirmedPercent;
                    var applied = await _internalDisplayController!.SetBrightnessAsync(
                        requested, CancellationToken.None);
                    var appliedPercent = Math.Clamp(applied * 100, 0, 100);
                    lock (_internalDisplayBrightnessGate)
                    {
                        _internalDisplayBrightnessInFlight = null;
                        _confirmedInternalDisplayBrightnessPercent = appliedPercent;
                        // Publishing an older reply also fires the Slider's ValueChanged.
                        if (_desiredInternalDisplayBrightness is null)
                        {
                            InternalDisplayBrightnessPercent = _confirmedInternalDisplayBrightnessPercent;
                        }
                    }
                    _setDisplayError(string.Empty);

                    bool drained;
                    lock (_internalDisplayBrightnessGate)
                    {
                        drained = _desiredInternalDisplayBrightness is null;
                    }
                    if (!drained)
                    {
                        continue;
                    }

                    // Persist once after the slider settles, not on every tick.
                    savingProfile = true;
                    await SaveBrightnessProfileAsync(
                        appliedPercent, baselinePercent.Value, CancellationToken.None);
                    break;
                }
                catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                {
                    _diagnosticLog.TryWrite("display-brightness", exception.ToString());
                    _setDisplayError(AppStrings.FormatText("ScreenBrightnessError", exception.Message));
                    var restorePercent = savingProfile && baselinePercent is double baseline
                        ? baseline
                        : lastConfirmedPercent;
                    bool hasPending;
                    lock (_internalDisplayBrightnessGate)
                    {
                        _internalDisplayBrightnessInFlight = null;
                        hasPending = _desiredInternalDisplayBrightness is not null;
                    }

                    if (hasPending) continue;
                    lock (_internalDisplayBrightnessGate)
                    {
                        _confirmedInternalDisplayBrightnessPercent = restorePercent;
                    }
                    if (!savingProfile)
                    {
                        await RestoreBrightnessAsync(restorePercent);
                    }
                    InternalDisplayBrightnessPercent = _confirmedInternalDisplayBrightnessPercent;
                    break;
                }
            }
        }
        finally
        {
            lock (_internalDisplayBrightnessGate)
            {
                _internalDisplayBrightnessInFlight = null;
                _internalDisplayBrightnessWriterActive = false;
                if (_desiredInternalDisplayBrightness is not null && !_isDisposed())
                {
                    _internalDisplayBrightnessWriterActive = true;
                    _internalDisplayBrightnessWriter = WriteDesiredInternalDisplayBrightnessAsync();
                }
            }
        }
    }

    private async Task SaveBrightnessProfileAsync(
        double percent,
        double previousPercent,
        CancellationToken cancellationToken)
    {
        var getProfile = _brightnessBladeProfile;
        if (getProfile is null)
        {
            return;
        }

        var target = getProfile();
        var previous = target.DisplayBrightnessPercent;
        target.DisplayBrightnessPercent = (int)Math.Round(
            percent, MidpointRounding.AwayFromZero);
        try
        {
            if (await _saveProfileAsync(cancellationToken))
            {
                return;
            }
        }
        catch (InvalidDataException exception)
        {
            target.DisplayBrightnessPercent = previous;
            await RestoreBrightnessAsync(previousPercent);
            throw new InvalidOperationException(
                AppStrings.FormatText("ProfileSaveError", exception.Message), exception);
        }
        catch
        {
            target.DisplayBrightnessPercent = previous;
            await RestoreBrightnessAsync(previousPercent);
            throw;
        }

        target.DisplayBrightnessPercent = previous;
        await RestoreBrightnessAsync(previousPercent);
        throw new InvalidOperationException(
            AppStrings.FormatText("ProfileSaveError", AppStrings.Text("ScreenBrightnessLabel")));
    }

    private async Task RestoreBrightnessAsync(double percent)
    {
        if (_internalDisplayController is null)
        {
            return;
        }

        try
        {
            await _internalDisplayController.SetBrightnessAsync(
                Math.Clamp(percent / 100d, 0, 1), CancellationToken.None);
        }
        catch
        {
            // The save error is the failure the caller must report.
        }
    }
}
