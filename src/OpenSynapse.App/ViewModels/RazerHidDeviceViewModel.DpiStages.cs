using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private RazerHidDpiStages? _rememberedMouseDpiStages;

    public bool CanToggleDpiStages => CanWriteDpiStages && CanWriteDpi && !IsDpiStagesLoading &&
        _confirmedMouseDpiStages is not null && _basicState is { DpiX: not null, DpiY: not null } && CanEditDpiStages && CanEditDpi;
    public bool CanAddDpiStage => CanToggleDpiStages && DpiStages.Count < 5;
    public bool CanRemoveDpiStage => CanToggleDpiStages && DpiStages.Count > 1;
    public Visibility DpiStageRowsVisibility => VisibleWhen(DpiStagesEnabled ||
        !Connection.Capabilities.Contains(RazerHidBackendCapability.DpiStagesWrite) ||
        !Connection.Capabilities.Contains(RazerHidBackendCapability.DpiWrite) ||
        !Connection.Capabilities.Contains(RazerHidBackendCapability.DpiRead));

    public bool DpiStagesEnabled
    {
        get => DpiStages.Count > 1;
        set
        {
            if (value == DpiStagesEnabled || !CanToggleDpiStages) return;
            var current = new RazerHidDpiStage(1, _basicState!.DpiX!.Value, _basicState.DpiY!.Value,
                DpiStages[ActiveDpiStage - 1].Z);
            if (!value)
            {
                _rememberedMouseDpiStages = new(ActiveDpiStage,
                    DpiStages.Select(row => new RazerHidDpiStage(row.Number, row.X, row.Y, row.Z)).ToArray());
                ReplaceDpiStages(new(1, [current]), confirm: false);
                return;
            }

            var remembered = _rememberedMouseDpiStages;
            var stages = remembered?.Stages.ToArray() ?? new[] { 400, 800, 1600, 3200, 6400 }
                .Select((dpi, index) => new RazerHidDpiStage((byte)(index + 1),
                    Math.Min(dpi, MaximumDpi), Math.Min(dpi, MaximumDpi))).ToArray();
            var active = remembered is null ? 0 : remembered.ActiveStage - 1;
            if (stages[active].X != current.X || stages[active].Y != current.Y)
            {
                var matching = Array.FindIndex(stages, stage => stage.X == current.X && stage.Y == current.Y);
                if (matching >= 0) active = matching;
            }
            // Enabling stages must not change the pointer's current sensitivity.
            stages[active] = current with { Number = (byte)(active + 1), Z = stages[active].Z };
            ReplaceDpiStages(new((byte)(active + 1), stages), confirm: false);
        }
    }

    internal bool AddDpiStage()
    {
        if (!CanAddDpiStage) return false;
        var stages = DpiStages.Select(row => new RazerHidDpiStage(row.Number, row.X, row.Y, row.Z)).ToList();
        stages.Add(new((byte)(stages.Count + 1), _basicState!.DpiX!.Value, _basicState.DpiY!.Value,
            stages[ActiveDpiStage - 1].Z));
        ReplaceDpiStages(new(ActiveDpiStage, stages), confirm: false);
        return true;
    }

    internal bool RemoveDpiStage(RazerHidDpiStageRowViewModel row)
    {
        if (!CanRemoveDpiStage || !DpiStages.Contains(row)) return false;
        var removed = DpiStages.IndexOf(row);
        var active = ActiveDpiStage - 1;
        if (removed <= active) active = Math.Max(0, active - 1);
        var stages = DpiStages.Where(candidate => !ReferenceEquals(candidate, row))
            .Select((candidate, index) => new RazerHidDpiStage((byte)(index + 1), candidate.X, candidate.Y, candidate.Z)).ToArray();
        ReplaceDpiStages(new((byte)(active + 1), stages), confirm: false);
        return true;
    }

    private RazerHidDpiStages? ReadRememberedDpiStages()
    {
        var profile = ReadProfile(settings => settings.Viper.DpiStages);
        if (profile?.RememberedStages is not { Count: >= 2 and <= 5 } stages ||
            profile.RememberedActiveStage < 1 || profile.RememberedActiveStage > stages.Count ||
            stages.Where((stage, index) => stage.Number != index + 1 ||
                stage.X < 100 || stage.Y < 100 || stage.X > MaximumDpi || stage.Y > MaximumDpi).Any()) return null;
        return new(profile.RememberedActiveStage,
            stages.Select(stage => new RazerHidDpiStage(stage.Number, stage.X, stage.Y, stage.Z)).ToArray());
    }

    private void NotifyDpiStageModeChanged()
    {
        OnPropertyChanged(nameof(DpiStagesEnabled));
        OnPropertyChanged(nameof(DpiStageRowsVisibility));
        OnPropertyChanged(nameof(CanToggleDpiStages));
        OnPropertyChanged(nameof(CanAddDpiStage));
        OnPropertyChanged(nameof(CanRemoveDpiStage));
        foreach (var row in DpiStages) row.SetRemovable(CanRemoveDpiStage);
    }

    private static List<ViperDpiStageProfile> ToDpiStageProfiles(RazerHidDpiStages? state) =>
        state?.Stages.Select(stage => new ViperDpiStageProfile
            { Number = stage.Number, X = stage.X, Y = stage.Y, Z = stage.Z }).ToList() ?? [];

    private async Task WriteDpiStagesAndDpiAsync(
        RazerHidDpiStages state, int x, int y, byte profileId, CancellationToken token)
    {
        await _service.SetDpiStagesAsync(Connection, state, token, profileId);
        var reported = await _service.GetDpiStagesAsync(Connection, token, profileId: profileId);
        // Firmware metadata in each stage can change; compare the settings the user controls.
        if (reported.ActiveStage != state.ActiveStage ||
            !reported.Stages.Select(stage => (stage.X, stage.Y)).SequenceEqual(state.Stages.Select(stage => (stage.X, stage.Y))))
            throw new RazerReportMismatchException("DPI stage readback differs from the requested table.");

        // The table alone does not move the pointer on every model.
        var dpi = await _service.SetDpiAsync(Connection, x, y, token, profileId);
        // null means the firmware refuses the legacy current-DPI read-back. The stage
        // table above already confirmed the write, so an unreadable DPI is not a mismatch.
        if (dpi is { } value && (value.X != x || value.Y != (Connection.Definition.SupportsIndependentDpi ? y : x)))
            throw new RazerReportMismatchException("Active DPI readback differs from the requested sensitivity.");
    }
}
