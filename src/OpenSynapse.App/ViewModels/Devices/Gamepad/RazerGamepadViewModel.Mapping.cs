using System.Globalization;
using Microsoft.UI.Xaml;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerGamepadViewModel
{
    private RazerGamepadButtonAssignmentRowViewModel? _selectedMappingButton;
    private int _mappingViewIndex;
    private bool _isMappingListExpanded;
    private bool _isMappingEditorOpen;
    private bool _isApplyingMappingAssignments;

    internal ushort MappingProductId => RazerProductAliases.Canonical(_connection.ProductId);
    internal IReadOnlyList<RazerGamepadMappingView> MappingViews =>
        RazerGamepadMappingLayouts.ForProduct(MappingProductId);

    public IReadOnlyList<string> MappingViewOptions =>
        MappingViews.Select(view => view.AdditionalKeys ? view.LabelKey : AppStrings.Text(view.LabelKey)).ToArray();
    public string MappingSchematicText => AppStrings.Text("RazerGamepadDiagramSchematic");
    public string MappingListText => AppStrings.Text("RazerGamepadDiagramList");
    public string MappingUnavailableText => AppStrings.Text("RazerGamepadDiagramUnavailable");
    public string MappingSelectText => AppStrings.Text("RazerGamepadDiagramSelect");
    public string MappingCurrentText => AppStrings.Text("RazerGamepadDiagramCurrent");
    public Visibility MappingEditorVisibility =>
        IsMappingEditorOpen && SelectedMappingButton is not null ? Visibility.Visible : Visibility.Collapsed;

    public bool IsMappingEditorOpen
    {
        get => _isMappingEditorOpen;
        set
        {
            if (SetField(ref _isMappingEditorOpen, value)) OnPropertyChanged(nameof(MappingEditorVisibility));
        }
    }

    public static string MappingAssignmentText(string displayText, string rawText) =>
        displayText == rawText ? AppStrings.Text("RazerHidEffectCustom") : displayText;

    public bool IsMappingListExpanded
    {
        get => _isMappingListExpanded;
        set => SetField(ref _isMappingListExpanded, value);
    }

    public int MappingViewIndex
    {
        get => _mappingViewIndex;
        set
        {
            if (!SetField(ref _mappingViewIndex, Math.Clamp(value, 0, Math.Max(0, MappingViews.Count - 1)))) return;
            OnPropertyChanged(nameof(MappingHotspots));
        }
    }

    public RazerGamepadButtonAssignmentRowViewModel? SelectedMappingButton
    {
        get => _selectedMappingButton;
        set
        {
            if (value is not null && !ButtonAssignments.Contains(value)) return;
            var changed = SetField(ref _selectedMappingButton, value);
            if (!_isApplyingMappingAssignments) IsMappingEditorOpen = value is not null;
            if (!changed) return;
            OnPropertyChanged(nameof(MappingEditorVisibility));
            if (value is null || MappingViews.Count == 0 ||
                MappingViews[MappingViewIndex].Inputs.Any(input => input.ButtonId == value.ButtonId)) return;
            var viewIndex = MappingViews.ToList().FindIndex(view =>
                view.Inputs.Any(input => input.ButtonId == value.ButtonId));
            if (viewIndex >= 0) MappingViewIndex = viewIndex;
        }
    }

    public IReadOnlyList<MappingDiagramHotspot> MappingHotspots => MappingViews.Count == 0
        ? []
        : MappingViews[MappingViewIndex].Inputs
            .Where(input => ButtonAssignments.Any(row => row.ButtonId == input.ButtonId))
            .Select(input =>
            {
                var row = ButtonAssignments.First(row => row.ButtonId == input.ButtonId);
                return new MappingDiagramHotspot(
                    row.MappingInputId, input.Label, input.X, input.Y, input.Width, input.Height,
                    MappingAssignmentText(row.AssignmentDisplayText, row.AssignmentText),
                    AnchorX: input.AnchorX, AnchorY: input.AnchorY,
                    LabelOnLeft: input.LabelOnLeft, LabelOrder: input.LabelOrder);
            }).ToArray();

    public void SelectMappingInput(string inputId)
    {
        if (byte.TryParse(inputId, NumberStyles.None, CultureInfo.InvariantCulture, out var buttonId) &&
            ButtonAssignments.FirstOrDefault(row => row.ButtonId == buttonId) is { } row)
        {
            SelectedMappingButton = row;
            IsMappingEditorOpen = true;
        }
    }

    private string? MappingButtonLabel(byte buttonId)
    {
        var playStation = RazerGamepadService.UsesPlayStationButtonLabels(_connection.ProductId);
        var key = buttonId switch
        {
            40 => "RazerGamepadLeftStick",
            41 => "RazerGamepadRightStick",
            44 => "RazerGamepadAssignmentControllerDPadUp",
            45 => "RazerGamepadAssignmentControllerDPadDown",
            46 => "RazerGamepadAssignmentControllerDPadLeft",
            47 => "RazerGamepadAssignmentControllerDPadRight",
            52 => playStation ? "RazerGamepadDiagramCreate" : "RazerGamepadAssignmentControllerView",
            53 => playStation ? "RazerGamepadDiagramOptions" : "RazerGamepadAssignmentControllerMenu",
            59 => "RazerGamepadDiagramTouchpad",
            _ => null,
        };
        if (key is not null) return AppStrings.Text(key);
        if (buttonId is >= 16 and <= 21) return $"M{buttonId - 15}";
        var label = buttonId switch
        {
            32 => playStation ? "×" : "A",
            33 => playStation ? "○" : "B",
            34 => playStation ? "□" : "X",
            35 => playStation ? "△" : "Y",
            36 => playStation ? "L1" : "LB",
            37 => playStation ? "R1" : "RB",
            38 => playStation ? "L2" : "LT",
            39 => playStation ? "R2" : "RT",
            61 => "Share",
            _ => null,
        };
        if (label is not null) return label;
        if (buttonId is >= 128 and <= 135)
        {
            var stick = AppStrings.Text(buttonId < 132 ? "RazerGamepadLeftStick" : "RazerGamepadRightStick");
            var direction = MappingButtonLabel((byte)(44 + (buttonId - 128) % 4));
            return $"{stick} · {direction}";
        }
        return MappingViews.SelectMany(view => view.Inputs)
            .FirstOrDefault(input => input.ButtonId == buttonId)?.Label;
    }
}
