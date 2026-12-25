#if DEBUG
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    internal static async Task VerifyAnalogJoystickSelectionAsync()
    {
        var transport = new KeyboardAutoApplyQaTransport();
        await using var model = CreateAnalogJoystickSelectionQaModel(transport);
        var w = model._analogJoystickRows.Single(row => row.KeyId == 18);
        var a = model._analogJoystickRows.Single(row => row.KeyId == 31);
        var revision = model._analogSelectionRevision;
        Require(ReferenceEquals(model.SelectedAnalogJoystickRow, w), "The initial physical key did not select its controller row.");

        model._analogJoystickRows.Move(0, model._analogJoystickRows.Count - 1);
        model.SelectedAnalogJoystickRow = a;
        a.Select((byte)RazerControllerButton.A);
        model.SelectAnalogJoystickKey(18);
        w.Select((byte)RazerControllerButton.B);
        model.SelectAnalogJoystickKey(31);
        Require(ReferenceEquals(model.SelectedAnalogJoystickRow, a) &&
            a.SelectedChoice.ButtonId == (byte)RazerControllerButton.A &&
            w.SelectedChoice.ButtonId == (byte)RazerControllerButton.B,
            "Switching physical keys or reordering rows lost a draft or used a row index.");

        model.SelectAnalogJoystickKey(110);
        model.SelectedAnalogJoystickRow = null;
        Require(model.SelectedAnalogJoystickKeyId == 110 && !model.HasSelectedAnalogJoystickRow &&
            model.SelectedAnalogJoystickKeyText == AppStrings.FormatText("GamepadRemapUnsupportedKey", "Esc"),
            "An unsupported key retained an editable controller row.");
        model.SelectAnalogJoystickKey(byte.MaxValue);
        model.SelectedAnalogJoystickRow = new AnalogJoystickKeyViewModel(18, "W", w.Choices);
        Require(model.SelectedAnalogJoystickKeyId == 110, "An unknown key or another device's row changed the selection.");
        Require(model._analogSelectionRevision == revision &&
            model._analogKeyKeys.Single(key => key.IsSelected).KeyId == 18 &&
            model.PrepareAnalogKeySelectionAutoApply(default) is null,
            "Controller selection changed actuation selection or prepared an automatic write.");

        model.ApplyAnalogJoystickWasdPreset();
        foreach (var (keyId, button) in new (byte, RazerControllerButton)[]
        {
            (18, RazerControllerButton.LeftStickUp), (32, RazerControllerButton.LeftStickDown),
            (31, RazerControllerButton.LeftStickLeft), (33, RazerControllerButton.LeftStickRight),
        })
        {
            Require(model._analogJoystickRows.Single(row => row.KeyId == keyId).SelectedChoice.ButtonId == (byte)button,
                $"WASD preset lost the supported direction for key {keyId}.");
        }
        model.ApplyAnalogJoystickTriggerPreset();
        Require(model._analogJoystickRows.Single(row => row.KeyId == 17).SelectedChoice.ButtonId == (byte)RazerControllerButton.LeftTrigger &&
            model._analogJoystickRows.Single(row => row.KeyId == 19).SelectedChoice.ButtonId == (byte)RazerControllerButton.RightTrigger,
            "The Q/E trigger preset changed its physical key IDs.");
        model.ResetAnalogJoystickEdits();
        Require(model._analogJoystickRows.All(row => row.SelectedChoice.ButtonId == row.LoadedButtonId),
            "Reset did not restore the loaded mappings.");
        w.SetLoaded((byte)RazerControllerButton.LeftStickDown);
        Require(w.SelectedChoice.ButtonId == (byte)RazerControllerButton.LeftStickDown,
            "A supported stick direction was lost during readback.");
        Require(!model.AnalogJoystickEnabled && model._analogJoystickReportMode == 0 && transport.Requests.Count == 0,
            "Selecting keys, presets or reset changed report mode or contacted hardware.");

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    internal static async Task<RazerHidDeviceViewModel> CreateAnalogJoystickSelectionPreviewAsync()
    {
        var model = CreateAnalogJoystickSelectionQaModel(new KeyboardAutoApplyQaTransport());
        await model.LoadAnalogKeyVisualAsync(CancellationToken.None);
        return model;
    }

    internal static RazerHidDeviceViewModel CreateAnalogJoystickSelectionQaModel(KeyboardAutoApplyQaTransport transport,
        RazerHidMappingViewModel? mapping = null)
    {
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x02A7)!;
        HashSet<RazerHidBackendCapability> capabilities = [RazerHidBackendCapability.AnalogKeyRead,
            RazerHidBackendCapability.AnalogKeyWrite, RazerHidBackendCapability.AnalogJoystickRead,
            RazerHidBackendCapability.AnalogJoystickWrite];
        if (mapping is not null) capabilities.UnionWith([RazerHidBackendCapability.MappingRead, RazerHidBackendCapability.MappingWrite]);
        var connection = new RazerHidDeviceConnection(definition, "qa-analog-joystick", "qa-analog-joystick",
            RazerHidEndpointState.Resolved, capabilities, new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        var model = new RazerHidDeviceViewModel(new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport),
            connection, mappingFactory: () => mapping);
        model.InitializeAnalogKeyLayout();
        foreach (var key in model._analogKeyKeys) key.HasTriggerReadback = true;
        model._analogKeyKeys.Single(key => key.KeyId == 18).IsSelected = true;
        model.InitializeAnalogJoystickRows();
        model.ApplyAnalogJoystickWasdPreset();
        model.ApplyAnalogJoystickTriggerPreset();
        foreach (var row in model._analogJoystickRows) row.SetLoaded(row.SelectedChoice.ButtonId);
        model._analogJoystickModeKnown = true;
        model.UpdateAnalogJoystickStatus();
        return model;
    }
}
#endif
