using System.ComponentModel;
using System.Text.Json;
using OpenSynapse.Windows.DevicePacks;

internal static class PackSdkCommand
{
    internal static int? TryRun(string[] args)
    {
        if (args is [PackSdkClient.WorkerSwitch, ..])
            return args.Length == 2 && nint.TryParse(args[1], out var section) && section > 0
                ? PackSdkClient.RunWorker(section) : 64;
        if (!args.Any(arg => arg.StartsWith("--device-pack-", StringComparison.Ordinal) || arg == "--qa-device-pack-sdk"))
            return null;
        if (args.Length != 1) return 64;
        try
        {
            if (args[0] == "--qa-device-pack-sdk")
            {
#if DEBUG
                byte[] data = new byte[131];
                new byte[] { 4, 17, 0, 0, 0, 0, 0, 0, 0, 6, 3, 0x36, 0xC0, 3, 7, 11, 11, 31, 63 }.CopyTo(data, 0);
                if (PackSdkClient.RunWorker(0) != 67) throw new InvalidOperationException("regular token accepted");
                if (PackSdkClient.Find("--device-pack-model-d") is not { } test) return 64;
                test.VerifyIsolation(data);
                var result = test.DecodeAsync(data).GetAwaiter().GetResult();
                if (result.PollingRate != 500 || result.Stages is not { ActiveStage: 3, Stages.Length: 6 } table ||
                    table.Stages[5].X != 6400) throw new InvalidOperationException("bad state after worker termination");
                Console.WriteLine("PASS device pack SDK; low AppContainer, zero capabilities, single process/256 MiB, version/command/length/report rejected, native termination, empty output, timeout, recovery: stage 3/6, 500 Hz");
                return 0;
#else
                return 64;
#endif
            }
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
