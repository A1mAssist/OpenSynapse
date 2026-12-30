namespace OpenSynapse.Core.DevicePacks;

// An offline template selects a bounded report grammar, never a native transport or a resource path.
internal readonly record struct HidReportTemplate(string Name, string Kind, string? Layout, PackJson Parameters)
{
    private static readonly PackJson Templates = TrustedHidData.Load("offline-templates");

    internal static HidReportTemplate Resolve(PackJson spec, string id, int major, bool keyboard)
    {
        var declared = spec.Has("schema");
        var name = id;
        var parameters = spec;
        if (declared)
        {
            spec.Object("schema", "id", "major", "template", "parameters");
            name = spec["template"].Identifier();
            parameters = spec["parameters"];
            if (parameters.Element.ValueKind != System.Text.Json.JsonValueKind.Object) throw parameters.Error("object-required");
            if (parameters.Has("id") || parameters.Has("major")) throw parameters.Error("unknown-field");
        }
        var category = keyboard ? "keyboard" : "mouse";
        if (!Templates.Has(name) || !Templates[name].Has(category))
        {
            if (declared) throw spec["template"].Error("unsupported-template");
            if (keyboard) throw spec.Error("unsupported-keyboard");
            // Before templates, arbitrary mouse IDs could only describe a fully constrained battery reply.
            return new(name, "legacy-battery", null, parameters);
        }
        if (major != 1) throw spec["major"].Error("unsupported-version");
        var entry = Templates[name].Object("mouse", "keyboard", "layout");
        return new(name, entry[category].Identifier(), entry.Has("layout") ? entry["layout"].Identifier() : null, parameters);
    }

    internal bool EncodesDpi => Kind == "indexed";

    internal IOfflineKeyboardProtocol Keyboard(PackJson caps) => Kind switch
    {
        "profile" => AsusKeyboardProtocol.Parse(Parameters, caps),
        "key-grid" => ViaKeyboardProtocol.Parse(Parameters, caps),
        "power" => ReceiverPowerProtocol.Parse(Parameters, Name, caps),
        _ => throw Parameters.Error("unsupported-keyboard"),
    };

    internal IOfflineMouseProtocol Mouse(PackJson caps, PackCapabilities declarations) => Kind switch
    {
        "power" => ReceiverPowerProtocol.Parse(Parameters, Name, caps),
        "linked" => MchoseMouseProtocol.Parse(Parameters, declarations, Layout!),
        "paged" => AsusRogProtocol.Parse(Parameters, Name, declarations),
        "indexed" => LogitechHidPlusProtocol.Parse(Parameters, declarations),
        "legacy-battery" => OfflineBatteryProtocol.Parse(Parameters, declarations),
        _ => throw Parameters.Error("unsupported-mouse"),
    };
}
