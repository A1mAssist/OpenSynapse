using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public class RazerLegacyMouseMappingActionCatalog : IRazerMappingActionCatalog
{
    private readonly RazerLegacyMouseMappingProduct _product;
    private readonly RazerLegacyMouseMappingProtocol _protocol;
    private readonly bool _canUseDpiClutch;

    public RazerLegacyMouseMappingActionCatalog(ushort productId, bool canWriteDpi = true, bool canReadDpi = true)
    {
        _product = RazerLegacyMouseMappingCatalog.Find(productId) ??
            throw new NotSupportedException($"No legacy mapping catalog for 0x{productId:X4}.");
        _protocol = RazerLegacyMouseMappingProtocol.ForProduct(productId);
        _canUseDpiClutch = canReadDpi && canWriteDpi;
    }

    public int MaximumClutchDpi => _product.MaximumDpi;

    public bool SupportsGroup(RazerHidMappingGroup group) =>
        (group != RazerHidMappingGroup.DpiClutch || _product.SupportsDpiClutch && _canUseDpiClutch) && group is
        RazerHidMappingGroup.Keep or RazerHidMappingGroup.Off or RazerHidMappingGroup.MouseButton or
        RazerHidMappingGroup.KeyboardKey or RazerHidMappingGroup.Dpi or RazerHidMappingGroup.MediaKey or
        RazerHidMappingGroup.DoubleClick or RazerHidMappingGroup.WindowsShortcut or RazerHidMappingGroup.Macro or
        RazerHidMappingGroup.TurboKey or RazerHidMappingGroup.TurboButton or RazerHidMappingGroup.DpiClutch or
        RazerHidMappingGroup.SoftwareProfile;

    private int[] Indices(RazerHidMappingGroup group) =>
        Enumerable.Range(0, RazerHidMappingActions.OptionNames(group).Count).Where(index =>
            SupportsGroup(group) &&
            RazerHidMappingActions.CreateAction(group, index) is { } action &&
            IsSupportedAction(action.FunctionId, action.Data)).ToArray();

    public bool IsSupportedAction(byte functionId, IReadOnlyList<byte> data) =>
        _protocol.IsSupportedAction(functionId, data) &&
        (functionId != RazerHidMappingFunctions.Dpi || data.Count != 5 ||
         _canUseDpiClutch && (data[1] << 8 | data[2]) <= MaximumClutchDpi &&
         (data[3] << 8 | data[4]) <= MaximumClutchDpi);

    public RazerHidButtonAssignment DefaultAssignment(byte buttonId, byte mode = 0)
    {
        _protocol.ValidateInput(buttonId, mode);
        var assignment = RazerMappingDefaults.Get(_product.ProductId, false, buttonId, mode);
        if (assignment is not null && IsSupportedAction(assignment.FunctionId, assignment.Data)) return assignment;
        return new(buttonId, mode, RazerLegacyMouseMappingProtocol.PreservedNativeFunction, []);
    }

    public IReadOnlyList<string> OptionNames(RazerHidMappingGroup group, IReadOnlyList<RazerHidMacroOption>? macros = null)
    {
        if (!SupportsGroup(group)) return [];
        var names = RazerHidMappingActionCatalog.Instance.OptionNames(group, macros);
        return group is RazerHidMappingGroup.Macro or RazerHidMappingGroup.SoftwareProfile
            ? names : Indices(group).Select(index => names[index]).ToArray();
    }

    public RazerHidMappingAction? CreateAction(RazerHidMappingGroup group, int optionIndex, byte modifierMask = 0,
        IReadOnlyList<RazerHidMacroOption>? macros = null, int turboRate = 7, int profileId = 1,
        int dpiClutchX = 800, int dpiClutchY = 800, RazerHidMacroPlayback macroPlayback = RazerHidMacroPlayback.Once,
        int macroRepeatCount = 1)
    {
        if (group == RazerHidMappingGroup.DpiClutch &&
            (dpiClutchX > MaximumClutchDpi || dpiClutchY > MaximumClutchDpi)) return null;
        var indices = Indices(group);
        if (!SupportsGroup(group) || optionIndex < 0 || optionIndex >= indices.Length) return null;
        var action = RazerHidMappingActions.CreateAction(group, indices[optionIndex], modifierMask, macros,
            turboRate, profileId, dpiClutchX, dpiClutchY, macroPlayback, macroRepeatCount);
        return action is not null && IsSupportedAction(action.FunctionId, action.Data) ? action : null;
    }

    public RazerHidDecodedMapping? Decode(byte functionId, IReadOnlyList<byte> data)
    {
        if (!IsSupportedAction(functionId, data) ||
            RazerHidMappingActions.Decode(functionId, data) is not { } decoded) return null;
        var index = Array.IndexOf(Indices(decoded.Group), decoded.OptionIndex);
        return index < 0 ? null : decoded with { OptionIndex = index };
    }

    public string Describe(byte functionId, IReadOnlyList<byte> data, IReadOnlyList<RazerHidMacroOption>? macros = null) =>
        functionId != RazerLegacyMouseMappingProtocol.PreservedNativeFunction
            ? RazerHidMappingActionCatalog.Instance.Describe(functionId, data, macros)
            : AppStrings.Text("LegacyMouseMappingKeepNative") +
                (_protocol.DecodeNative(data) is { } native
                    ? " · " + RazerMappingActionNames.Localize(
                        RazerHidMappingActionCatalog.Instance.Describe(native.FunctionId, native.Data, macros)) : string.Empty);

    public string DescribeButton(byte buttonId)
    {
        if (RazerNagaSideButtonResolver.IsNagaProduct(_product.ProductId, null) &&
            RazerNagaSideButtonResolver.GetPanelButtonCount(_product.ProductId, buttonId) > 0)
            return new RazerNagaMappingActionCatalog(_product.ProductId).DescribeButton(buttonId);
        var input = _product.Inputs.FirstOrDefault(source => source.ButtonId == buttonId);
        if (input is not { InputType: 2 or 5 })
            return RazerHidMappingActionCatalog.Instance.DescribeButton(buttonId);
        var action = input.DefaultFunctionId == RazerHidMappingFunctions.Dpi && input.DefaultData is [5, ..]
            ? AppStrings.Text("RazerMappingGroupDpiClutch")
            : RazerMappingActionNames.Localize(
                RazerHidMappingActionCatalog.Instance.Describe(input.DefaultFunctionId, input.DefaultData));
        return input.InputType == 5 ? $"DKMM{input.InputCode - 0x1F} · {action}" : action;
    }
}
