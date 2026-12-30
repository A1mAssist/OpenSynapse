namespace OpenSynapse.Core.DevicePacks;

// The existing hardware admission binds to this embedded data, never to an imported archive.
internal static class ModelDReports
{
    private static readonly PackJson Definition = TrustedHidData.Load("model-d").Object("firmware", "profile", "config");
    internal static HidReportExchange Firmware { get; } = Report("firmware");
    internal static HidReportExchange Profile { get; } = Report("profile");
    internal static HidReportExchange Config { get; } = Report("config");
    internal static HidByteLookup Polling { get; } = HidByteLookup.Parse(Definition["config"]["polling"], Config.Length, 1, 8000);
    internal static HidSparseDpiTable Stages { get; } = HidSparseDpiTable.Parse(Definition["config"]["stages"], Config.Length);

    private static HidReportExchange Report(string name)
    {
        var operation = name == "config" ? Definition[name].Object("request", "response", "polling", "stages")
            : Definition[name].Object("request", "response");
        var response = operation["response"].Object("length", "paddedLength", "equals");
        return HidReportExchange.Parse(operation["request"], response, [], trustedFeature: true);
    }

    internal static void Validate(HidReportExchange report, ReadOnlySpan<byte> data, string operation)
    {
        try { report.Validate(data); }
        catch (InvalidDataException error)
        {
            var kind = error.Message switch
            {
                "response.length" => "length",
                "response.equals[0]" or "response.equals[1]" => "header",
                "response.equals[3]" when operation == "config" => "header",
                _ => operation == "firmware" ? "version" : operation == "profile" ? "slot" : "sensor",
            };
            throw new InvalidDataException($"{operation}.{kind}", error);
        }
    }
}
