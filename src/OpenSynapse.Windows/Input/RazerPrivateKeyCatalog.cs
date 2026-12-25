using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Maps a Razer product's private DKM key slot to the label Synapse uses.
/// Slot numbers are product-scoped: 32 is DPI+ on a mouse and M1 on a keyboard.
/// </summary>
internal static class RazerPrivateKeyCatalog
{
    private static readonly Dictionary<ushort, IReadOnlyDictionary<int, string>> Mappings = Build(
        "0080,0083,008A,008C,00A1,00A2,00A3,00A5,00B8,00BE,00C0,00C4,00DE,00DF,00E5,00E6,00EF,00F0|82=CycleUpSensitivityStages",
        "0226,0228,0243,024E,025A,025D,0266,026B,026C,0292,0295,0298,02A5|82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "0073,0075,007C,0084,00AF,0A22|32=SensitivityStageUp;33=SensitivityStageDown;80=CycleUpProfile",
        "02A6,02CF,02D0,02D8,02E5,02E6|100=LEFT_BUTTON_02;101=LEFT_BUTTON_03;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "028F,0294,02A1,02A2,02A3|80=MEDIA_VOLUME_DOWN;81=MEDIA_VOLUME_UP;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "0078,007A,0091,0094,00E0|34=Button4;35=Button5;82=CycleUpSensitivityStages",
        "0099,00CB,00CC,00D6|80=CycleUpProfile;81=SensitivityClutch",
        "00AA,00AB,00AC|34=Button4;35=Button5;52=Button4;53=Button5;80=CycleUpProfile;81=SensitivityClutch;82=CycleUpSensitivityStages;84=ScrollModeSwitch", // DKM_M_03/04, DKM_SB_01/02/03, DKM_M_106
        "00E2,00E3|34=Button4;35=Button5;80=CycleUpProfile;82=CycleUpSensitivityStages;84=ScrollModeSwitch;89=HyperShift;210=AI_Launcher",
        "00EB|80=CycleUpProfile;89=HyperShift;210=AI_Launcher",
        "009E,00B2,00B4,00B6,00C2|32=SensitivityStageUp;33=SensitivityStageDown;82=CycleUpSensitivityStages",
        "0067,008D,008F,0093|2=Key1;3=Key2;32=SensitivityStageUp;33=SensitivityStageDown;4=Key3;5=Key4;6=Key5;7=Key6;8=Key7;80=CycleUpProfile",
        "0063,006A,006B|32=SensitivityStageUp;33=SensitivityStageDown;34=Button5;35=Button4",
        "0059,0070|32=SensitivityStageUp;33=SensitivityStageDown;34=Button4;35=Button5;80=CycleUpProfile",
        "0060|32=SensitivityStageUp;33=SensitivityStageDown;34=Button4;35=Button5",
        "0068,0069|32=SensitivityStageUp;33=SensitivityStageDown",
        "0046,009C|32=SensitivityStageUp;33=SensitivityStageDown",
        "00A4,00CF|210=Key9;32=SensitivityStageUp;33=SensitivityStageDown;80=CycleUpProfile;82=CycleUpSensitivityStages;84=ScrollModeSwitch;87=CycleUpScrollStages;89=Key8",
        "0203,0221|32=M1;33=M2;34=M3;35=M4;36=M5",
        "0287,0293|32=M1;33=M2;34=M3;35=M4;36=M5;37=M6;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "0085,0086,0088|32=SensitivityStageUp;33=SensitivityStageDown;80=CycleUpProfile;81=SensitivityClutch",
        "00C7,00D0|210=AI_Launcher;82=CycleUpSensitivityStages",
        "0096|2=Key1;3=Key2;4=Key3;5=Key4;6=Key5;7=Key6;8=Key7;80=CycleUpProfile;82=CycleUpSensitivityStages",
        "0065|32=CycleUpSensitivityStages;81=SensitivityClutch",
        "0064|32=SensitivityStageUp;33=SensitivityStageDown;35=Button4;80=CycleUpProfile;81=SensitivityClutch",
        "006C|32=SensitivityStageUp;33=SensitivityStageDown;80=CycleUpProfile;82=CycleUpSensitivityStages",
        "02CC|246=BUTTON_D2;247=AI_Launcher;32=BUTTON_M_01;33=BUTTON_M_02;34=BUTTON_M_03;35=BUTTON_M_04;65=BUTTON_D41;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "00DA|210=AI_Launcher;32=SensitivityStageUp;33=SensitivityStageDown;80=CycleUpProfile;82=CycleUpSensitivityStages",
        "00E7,00E8|2=Key1;210=Key9;3=Key2;32=SensitivityStageUp;33=SensitivityStageDown;4=Key3;5=Key4;6=Key5;7=Key6;8=Key7;80=CycleUpProfile;84=ScrollModeSwitch;89=HyperShift",
        "02EB|1=KEY_FN;103=DKM_KEYPAD_103;104=DKM_KEYPAD_104;105=KEY_ID_RIGHT_STICK_BTN",
        "02C4|247=AI_Launcher;32=BUTTON_M_01;33=BUTTON_M_02;34=BUTTON_M_03;35=BUTTON_M_04;36=BUTTON_M_05;65=BUTTON_D41;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY;96=DKM_KB_LEFTKNOB",
        "00DD|33=SensitivityStageDown;80=CycleUpProfile",
        "00D3|210=AI_Launcher;82=CycleUpSensitivityStages;89=HyperShift",
        "0050|2=Key1;3=Key2;32=SensitivityStageUp;33=SensitivityStageDown;4=Key3;5=Key4;6=Key5;7=Key6;8=Key7",
        "02D4|246=BUTTON_D2;247=AI_Launcher;32=BUTTON_M_01;33=BUTTON_M_02;34=BUTTON_M_03;35=BUTTON_M_04;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "00F1|210=Key9;32=SensitivityStageUp;33=SensitivityStageDown;80=CycleUpProfile;82=CycleUpSensitivityStages;84=ScrollModeSwitch;87=CycleUpScrollStages",
        "02B3|103=DKM_KB_LEFTKNOB;82=DIAL_CLICK",
        "00B9|82=CycleUpSensitivityStages;89=HyperShift",
        "025E|80=MEDIA_VOLUME_DOWN;81=MEDIA_VOLUME_UP;82=MEDIA_MUTE;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "02A7|100=LEFT_BUTTON_02;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "00A7,00A8|2=Key1;3=Key2;32=SensitivityStageUp;33=SensitivityStageDown;4=Key3;5=Key4;6=Key5;7=Key6;8=Key7;80=CycleUpProfile;82=CycleUpSensitivityStages;87=CycleUpScrollStages",
        "02D7|246=BUTTON_D2;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "02F4|82=DIAL_CLICK",
        "028D|100=LEFT_BUTTON_02;101=LEFT_BUTTON_03;32=BUTTON_M_01;33=BUTTON_M_02;34=BUTTON_M_03;35=BUTTON_M_04;36=BUTTON_M_05;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY;96=DKM_KB_LEFTKNOB;99=LEFT_BUTTON_01",
        "00B3|210=Key9;32=SensitivityStageUp;33=SensitivityStageDown;80=CycleUpProfile;82=CycleUpSensitivityStages;84=ScrollModeSwitch;89=Key8",
        "0062|32=CycleUpSensitivityStages",
        "02F0|246=DKM_KB_XBOX;82=DIAL_CLICK;83=MEDIA_NEXT;84=MEDIA_PREV;85=MEDIA_PAUSE_PLAY",
        "0F59,0F5A|92=ChromaButton",
        "02C6|3=Game Mode;10=HyperShift;11=HyperShift;210=AI Launcher;211=Performance;212=Mic Mute");

