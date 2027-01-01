using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.App.ViewModels;

public sealed class PackMouseViewModel : IDeviceBatteryRow, INotifyPropertyChanged, IMouseDpiStageEditor, IDisposable
{
    private PackStageTable? _confirmed;
    private PackStageTable? _memory;
    private byte _active;
    private readonly int[] _rates;
    private int _rateIndex = -1;
    private int _beforeRateEdit;
    private long? _tableEdit;
    private long? _rateEdit;
    private long? _axisEdit;
    private (double X, double Y, bool Restore) _beforeAxisEdit;
    private bool _applying;
    private bool _displaying;
    private bool _disposed;
    private bool _incompatibleTable;
    private string? _validation;

    internal PackMouseViewModel(IPackMouseEditor editor)
    {
        Editor = editor;
        Icon = Image(editor.Pack, "icon", 64);
        ProductImage = Image(editor.Pack, "deviceImage", 256) ?? Image(editor.Pack, "top", 256) ?? Icon;
        _rates = Capabilities.PollingRates.ToArray();
        PollingOptionTexts = _rates.Select(rate => $"{rate} Hz").ToArray();
        Editor.Changed += Refresh;
        Refresh();
    }

    internal IPackMouseEditor Editor { get; }
    internal BitmapImage? Icon { get; }
    internal BitmapImage? ProductImage { get; }

