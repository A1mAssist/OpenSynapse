using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed class IntelXtuEditor
{
    private readonly IntelXtuState? _state;
    private readonly IntelXtuSettings? _saved;
    private readonly int[] _offsets;
    private readonly string _keep = AppStrings.Text("RazerGamepadAssignmentKeep");

    internal IntelXtuEditor(CpuPowerLimitReport? report = null, IntelXtuSettings? saved = null)
    {
        _state = report?.Xtu;
        _saved = saved;
        var current = _state?.Current;
        var on = AppStrings.Text("DiagnosticProtocolEnabled");
        var off = AppStrings.Text("DiagnosticProtocolDisabled");
        Pl2Modes = [Keep(current?.Pl2Enabled is { } enabled ? enabled ? on : off : null), on, off];
        Pl2Index = saved?.Pl2Enabled switch { true => 1, false => 2, _ => 0 };
        Windows = [Keep(current?.WindowSeconds is { } window ? $"{window:0.###} s" : null),
            .. (_state?.Windows ?? []).Select(v => $"{v:0.###} s")];
        _offsets = _state?.Offsets.OrderDescending().ToArray() ?? [];
        Offsets = [Keep(current?.OffsetMillivolts is { } offset ? $"{offset} mV" : null),
            .. _offsets.Select(v => $"{v} mV")];
        WindowIndex = saved?.WindowSeconds is { } seconds ? Array.IndexOf(_state?.Windows ?? [], seconds) + 1 : 0;
        OffsetIndex = saved?.OffsetMillivolts is { } mv ? Array.IndexOf(_offsets, mv) + 1 : 0;
    }

    private string Keep(string? value) => value is null ? _keep : $"{_keep} ({value})";
    internal bool MissingBackend => _state is null && _saved.HasValue;
    public Visibility PanelVisibility => _state is null ? Visibility.Collapsed : Visibility.Visible;
    public bool CanToggle => _state?.CanTogglePl2 == true;
    public bool CanChangeTime => Windows.Length > 1;
    public bool CanChangeOffset => Offsets.Length > 1;
    public string[] Pl2Modes { get; }
    public string[] Windows { get; }
    public string[] Offsets { get; }
    public int Pl2Index { get; set; }
    public int WindowIndex { get; set; }
    public int OffsetIndex { get; set; }

    internal CpuPowerLimitProfileIntent Intent(bool auto, double pl1, double pl2)
    {
        if (MissingBackend)
            throw new InvalidOperationException(AppStrings.Text("CpuXtuUnavailable"));
        if (auto) return new(true, 0, 0, _state is null ? null : new IntelXtuSettings());
        if (_state is null && (pl1 > CpuPowerLimit.MaximumWatts || pl2 > CpuPowerLimit.MaximumWatts))
            throw new InvalidOperationException(AppStrings.FormatText("CpuPowerLimitInvalid",
                CpuPowerLimit.MinimumWatts, CpuPowerLimit.MaximumWatts,
                CpuPowerLimit.MinimumWatts, CpuPowerLimit.MaximumWatts));
        if (_state is null) return new(false, pl1, pl2);
        if (WindowIndex < 0 || WindowIndex >= Windows.Length || OffsetIndex < 0 ||
            OffsetIndex >= Offsets.Length || Pl2Index is < 0 or > 2 ||
            _saved is { } saved && !_state.Supports(saved))
            throw new InvalidOperationException(AppStrings.Text("CpuXtuUnsupported"));
        return new(false, pl1, pl2, new IntelXtuSettings
        {
            Pl2Enabled = Pl2Index == 0 ? null : Pl2Index == 1,
            WindowSeconds = WindowIndex == 0 ? null : _state.Windows[WindowIndex - 1],
            OffsetMillivolts = OffsetIndex == 0 ? null : _offsets[OffsetIndex - 1],
        });
    }

    internal static string Describe(IntelXtuState state) =>
        $"Razer XTU · PL1 {state.MinPl1:0.###}–{state.MaxPl1:0.###} W · PL2 {state.MinPl2:0.###}–{state.MaxPl2:0.###} W";
}