    internal static string Describe(ushort productId, int keyCode)
    {
        // The thumb trigger is still a HyperShift modifier in the input stream.
        if (keyCode == 89 && HasThumbTrigger(productId)) return "Multi-function Trigger";

        if (TryGetMapping(productId, out var mapping) &&
            mapping.TryGetValue(keyCode, out var label))
        {
            return Friendly(label);
        }

        return $"Razer key {keyCode}";
    }

    internal static bool IsPrivate(ushort productId, int keyCode) =>
        TryGetMapping(productId, out var mapping) && mapping.ContainsKey(keyCode);

    internal static bool IsProfileSwitch(ushort productId, int keyCode) =>
        TryGetMapping(productId, out var mapping) &&
        mapping.TryGetValue(keyCode, out var label) && label == "CycleUpProfile";

    private static bool HasThumbTrigger(ushort productId) =>
        RazerSpecialKeyMap.CatalogProductId(productId) is 0x00B9 or 0x00E2 or 0x00EB;

    internal static bool SupportsThirdSideButton(ushort productId) =>
        HasThumbTrigger(productId) || RazerSpecialKeyMap.CatalogProductId(productId) == 0x00D3;

    internal static bool HasHyperShiftKey(ushort productId) =>
        TryGetMapping(productId, out var mapping) &&
        mapping.Values.Any(label => label == "HyperShift");

