using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Windows.Lifecycle;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

internal enum ComponentKind { Filters, BladeFilter, Chroma, Thx, Seiren, Xtu, PawnIo, Amd, Color, Argb }
internal enum ComponentStatus { Installed, Missing, Repair, Restart, Unavailable, Failed }
internal sealed record ComponentResult(ComponentStatus Status, string? Detail = null);
internal sealed record ComponentOption(ComponentKind Kind, string Device, ComponentStatus Status,
    Func<CancellationToken, Task<ComponentResult>>? Install = null, DownloadProgressState? Progress = null,
    Uri? Manual = null, string? Detail = null)
{
    public string Title => Kind switch
    {
        ComponentKind.Filters => AppStrings.Text("RazerDriverTitle"),
        ComponentKind.Argb => AppStrings.Text("RazerArgbDriverTitle"),
        ComponentKind.BladeFilter => AppStrings.Text("ComponentFn"),
        ComponentKind.Chroma => AppStrings.Text("ChromaOfficialDllTitle"),
        ComponentKind.Thx => AppStrings.Text("RazerHeadsetThxTitle"),
        ComponentKind.Seiren => AppStrings.Text("SeirenMiniSetupTitle"),
        ComponentKind.Xtu => "Razer XTU",
        ComponentKind.PawnIo => "PawnIO",
        ComponentKind.Amd => "Razer AMD OverClock",
        ComponentKind.Color => AppStrings.Text("BladeColorSettings/Header"),
        _ => throw new ArgumentOutOfRangeException(),
    };
    public string Purpose => AppStrings.Text(Kind == ComponentKind.Argb ? "RazerArgbDriverDescription" : "ComponentUse" + Kind);
    public string StatusText => AppStrings.Text("ComponentState" + Status);
    public Visibility SelectionVisibility => Install is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LinkVisibility => Manual is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility DetailVisibility => string.IsNullOrWhiteSpace(Detail) ? Visibility.Collapsed : Visibility.Visible;
    public string DeviceLabel => Device.Length == 0 ? "" : "   ·   " + Device;
    public string StateGlyph => Install is not null ? "" : Manual is not null ? "\uE896" : Status switch
    {
        ComponentStatus.Installed => "\uE73E",
        ComponentStatus.Restart => "\uE777",
        _ => "\uE946",
    };
    public Brush StateBrush => (Brush)Application.Current.Resources[Status switch
    {
        ComponentStatus.Installed => "OnlineBrush",
        ComponentStatus.Restart or ComponentStatus.Repair => "WarningBrush",
        ComponentStatus.Failed => "DangerBrush",
        _ => "MutedBrush",
    }];
    public bool Selected { get; set; }
}

internal static partial class DeviceComponents
{
    internal static async Task<IReadOnlyList<ComponentOption>> ScanAsync(MainViewModel model, CancellationToken token,
        IReadOnlySet<ushort>? added = null)
    {
#if OPENSYNAPSE_PRIVATE_QA
        if (QaOptions is not null) return QaOptions;
#endif
        var items = new List<ComponentOption>();
        await CollectAsync(ComponentKind.Filters, () => model.RazerDrivers.ScanFiltersAsync(token, added));
        await CollectAsync(ComponentKind.Argb, () => ScanArgbAsync(model, token, added));
        if (added is null) await CollectAsync(ComponentKind.BladeFilter, () => ScanBladeAsync(model, token));
        await CollectAsync(ComponentKind.Thx, () => ScanAudioAsync(model, token, added));
        if (added is null && Application.Current is App app && app.CanUseChromaDll(model))
        {
            items.Add(await CheckOptionAsync(ComponentKind.Chroma, "RzChromaSDK64.dll", () => app.CanUseChromaDll(model),
                _ => Task.FromResult(new ComponentResult(ChromaBrokerLauncher.IsOfficialDllInstalled
                    ? ComponentStatus.Installed : ComponentStatus.Missing)), (_, ct) => InstallChromaAsync(ct), token));
        }
        return items.OrderBy(item => item.Install is not null ? 0 : item.Manual is not null ? 1 : 2).ToArray();

        async Task CollectAsync(ComponentKind kind, Func<Task<IReadOnlyList<ComponentOption>>> scan)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                items.AddRange(await scan());
            }
            catch (Exception error) when (!token.IsCancellationRequested && (ComponentError(error) || error is OperationCanceledException))
            {
                LocalDiagnosticLog.Default.TryWrite("components", $"{kind} check failed: {error.Message}");
                items.Add(new(kind, "", ComponentStatus.Unavailable));
            }
        }
    }

    // The Lighting settings card and the picker share the same download destination.
    private static Task<ComponentResult>? _chromaInstall;
    internal static Task<ComponentResult> InstallChromaAsync(CancellationToken token) =>
        _chromaInstall is { IsCompleted: false } current ? current : _chromaInstall = InstallChromaCoreAsync(token);

    private static async Task<ComponentResult> InstallChromaCoreAsync(CancellationToken token)
    {
        if (ChromaBrokerLauncher.IsOfficialDllInstalled) return new(ComponentStatus.Installed);
        var outcome = await OpenSynapseServiceClient.TryInstallChromaDllAsync(token) switch
        {
            true => ChromaOfficialDllInstallOutcome.Installed,
            false => ChromaOfficialDllInstallOutcome.WriteFailed,
            null => await ChromaOfficialDllInstaller.InstallAsync(token),
        };
        if (outcome == ChromaOfficialDllInstallOutcome.Installed && ChromaBrokerLauncher.IsOfficialDllInstalled)
            return new(ComponentStatus.Installed, AppStrings.Text("ChromaOfficialDllInstalledRestart"));

        return new(ComponentStatus.Failed, AppStrings.Text(outcome switch
        {
            ChromaOfficialDllInstallOutcome.Cancelled => "ChromaOfficialDllCancelled",
            ChromaOfficialDllInstallOutcome.DownloadFailed => "ChromaOfficialDllDownloadFailed",
            ChromaOfficialDllInstallOutcome.VerificationFailed => "ChromaOfficialDllVerificationFailed",
            _ => "ChromaOfficialDllFailed",
        }));
    }
}
