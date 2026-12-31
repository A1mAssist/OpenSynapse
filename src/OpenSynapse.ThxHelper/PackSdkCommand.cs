using System.ComponentModel;
using System.Text.Json;
using OpenSynapse.Windows.DevicePacks;

internal static partial class PackSdkCommand
{
    internal static int? TryRun(string[] args)
    {
        if (args is [PackSdkClient.WorkerSwitch, ..])
            return args.Length == 2 && nint.TryParse(args[1], out var section) && section > 0
                ? PackSdkClient.RunWorker(section) : 64;
        if (!args.Any(arg => arg.StartsWith("--device-pack-", StringComparison.Ordinal)
#if OPENSYNAPSE_PRIVATE_QA
            || arg == SdkCheckSwitch
#endif
            ))
            return null;
        if (args.Length != 1) return 64;
        try
        {
#if OPENSYNAPSE_PRIVATE_QA
            if (args[0] == SdkCheckSwitch) return RunSdkCheck();
#endif
            if (!Console.IsInputRedirected || PackSdkClient.Find(args[0]) is not { } codec) return 64;
            var bytes = new byte[codec.MaxReportLength + 1];
            var length = Console.OpenStandardInput().ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            var sample = codec.DecodeAsync(bytes.AsMemory(0, length)).GetAwaiter().GetResult();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                hz = sample.PollingRate,
                active = sample.Stages?.ActiveStage,
                stages = sample.Stages?.Stages.Select(row => new[] { row.X, row.Y }),
            }));
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException or
            UnauthorizedAccessException or Win32Exception or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Console.Error.WriteLine(error.Message.StartsWith("sdk.", StringComparison.Ordinal)
                ? error.Message : $"sdk.failure:{error.HResult:X8}");
            return 1;
        }
    }
}
