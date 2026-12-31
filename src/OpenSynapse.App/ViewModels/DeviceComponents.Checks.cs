namespace OpenSynapse.App.ViewModels;

internal static partial class DeviceComponents
{
    private delegate void ReportDownload(long received, long total, double speed, bool installing = false);

    private static async Task<ComponentOption> CheckOptionAsync(ComponentKind kind, string device,
        Func<bool> connected, Func<CancellationToken, Task<ComponentResult>> check,
        Func<ReportDownload, CancellationToken, Task<ComponentResult>> install,
        CancellationToken token, DownloadProgressState? download = null)
    {
        async Task<ComponentResult> InspectAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!connected()) return new(ComponentStatus.Unavailable, AppStrings.Text("ComponentsChanged"));
            try
            {
                var result = await check(ct);
                ct.ThrowIfCancellationRequested();
                return connected() ? result : new(ComponentStatus.Unavailable, AppStrings.Text("ComponentsChanged"));
            }
            catch (Exception e) when (ComponentError(e))
            {
                Core.Diagnostics.LocalDiagnosticLog.Default.TryWrite("components", $"{kind} check failed: {e.Message}");
                return new(ComponentStatus.Unavailable);
            }
        }

        var current = await InspectAsync(token);
        if (current.Status is not (ComponentStatus.Missing or ComponentStatus.Repair))
            return new(kind, device, current.Status, Detail: current.Detail);

        var state = download ?? new DownloadProgressState();
        return new(kind, device, current.Status, InstallAsync, state, Detail: current.Detail);

        async Task<ComponentResult> InstallAsync(CancellationToken ct)
        {
            // Another device in the same batch may already have installed the shared service or DLL.
            var before = await InspectAsync(ct);
            if (before.Status is not (ComponentStatus.Missing or ComponentStatus.Repair)) return before;
            var done = false;
            var wasInstalling = false;
            void Report(long received, long total, double speed, bool installing)
            {
                if (done) return;
                if (wasInstalling && !installing) state.Reset(); // A service package can be followed by its native DLL.
                wasInstalling = installing;
                if (installing) state.ShowInstalling();
                else state.Report(received, total, speed);
            }
            try
            {
                if (download is null) state.Report(0, 0, 0);
                var result = await install(Report, ct);
                ct.ThrowIfCancellationRequested();
                if (result.Status != ComponentStatus.Installed) return result;
                var verified = await InspectAsync(ct);
                return verified.Status switch
                {
                    ComponentStatus.Installed => result with { Detail = result.Detail ?? verified.Detail },
                    ComponentStatus.Missing or ComponentStatus.Repair => new(ComponentStatus.Failed, verified.Detail),
                    _ => verified,
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) when (ComponentError(e) || e is HttpRequestException or OperationCanceledException)
            {
                return new(ComponentStatus.Failed, kind switch
                {
                    ComponentKind.Thx => AppStrings.Text("RazerHeadsetThxDownloadFailed"),
                    ComponentKind.Seiren => AppStrings.Text("SeirenMiniInstallFailed"),
                    ComponentKind.Color => AppStrings.FormatText("BladeColorFailed", e.Message),
                    _ when e is OperationCanceledException => AppStrings.Text("RazerDriverInstallTimeout"),
                    _ => AppStrings.FormatText("RazerDriverInstallFailed", e.Message),
                });
            }
            finally
            {
                done = true;
                if (download is null) state.Reset();
            }
        }
    }

    private static bool ComponentError(Exception e) => RuntimeErrors.IsExpected(e) ||
        e is InvalidDataException or System.Security.SecurityException or System.Security.Cryptography.CryptographicException
            or System.Runtime.InteropServices.COMException or System.Text.Json.JsonException;
}