    // Naga's private key names do not establish a per-device layer bridge. A
    // global shift flag would also shift unrelated keyboards and mice.
    internal static bool CanObserveHyperShift(ushort productId) =>
        RazerProductAliases.Canonical(productId) != 0x00E7 && HasHyperShiftKey(productId);

    internal static bool IsHyperShift(ushort productId, int keyCode) =>
        TryGetMapping(productId, out var mapping) &&
        mapping.TryGetValue(keyCode, out var label) &&
        label == "HyperShift";

    // Wireless receivers report their own PID; the wired identity owns the layout.
    private static bool TryGetMapping(ushort productId, out IReadOnlyDictionary<int, string> mapping) =>
        Mappings.TryGetValue(RazerProductAliases.Canonical(productId), out mapping!) ||
        RazerSpecialKeyMap.TryGetLabels(productId, out mapping!);

    private static string Friendly(string label) => label switch
    {
        "SensitivityStageUp" => "DPI +",
        "SensitivityStageDown" => "DPI -",
        "SensitivityClutch" => "DPI Clutch",
        "CycleUpSensitivityStages" => "Next DPI Stage",
        "CycleUpScrollStages" => "Next Scroll Mode",
        "CycleUpProfile" => "Next Profile",
        "ScrollModeSwitch" => "Scroll Mode",
        "DIAL_CLICK" => "Dial Click",
        "MEDIA_VOLUME_DOWN" => "Volume -",
        "MEDIA_VOLUME_UP" => "Volume +",
        "MEDIA_MUTE" => "Mute",
        "MEDIA_NEXT" => "Next Track",
        "MEDIA_PREV" => "Previous Track",
        "MEDIA_PAUSE_PLAY" => "Play/Pause",
        "AI_Launcher" => "AI Launcher",
        "Razer Hypershift" => "HyperShift",
        "ScrollLeft" => "Scroll left",
        "ScrollRight" => "Scroll right",
        "LEFT_BUTTON_01" => "Side Key 1",
        "LEFT_BUTTON_02" => "Side Key 2",
        "LEFT_BUTTON_03" => "Side Key 3",
        "ChromaButton" => "Chroma Button",
        _ => label.Replace('_', ' '),
    };

    private static Dictionary<ushort, IReadOnlyDictionary<int, string>> Build(params string[] groups)
    {
        var result = new Dictionary<ushort, IReadOnlyDictionary<int, string>>();
        foreach (var group in groups)
        {
            var parts = group.Split('|', 2);
            var mapping = parts[1]
                .Split(';')
                .Select(pair => pair.Split('=', 2))
                .ToDictionary(
                    pair => int.Parse(pair[0], System.Globalization.CultureInfo.InvariantCulture),
                    pair => pair[1]);
            foreach (var pid in parts[0].Split(','))
            {
                result[Convert.ToUInt16(pid, 16)] = mapping;
            }
        }

        // Handwritten entries include keyboard and legacy keys absent from the
        // bundles, but must not hide newly extracted mouse keys on the same PID.
        foreach (var productId in result.Keys.ToArray())
        {
            if (!RazerSpecialKeyMap.TryGetLabels(productId, out var labels)) continue;
            var combined = new Dictionary<int, string>(result[productId]);
            foreach (var (code, label) in labels) combined.TryAdd(code, label);
            result[productId] = combined;
        }
        return result;
    }
}
