using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Runtime;

internal sealed partial class StudioPlaybackSession
{
    internal async Task ApplyOutputCoreAsync(StudioOutputScope? resumeScope, StudioProject? requested = null)
    {
        if (_disposed != 0 || _isBusy || (_lighting is null && _hidRouter is null && _argbRouter is null &&
            _headsetRouter is null && _chromaRouter is null &&
            _iotRouter is null && _asrockRouter is null && _coolingPadRouter is null &&
            _packOutputs.Count == 0 && !Devices.Any(d => d.PackPort is not null)))
        {
            return;
        }
        await RefreshLayoutsAsync();
        var applied = new List<string>();
        var startOutputPump = _outputTask is { IsCompleted: false };
        var wasApplied = IsApplied;
        var logicalScope = (resumeScope ?? requested?.SelectedProfile?.OutputScope ?? PendingScope).Clone();
        if (_profileLighting is null && _replay is null)
            FreezeManualOutput(StudioProjectCodec.Deserialize(
                StudioProjectCodec.SerializePlayback(_project, logicalScope, _activeScene)));
        IsBusy = true;
        await _outputUpdateGate.WaitAsync();
        try
        {
            var scope = EffectiveOutputScope(logicalScope);
            var blade = Devices.FirstOrDefault(device => device.IsOutputAvailable && ScopeIncludes(scope, device) &&
                (device.IsBlade || (device.Descriptor is not null &&
                    DeviceProtocolFamilies.UsesBladeMatrix(device.Descriptor.ProtocolFamily))));
            // A router can discover a target during Apply. In that case the final
            // reconciliation starts capture once there is a real consumer.
            if (HasAvailableOutput(scope))
            {
                _applyingOutput = true;
                await EnsureInputAsync();
            }
            if (_appliedBlade is not null && !_appliedBlade.HasSameIdentity(blade))
                await TryReleaseBladeAsync();
            else if (_bladeRestoreId is not null) await TryReleaseBladeAsync();
            _packOutputs.Release(scope);
            await SetRouterTargetsAsync(scope);
            _appliedScope = logicalScope;
            _activeScope = scope;
            _outputWorldDirty = true;
            EnsureWorld(output: true);
            if (!wasApplied)
            {
                _outputWorld.RestartOutputClock();
                _inputClock.Restart();
            }

            if (_lighting is not null && blade is not null && _appliedBlade is null)
            {
                // The live manifest is the authority for the sparse map. A 2024
                // Blade 16 is 7 x 15 logical -> 6 x 16 device, not the 2025
                // 7 x 16 -> 6 x 17 layout.
                var layout = blade.BladeFrameMode == StudioBladeFrameMode.Direct
                    ? null
                    : await _visualLoader
                        .LoadLayoutAsync(blade.EffectiveProductId, CancellationToken.None)
                        .ConfigureAwait(true);
                var (rows, columns) = layout is { MatrixRows: > 0, MatrixColumns: > 0 }
                    ? (layout.MatrixRows, layout.MatrixColumns)
                    : FrameSize(blade);
                _source = new StudioBladeFrameSourceV2(
                    blade.BladeFrameMode,
                    rows,
                    columns,
                    (inputRows, inputColumns) =>
                        _inputSampler?.Sample(inputRows, inputColumns) ?? default,
                    layout);
                if (blade.EffectiveInstanceId is { } bladeInstanceId)
                {
                    _source.AttachWorld(_outputWorld, bladeInstanceId);
                }
                _source.Update(BuildLayersFor(blade, output: true));
                RestoreBladeHeldKeys(blade, rows, columns);
                await _lighting.ApplyExternalAsync(
                    _devices().Where(device => StudioLedSelection.SameInstance(
                        device.Id, blade.EffectiveInstanceId)).ToArray(),
                    _source,
                    restorePersistentEffect: _restoreAfterExternal is null);
                _appliedBlade = blade;
                _source.TriggerPlayback(new StudioTriggerInput(0, 0), _inputClock.Elapsed.TotalSeconds);
            }
            if (_appliedBlade is { } retainedBlade)
            {
                RefreshWorldSources();
                applied.Add(retainedBlade.Name);
            }

            if (_hidRouter is not null)
            {
                var targets = _hidRouter.GetTargets();
                if (targets.Count > 0)
                {
                    RefreshHidSnapshots(targets);
                    StartOutputPump();
                    foreach (var target in wasApplied ? [] : targets)
                    {
                        _hidRouter.TriggerPlayback(target.InstanceId, new StudioTriggerInput(0, 0), 0);
                    }
                    startOutputPump = true;
                    applied.AddRange(targets.Select(target => target.Definition.DisplayName));
                }
            }

            await ApplyArgbAsync(applied, startOutputPump);
            ApplyChroma(applied, ref startOutputPump);
            await ApplyCoolingPadAsync(applied);
            await ApplyIotAsync(applied).ConfigureAwait(true);
            await ApplyAsRockAsync(applied).ConfigureAwait(true);
            if (await ApplyHeadsetAsync(applied) && !startOutputPump)
            {
                StartOutputPump();
                startOutputPump = true;
            }

            if (_disposed == 0) _packOutputs.Refresh(_activeScope, applied);
            var detached = _profileLighting is null && Devices.Any(device => device.IsOutputAvailable &&
                ScopeIncludes(logicalScope, device) && _onboardDetachedDevices.Contains(device.EffectiveInstanceId!));
            IsApplied = applied.Count > 0 || detached;
            if (applied.Count == 0 && startOutputPump) await StopOutputPumpAsync();
            _appliedNames.Clear();
            if (applied.Count > 0)
                foreach (var target in scope.Targets) _appliedNames[target.InstanceId] = target.Name;
            NotifyOutputScope();
            if (resumeScope is null && _profileLighting is null && applied.Count > 0)
                await SaveAppliedProjectAsync();
            if (applied.Count > 0)
                StatusText = AppStrings.FormatText("LightingStudioStatusApplied", string.Join(", ", applied)) +
                    (detached ? " · " + OnboardOutputStatus : string.Empty);
            else if (IsApplied)
                StatusText = OnboardOutputStatus;
            else
                StatusText = AppStrings.Text(_waitingForDevices ? "LightingStudioWaiting" : "LightingStudioStatusNoDevice");
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (_appliedBlade is null) _source = null;
            IsApplied = wasApplied || _packOutputs.Count != 0 || _appliedBlade is not null ||
                _hidRouter?.OwnedInstanceIds.Count > 0 || _argbRouter?.OwnedInstanceIds.Count > 0 ||
                _headsetRouter?.OwnedInstanceIds.Count > 0 || _chromaRouter?.OwnedInstanceIds.Count > 0 ||
                _coolingPadRouter?.OwnedInstanceIds.Count > 0 ||
                _iotRouter?.OwnedInstanceIds.Count > 0 || _asrockRouter?.OwnedInstanceIds.Count > 0;
            StatusText = AppStrings.FormatText("LightingStudioStatusApplyFailed", exception.Message);
            if (_profileEffect is not null) throw new InvalidOperationException(StatusText, exception);
        }
        finally
        {
            _outputUpdateGate.Release();
            _applyingOutput = false;
            IsBusy = false;
            NotifyOutputScope();
            UpdateOnboardProfileWatch();
            await EnsureInputAsync();
        }
    }

}