    internal static BitmapImage? Image(DevicePack pack, string role, int width, int match = 0)
    {
        using var bytes = pack.Presentation.OpenImage(role, match);
        if (bytes is null) return null;
        Span<byte> dimensions = stackalloc byte[4];
        bytes.Position = 16;
        bytes.ReadExactly(dimensions);
        bytes.Position = 0;
        using var stream = bytes.AsRandomAccessStream();
        var image = new BitmapImage { DecodePixelWidth = Math.Min(width, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(dimensions)) };
        try { image.SetSource(stream); return image; }
        catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException) { return null; }
    }
    internal bool IsEditing => _applying || _tableEdit.HasValue || _rateEdit.HasValue || _axisEdit.HasValue;
    public Visibility AxisVisibility => Visible(Capabilities.WriteDpi is not null);
    public Visibility AxisYVisibility => Visible(Capabilities.WriteDpi?.IndependentAxes == true);
    public string AxisXLabel => Capabilities.WriteDpi?.IndependentAxes == true ? "DPI X" : "DPI";
    public Visibility RestoreVisibility => Visible(Capabilities.VolatileDpi && Capabilities.WriteDpi is not null);
    public bool CanWriteAxes => Ready && Capabilities.WriteDpi is not null &&
        (Capabilities.CurrentDpi is null || Editor.State.CurrentDpi is not null);
    public double AxisX => Editor.State.CurrentDpi?.X ?? double.NaN;
    public double AxisY => Editor.State.CurrentDpi?.Y ?? double.NaN;
    public bool RestoreDpi => Editor.RestoreDpi;
    public double AxisMinimum => Capabilities.WriteDpi?.MinDpi ?? 0;
    public double AxisMaximum => Capabilities.WriteDpi?.MaxDpi ?? 65535;
    public double AxisStep => Capabilities.WriteDpi?.StepDpi ?? 1;
    internal void BeginAxisEdit()
    {
        if (_displaying || !CanWriteAxes || _axisEdit.HasValue) return;
        _beforeAxisEdit = (AxisX, AxisY, RestoreDpi);
        _axisEdit = Editor.BeginEdit();
    }

    internal void EndAxisEdit(double x, double y, bool restore)
    {
        // A read started before focus may have changed the hardware since editing began.
        if (_applying || !_axisEdit.HasValue || !_beforeAxisEdit.Equals((x, y, restore))) return;
        _axisEdit = null;
        if (!IsEditing) Refresh();
    }

    internal async Task ApplyAxesAsync(double x, double y, bool restore)
    {
        if (!CanWriteAxes || Capabilities.WriteDpi is not { } range) return;
        if (!range.IndependentAxes) y = x;
        if (!double.IsInteger(x) || !double.IsInteger(y) || !range.Accepts((int)x, (int)y))
        {
            _validation = AppStrings.FormatText("PackDpiRangeError", range.MinDpi, range.MaxDpi, range.StepDpi);
            NotifyStatus();
            return;
        }
        var edit = _axisEdit ?? Editor.BeginEdit();
        _applying = true;
        _validation = null;
        try { await Editor.ApplyAsync(edit, null, null, dpi: ((int)x, (int)y), restore: restore); }
        finally { _applying = false; _axisEdit = null; Refresh(); }
    }
    private PackCapabilities Capabilities => Editor.Capabilities;
    private bool Ready => !_disposed && !_applying && !Editor.CanRetrySave && Editor.CanWrite;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name => Editor.Device.Name;
    public string StatusText => _validation ?? (_incompatibleTable ? AppStrings.Text("PackIncompatible") : Editor.StatusText);
    public Visibility StatusVisibility => Visible(StatusText.Length > 0);
    public Visibility RetrySaveVisibility => Visible(Editor.CanRetrySave);
    public bool IsBatteryAvailable => Editor.State.HasBatteryReading;
    public int? BatteryPercent => Editor.State.BatteryPercent;
    public string BatteryText => BatteryPercent is { } percent ? $"{percent}%" : Editor.State.ChargeLevel switch
    {
        PackChargeLevel.Critical => AppStrings.Text("PackChargeCritical"),
        PackChargeLevel.Low => AppStrings.Text("PackChargeLow"),
        PackChargeLevel.Medium => AppStrings.Text("PackChargeMedium"),
        PackChargeLevel.High => AppStrings.Text("PackChargeHigh"),
        PackChargeLevel.Full => AppStrings.Text("PackChargeFull"),
        _ => NotRead,
    };
    public string ChargingText => Editor.State.Charging == true ? AppStrings.Text("Text_8FF04F66") : string.Empty;
    public Visibility BatteryVisibility => Visible(Capabilities.Battery &&
        (Capabilities.Stages is null || !IsBatteryAvailable || Editor.State.Charging == true));
    public Visibility PollingVisibility => Visible(Capabilities.PollingRate);
    public Visibility PollingReadVisibility => Visible(Capabilities.PollingRate &&
        (_rateIndex < 0 || _rates[_rateIndex] != Editor.State.PollingRate));
    public Visibility PollingWriteVisibility => Visible(PollingOptionTexts.Count > 0);
    public bool CanWritePolling => Ready && PollingOptionTexts.Count > 0 && Editor.State.PollingRate.HasValue;
    public string PollingRateText => Editor.State.PollingRate is { } rate ? $"{rate} Hz" : NotRead;
    public IReadOnlyList<string> PollingOptionTexts { get; }
    public int SelectedPollingRateIndex
    {
        get => _rateIndex;
        set
        {
            if (_displaying || !CanWritePolling || value == _rateIndex || value < 0 || value >= PollingOptionTexts.Count) return;
            BeginRateEdit();
            _rateIndex = value;
            Notify(nameof(SelectedPollingRateIndex));
        }
    }

    public Visibility SummaryVisibility => Visible(Capabilities.CurrentDpi is not null || Capabilities.Stages is not null || !Capabilities.Battery);
    public string SummaryText
    {
        get
        {
            var live = Editor.State.CurrentDpi;
            var current = live is { } dpi ? $"{AppStrings.Text("Loc_91A248FC39")} · {dpi.X} × {dpi.Y}" : null;
            if (_confirmed is not { } table) return current ??
                (Capabilities.CurrentDpi is null && Capabilities.Stages is null ? PollingRateText : NotRead);
            var row = table.Stages[table.ActiveStage - 1];
            var stage = AppStrings.FormatText("DpiStageSummary", table.ActiveStage, table.Stages.Length,
                $"{row.X} × {row.Y} DPI");
            return current is null || live == (row.X, row.Y) ? stage : current + Environment.NewLine + stage;
        }
    }

    public Visibility DpiStagesVisibility => Visible(Capabilities.Stages is not null);
    public Visibility DpiStagesWriteVisibility => Visible(Capabilities.CanSwitchStage);
    bool IMouseDpiStageEditor.FixedStageCount => Capabilities.Stages is { } range &&
        (!Capabilities.WriteTable || range.MinCount == range.MaxCount);
    public Visibility DpiStageRowsVisibility => Visible(DpiStages.Count > 0);
    public Visibility DpiSwitchUnavailableVisibility => Visibility.Collapsed;
    public bool IsDpiStagesLoading => _confirmed is null && StatusText.Length == 0;
    public Visibility DpiStagesLoadingVisibility => Visible(IsDpiStagesLoading);
    private bool CanSelectStage => Ready && !_incompatibleTable && Capabilities.CanSwitchStage && _confirmed is not null;
    public bool CanWriteDpiStages => CanSelectStage && Capabilities.WriteTable;
    public bool CanToggleDpiStages => CanWriteDpiStages && Capabilities.Stages is { MinCount: 1, MaxCount: > 1 };
    public bool CanAddDpiStage => CanWriteDpiStages && DpiStages.Count < Capabilities.Stages!.MaxCount &&
        (DpiStagesEnabled || _memory is null);
    public ObservableCollection<MouseDpiStageRowViewModel> DpiStages { get; } = [];
    public bool DpiStagesEnabled
    {
        get => DpiStages.Count > 1;
        set
        {
            if (_displaying || value == DpiStagesEnabled || !CanToggleDpiStages) return;
            BeginTableEdit();
            var current = DpiStages[_active - 1];
            if (!value)
            {
                _memory = Draft();
                ReplaceRows([Copy(current, 1)], 1);
            }
            else if (_memory is { } memory)
            {
                var rows = memory.Stages.ToList();
                rows[memory.ActiveStage - 1] = Copy(current, memory.ActiveStage);
                ReplaceRows(rows, memory.ActiveStage);
            }
            else ReplaceRows([Copy(current, 1), Copy(current, 2)], 1);
            NotifyControls();
        }
    }

    bool IMouseDpiStageEditor.SelectDpiStage(MouseDpiStageRowViewModel row)
    {
        if (!CanSelectStage || !row.IsSelectable || !DpiStages.Contains(row)) return false;
        _tableEdit ??= Editor.BeginEdit();
        SetActive(row.Number);
        return true;
    }

    bool IMouseDpiStageEditor.AddDpiStage()
    {
        if (!CanAddDpiStage) return false;
        BeginTableEdit();
        AddRow(Copy(DpiStages[_active - 1], DpiStages.Count + 1));
        NotifyControls();
        return true;
    }

    bool IMouseDpiStageEditor.RemoveDpiStage(MouseDpiStageRowViewModel row)
    {
        if (!CanWriteDpiStages || !row.CanRemove || !DpiStages.Contains(row)) return false;
        BeginTableEdit();
        var remaining = DpiStages.Where(stage => stage != row).Select((stage, i) => Copy(stage, i + 1)).ToList();
        ReplaceRows(remaining, row.Number <= _active && _active > 1 ? (byte)(_active - 1) : _active);
        NotifyControls();
        return true;
    }

    internal void BeginTableEdit()
    {
        if (!_displaying && CanWriteDpiStages) _tableEdit ??= Editor.BeginEdit();
    }

    internal void BeginRateEdit()
    {
        if (_rateEdit.HasValue || !CanWritePolling) return;
        _beforeRateEdit = _rateIndex;
        _rateEdit = Editor.BeginEdit();
    }

    internal void EndUnchangedEdits()
    {
        if (!IsEditing || _applying || _disposed) return;
        if (_tableEdit.HasValue && Draft().Matches(_confirmed)) _tableEdit = null;
        if (_rateIndex == _beforeRateEdit) _rateEdit = null;
        if (!IsEditing) Refresh();
    }

    internal void DiscardDraft()
    {
        if (_applying || _disposed) return;
        _axisEdit = _tableEdit = _rateEdit = null;
        Refresh();
    }

    internal Func<Task<string?>>? PrepareTable()
    {
        if (_tableEdit is not { } edit || !CanSelectStage) return null;
        var target = Draft();
        var range = Capabilities.Stages!;
        if (!target.Fits(range))
        {
            _validation = AppStrings.FormatText("PackDpiRangeError", range.MinDpi, range.MaxDpi, range.StepDpi);
            NotifyStatus();
            return null;
        }
        _validation = null;
        if (!target.Matches(_confirmed))
        {
            var remembered = target.Stages.Length == 1 ? _memory : null;
            return () => ApplyAsync(edit, target, null, remembered);
        }
        _tableEdit = null;
        Refresh();
        return null;
    }

    internal Func<Task<string?>>? PrepareRate()
    {
        if (_rateEdit is not { } edit || !CanWritePolling) return null;
        if (_rateIndex >= 0 && _rateIndex != _beforeRateEdit)
        {
            var rate = _rates[_rateIndex];
            if (rate != Editor.State.PollingRate) return () => ApplyAsync(edit, null, rate);
        }
        _rateEdit = null;
        Refresh();
        return null;
    }

    private async Task<string?> ApplyAsync(long edit, PackStageTable? table, int? rate, PackStageTable? remembered = null)
    {
        if (_disposed) return AppStrings.Text("PackScopeChanged");
        _applying = true;
        NotifyControls();
        try
        {
            if (await Editor.ApplyAsync(edit, table, rate, remembered)) return null;
            return Editor.StatusText.Length > 0 ? Editor.StatusText : AppStrings.Text("PackWriteFailed");
        }
        finally
        {
            _applying = false;
            if (table is not null) _tableEdit = null;
            else _rateEdit = null;
            Refresh();
        }
    }

    private void Refresh()
    {
        if (_disposed) return;
        if (_applying || IsEditing && Editor.CanWrite) { NotifyStatus(); return; }
        _axisEdit = _tableEdit = _rateEdit = null;
        var state = Editor.State;
        var range = Capabilities.Stages;
        _confirmed = state.Stages;
        _memory = null;
        _validation = null;
        var (saved, remembered) = Editor.SavedStages;
        _incompatibleTable = range is not null && (saved is { Stages.Length: > 0 } && !saved.Fits(range) ||
            remembered?.Fits(range) == false);
        if (!_incompatibleTable && _confirmed is { Stages.Length: 1 } && remembered is { Stages.Length: > 1 })
            _memory = remembered;
        _rateIndex = state.PollingRate is { } hz ? Array.IndexOf(_rates, hz) : -1;
        _displaying = true;
        try
        {
            if (_confirmed is null) ReplaceRows([], 0);
            else if (DpiStages.Count != _confirmed.Stages.Length || DpiStages.Where((row, index) =>
                row.X != _confirmed.Stages[index].X || row.Y != _confirmed.Stages[index].Y).Any())
                ReplaceRows(_confirmed.Stages, _confirmed.ActiveStage);
            else SetActive(_confirmed.ActiveStage);
            if (_confirmed is { } current)
                foreach (var row in DpiStages)
                    row.SetIndicator(current.Colors.Length == DpiStages.Count ? current.Colors[row.Number - 1] : null);
            NotifyControls();
        }
        finally { _displaying = false; }
    }

    private void SetActive(byte number)
    {
        _active = number;
        foreach (var row in DpiStages) row.SetActive(row.Number == number);
    }

    private void ReplaceRows(IReadOnlyList<PackDpiStage> rows, byte active)
    {
        _active = active;
        foreach (var row in DpiStages) row.PropertyChanged -= RowChanged;
        DpiStages.Clear();
        foreach (var row in rows) AddRow(row);
    }

    private void AddRow(PackDpiStage stage)
    {
        var range = Capabilities.Stages!;
        var row = new MouseDpiStageRowViewModel(stage.Number, stage.X, stage.Y, stage.Z,
            CanWriteDpiStages, range.MinDpi, range.MaxDpi, range.StepDpi, range.IndependentAxes, !Capabilities.WriteTable);
        row.SetActive(row.Number == _active);
        row.PropertyChanged += RowChanged;
        DpiStages.Add(row);
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MouseDpiStageRowViewModel.X) or nameof(MouseDpiStageRowViewModel.Y)) BeginTableEdit();
    }

    private PackStageTable Draft() => new(_active, [.. DpiStages.Select(row => Copy(row, row.Number))]);

    private static PackDpiStage Copy(MouseDpiStageRowViewModel row, int number) =>
        new((byte)number, row.X, row.Y, row.Z);
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private static string NotRead => AppStrings.Text("DiagnosticProtocolUnavailable");
    private void Notify(string name) => PropertyChanged?.Invoke(this, new(name));

    private void NotifyStatus()
    {
        Notify(nameof(StatusText));
        Notify(nameof(StatusVisibility));
        Notify(nameof(RetrySaveVisibility));
    }

    private void NotifyControls()
    {
        var selectable = CanSelectStage;
        var editable = selectable && Capabilities.WriteTable;
        foreach (var row in DpiStages)
        {
            row.SetEditable(editable);
            row.SetSelectable(selectable);
            row.SetRemovable(editable && DpiStages.Count > Capabilities.Stages!.MinCount);
        }
        Notify(string.Empty);
    }

    public void RefreshLocalization()
    {
        foreach (var row in DpiStages) row.RefreshLocalization();
        Notify(string.Empty);
    }

    public void Dispose()
    {
        _disposed = true;
        Editor.Changed -= Refresh;
    }
}
