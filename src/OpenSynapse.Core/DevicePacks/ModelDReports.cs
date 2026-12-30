namespace OpenSynapse.Core.DevicePacks;

// The existing hardware admission binds to this embedded data, never to an imported archive.
internal static class ModelDReports
{
    private static readonly PackJson Definition = TrustedHidData.Load("model-d").Object("firmware", "profile", "config");
    internal static HidReportExchange Firmware { get; } = Report("firmware");
    internal static HidReportExchange Profile { get; } = Report("profile");
    internal static HidReportExchange Config { get; } = Report("config");
    internal static HidReportSequence Identify { get; } = HidReportSequence.Single(Firmware);
    internal static HidReportSequence Snapshot { get; } = HidReportSequence.Join(
        HidReportSequence.Single(Profile), HidReportSequence.Single(Config));
    internal static HidByteLookup Polling { get; } = HidByteLookup.Parse(Definition["config"]["polling"], Config.Length, 1, 8000);
    internal static HidSparseDpiTable Stages { get; } = HidSparseDpiTable.Parse(Definition["config"]["stages"], Config.Length);

    private static HidReportExchange Report(string name)
    {
        var operation = name == "config" ? Definition[name].Object("request", "response", "polling", "stages")
            : Definition[name].Object("request", "response");
        var response = operation["response"].Object("length", "paddedLength", "equals");
        return HidReportExchange.Parse(operation["request"], response, [], trustedFeature: true,
            validationError: reason => name + "." + (reason switch
            {
                "response.length" => "length",
                "response.equals[0]" or "response.equals[1]" => "header",
                "response.equals[3]" when name == "config" => "header",
                _ => name == "firmware" ? "version" : name == "profile" ? "slot" : "sensor",
            }));
    }
}
