using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using OpenSynapse.Core.Displays;

namespace OpenSynapse.Windows.Displays;

public static class BladeDisplayColorHelper
{
    private const string ColorCommand = "--blade-display-color";
    private const string RestoreCommand = "--restore-blade-calibration";
    private const string ResultPrefix = "OpenSynapseColor=";

    public static int? TryRun(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return null;
        if (args[0] == RestoreCommand)
        {
            if (args.Count != 2) return 1;
            try
            {
                var display = new WindowsDisplayColorProfiles(new WindowsInternalDisplayController());
                display.RequireCurrent(args[1]);
                BladeFactoryCalibration.Restore(BladeFactoryCalibration.ReadFirmware(), BladeFactoryCalibration.DirectoryPath,
                    () => display.RequireCurrent(args[1]));
                return 0;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                return 1;
            }
        }
        if (args[0] != ColorCommand) return null;
        if (args.Count != 3 || (args[1] != "read" &&
            (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var mode) || mode < 0))) return 1;
        PortraitColorResult result;
        try
        {
            var display = new WindowsDisplayColorProfiles(new WindowsInternalDisplayController());
            display.RequireCurrent(args[2]);
            if (display.IsHdrEnabled(args[2]))
                throw new InvalidOperationException("Turn off HDR in Windows before loading SDR factory color modes.");
            var library = BladeColorComponent.FindLibrary()
                ?? throw new FileNotFoundException("The Portrait color engine is not installed.");
            var restore = display.CaptureRollback(args[2]);
            var applied = false;
            try
            {
                using (var portrait = new PortraitDisplayColor(library))
                {
                    // Start can select an ICC while generating profiles. Restore before querying/applying.
                    restore();
                    result = args[1] == "read" ? portrait.Read() : portrait.Apply(
                        int.Parse(args[1], CultureInfo.InvariantCulture),
                        () => display.RequireCurrent(args[2]),
                        profile => display.Apply(args[2], "icc:" + profile.FileName));
                }
                display.RequireCurrent(args[2]);
                applied = args[1] != "read" && result.State == BladeDisplayColorState.Ready;
            }
            finally
            {
                if (!applied) restore();
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            result = new(BladeDisplayColorState.Failed, [], Error: exception.Message);
        }
        Console.WriteLine(ResultPrefix + JsonSerializer.Serialize(result));
        return 0;
    }

    internal static async Task<PortraitColorResult> RunAsync(string displayKey, int? mode, CancellationToken cancellationToken)
    {
        var start = StartInfo();
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.ArgumentList.Add(ColorCommand);
        start.ArgumentList.Add(mode?.ToString(CultureInfo.InvariantCulture) ?? "read");
        start.ArgumentList.Add(displayKey);
        using var process = Process.Start(start) ?? throw new IOException("The color helper could not be started.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var text = await output.ConfigureAwait(false);
            _ = await errors.ConfigureAwait(false);
            var line = text.Split('\n').LastOrDefault(value => value.StartsWith(ResultPrefix, StringComparison.Ordinal));
            if (process.ExitCode != 0 || line is null || line.Length > 65536)
                throw new IOException($"The color helper failed (exit={process.ExitCode}).");
            return JsonSerializer.Deserialize<PortraitColorResult>(line[ResultPrefix.Length..])
                ?? throw new IOException("The color helper returned no result.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The Portrait color engine timed out. Other display controls are still available.");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            await Task.WhenAll(output, errors).ConfigureAwait(false);
        }
    }

    internal static async Task RestoreAsync(string displayKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var display = new WindowsDisplayColorProfiles(new WindowsInternalDisplayController());
        display.RequireCurrent(displayKey);
        var files = BladeFactoryCalibration.ReadFirmware();
        var expected = files.ToDictionary(pair => pair.Key, pair =>
            File.Exists(Path.Combine(BladeFactoryCalibration.DirectoryPath, pair.Key))
                ? File.ReadAllBytes(Path.Combine(BladeFactoryCalibration.DirectoryPath, pair.Key)) : pair.Value);
        var start = StartInfo();
        start.UseShellExecute = true;
        start.Verb = "runas";
        start.ArgumentList.Add(RestoreCommand);
        start.ArgumentList.Add(displayKey);
        try
        {
            using var process = Process.Start(start) ?? throw new IOException("The calibration helper could not be started.");
            // Once dispatched, wait for the file transaction even if the page closes.
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("Factory calibration could not be restored; existing files were preserved.");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Calibration restoration was cancelled.", exception, cancellationToken);
        }
        display.RequireCurrent(displayKey);
        foreach (var (name, data) in expected)
        {
            if (!File.ReadAllBytes(Path.Combine(BladeFactoryCalibration.DirectoryPath, name)).AsSpan().SequenceEqual(data))
                throw new IOException("Factory calibration restoration could not be verified.");
        }
        var missing = BladeFactoryCalibration.MissingFiles(BladeFactoryCalibration.DirectoryPath);
        if (missing.Length != 0) throw new IOException("Factory calibration is incomplete: " + string.Join(", ", missing));
    }

    private static ProcessStartInfo StartInfo()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "OpenSynapse.App.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("The OpenSynapse color helper is unavailable.");
        return new ProcessStartInfo(executable)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
    }

    internal static bool IsExpected(Exception exception) => exception is IOException or Win32Exception or
        UnauthorizedAccessException or InvalidOperationException or NotSupportedException or
        System.Security.Cryptography.CryptographicException or DllNotFoundException or
        EntryPointNotFoundException or BadImageFormatException or JsonException or FormatException or OverflowException or
        HttpRequestException or System.Security.SecurityException;
}
