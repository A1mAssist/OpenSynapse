namespace OpenSynapse.Core.DevicePacks;

// A resource name can come only from the host catalog. Inline definitions contain data, never paths.
internal readonly record struct HidReportTemplate(string Kind, PackJson Data, PackJson Parameters,
    string? Layout = null, string? VersionField = null)
{
    private static readonly Lazy<PackJson?> Templates = new(() => TrustedHidData.TryLoad("offline-templates"));

    internal static HidReportTemplate Resolve(PackJson spec, string id, int major, bool keyboard)
    {
        var declared = spec.Has("schema");
        var name = id;
        var parameters = spec;
        if (declared)
        {
            var inline = spec.Has("definition");
            spec.Object("schema", "id", "major", inline ? "definition" : "template", "parameters");
            parameters = inline && !spec.Has("parameters") ? PackJson.Read("parameters", "{}"u8.ToArray()) : spec["parameters"];
            if (parameters.Element.ValueKind != System.Text.Json.JsonValueKind.Object) throw parameters.Error("object-required");
            if (parameters.Has("id") || parameters.Has("major")) throw parameters.Error("unknown-field");
            if (inline)
            {
                var definition = spec["definition"];
                if (keyboard) definition.Object("keyboard");
                else definition.Object("snapshot", "indexed", "paged", "linked", "feature");
                if (definition.Element.EnumerateObject().Count() != 1) throw definition.Error("one-layout-required");
                var kind = definition.Element.EnumerateObject().Single().Name;
                return new(kind, definition[kind], parameters);
            }
            name = spec["template"].Identifier();
        }
        var category = keyboard ? "keyboard" : "mouse";
        if (Templates.Value is not { } templates || !templates.Has(name) || !templates[name].Has(category))
        {
            if (declared) throw spec["template"].Error("unsupported-template");
            if (keyboard) throw spec.Error("unsupported-keyboard");
            return new("legacy-battery", default, parameters);
        }
        if (major != 1) throw spec["major"].Error("unsupported-version");
        var entry = templates[name].Object("mouse", "keyboard", "layout", "source", "versionField");
        var data = TrustedHidData.Load(entry["source"].Identifier());
        return new(entry[category].Identifier(), data, parameters, entry.Has("layout") ? entry["layout"].Identifier() : name,
            entry.Has("versionField") ? entry["versionField"].Text() : null);
    }

    internal bool EncodesDpi => Kind is "indexed" or "feature";

    internal DeclarativeHidProtocol Compile(PackJson caps, PackCapabilities declarations)
    {
        if (Kind == "snapshot")
        {
            Parameters.Object();
            return HidFeatureSnapshot.Compile(Data, declarations);
        }
        return Kind switch
        {
            "feature" => new HidFeatureOperations(Data).Compile(Parameters, declarations),
            "keyboard" => HidKeyboardOperations.Compile(Data, Parameters, caps),
            "power" => HidBatteryFields.Compile(Parameters, Data[Layout!], caps),
            "linked" => HidLinkedFields.Compile(Layout is null ? Data : Data[Layout], Parameters, declarations),
            "paged" => HidStagePages.Compile(Data, Parameters, declarations, Layout),
            "indexed" => HidIndexedOperations.Compile(Data, Parameters, declarations),
            "legacy-battery" => new(HidBatteryFields.Parse(Parameters, declarations).Read),
            _ => throw Parameters.Error("unsupported-template"),
        };
    }
}
