using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerPeripheralFirmwareCheck(
    ushort ProductId,
    string? Name,
    string? CurrentVersion,
    string LatestVersion,
    int? Comparison,
    string? DownloadUrl,
    string? GuideUrl,
    string? FileSize,
    string? ReleaseDate,
    IReadOnlyList<string> ReleaseNotes)
{
    public bool HasUpdate => Comparison > 0;

    public string? TargetUrl => RazerPeripheralFirmwareClient.IsUpdaterUrl(DownloadUrl) ? DownloadUrl : null;
    public IReadOnlyList<string> InstallationSteps { get; init; } = [];
    public IReadOnlyList<string> ConnectionRequirements { get; init; } = [];
    public IReadOnlyList<RazerPeripheralFirmwareComponent> Components { get; init; } = [];
    public string? SourceUrl { get; init; }
    public DateTimeOffset? CheckedAt { get; init; }
    public string? MetadataError { get; init; }
    public bool CanCompareDeviceVersion { get; init; } = true;
}

public sealed record RazerPeripheralFirmwareComponent(string Name, string Version);

public sealed record RazerPeripheralFirmwareQuery(
    RazerPeripheralFirmwareCheck? Check, bool IsCached = false, string? Error = null);

public sealed record RazerFirmwareDownloadResult(
    bool Success, string? Path = null,
    RazerFirmwareInstallFailure Failure = RazerFirmwareInstallFailure.None,
    string? Error = null, string? SourceUrl = null, long? FileSize = null);

public enum RazerFirmwareInstallFailure
{
    None,
    DownloadFailed,
    InvalidPackage,
    Cancelled,
    LaunchFailed,
}

public sealed record RazerFirmwareInstallResult(
    bool Success,
    RazerFirmwareInstallFailure Failure = RazerFirmwareInstallFailure.None,
    string? Error = null);

/// <summary>
/// Reads Synapse's product manifest, Windows SDK release notes, the web release
/// directory and exact-model support articles. Only official external updaters run.
/// </summary>
public static partial class RazerPeripheralFirmwareClient
{
    private const string ManifestRoot = "https://fwsdk.razersynapse.com/FW-releases/";

    internal const long MaxUpdaterBytes = 512L * 1024 * 1024;

    // Public search widget credentials published by mysupport.razer.com.
    private const string SupportSearchEndpoint =
        "https://W236KITOIH-dsn.algolia.net/1/indexes/razerCSAlgoliaSupportIndex/query" +
        "?x-algolia-application-id=W236KITOIH&x-algolia-api-key=308a94f97f8f983711edc77ac7da1373";

    private static readonly Regex FirmwareVersionPattern = new(
        @"(?:(?<component>Mouse|Dongle|Receiver|Keyboard|Headset)\s+)?(?:Firmware(?:\s+(?:updater|update|version))?|FW)\s+v?(?<version>[0-9]+(?:\.[0-9]+)+)(?:_r[0-9]+)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DownloadLinkPattern = new(
        """https://(?:rzr\.to/[A-Za-z0-9]+|(?:dl\.razerzone\.com|cdn\.razersynapse\.com)/[^\s"'<>]+\.exe(?:\?[^\s"'<>]*)?)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private static readonly HttpClient DownloadClient = new()
    {
        Timeout = TimeSpan.FromMinutes(5),
    };

    internal static string FirmwareCacheDirectory => AppDataPaths.Combine("FirmwareCache");

    /// <summary>
    /// Razer's support search is the honest fallback when no automatic
    /// version metadata can be read: it never claims a version by itself.
    /// </summary>
    public static string SupportSearchUrl(string? deviceName)
    {
        var name = string.IsNullOrWhiteSpace(deviceName) ? null : SearchName(deviceName).Trim();
        return name is null
            ? "https://mysupport.razer.com/app/answers/list"
            : $"https://mysupport.razer.com/app/answers/list/kw/{Uri.EscapeDataString(name)}";
    }

    public static Task<RazerPeripheralFirmwareCheck?> CheckAsync(
        ushort productId,
        string? currentVersion,
        string? deviceName = null,
        CancellationToken cancellationToken = default)
        => CheckOnlineAsync(productId, currentVersion, deviceName, Client, cancellationToken);

    public static int? CompareVersions(string? currentVersion, string? targetVersion) =>
        RazerFirmwareUpdateClient.CompareVersions(currentVersion, targetVersion);

    public static int? CompareVersions(ushort productId, string? currentVersion, string? targetVersion)
    {
        // The 00:81 fallback omits the patch. A matching major/minor cannot establish
        // whether the mouse already has a release such as 1.10.01.
        if (RazerHidDeviceCatalog.UsesExtendedFirmwareVersion(FirmwareProductId(productId)) &&
            Version.TryParse(currentVersion, out var current) && current.Build < 0 &&
            Version.TryParse(targetVersion?.Trim().TrimStart('v', 'V'), out var target) && target.Build >= 0 &&
            current.Major == target.Major && current.Minor == target.Minor)
            return null;

        return CompareVersions(currentVersion, targetVersion);
    }

    /// <summary>
    /// Resolves the Razer short link, downloads the official updater, verifies
    /// its Authenticode signature and starts it elevated. Callers must have
    /// obtained explicit user confirmation and must warn that the device may
    /// disconnect while the updater runs.
    /// </summary>
    public static async Task<RazerFirmwareInstallResult> DownloadAndLaunchConfirmedAsync(
        string downloadUrl,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var download = await DownloadUpdaterAsync(downloadUrl, progress, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return download.Success && download.Path is { } path
            ? LaunchVerifiedUpdater(path)
            : new(false, download.Failure, download.Error);
    }

    public static Task<RazerFirmwareDownloadResult> DownloadUpdaterAsync(
        string downloadUrl, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        DownloadUpdaterCoreAsync(downloadUrl, DownloadClient, FirmwareCacheDirectory,
            path => RazerDriverInstaller.VerifyPackage(path), progress, cancellationToken);

    internal static async Task<RazerFirmwareDownloadResult> DownloadUpdaterCoreAsync(
        string downloadUrl, HttpClient client, string directory, Action<string> verifyPackage,
        IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!IsUpdaterUrl(downloadUrl) || !Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri))
        {
            return new(false, Failure: RazerFirmwareInstallFailure.DownloadFailed,
                Error: "The updater link is not an official HTTPS package URL.");
        }

        string? path = null;
        var verified = false;
        try
        {
            using var response = await client.GetAsync(
                uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null || finalUri.Scheme != Uri.UriSchemeHttps ||
                !finalUri.IsDefaultPort || finalUri.UserInfo.Length != 0 ||
                !IsAllowedInstallerHost(finalUri.Host) ||
                !finalUri.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return new(false, Failure: RazerFirmwareInstallFailure.DownloadFailed,
                    Error: "Razer returned an unexpected updater location.");
            }

            if (!IsUpdaterSizeAllowed(response.Content.Headers.ContentLength))
            {
                return new(false, Failure: RazerFirmwareInstallFailure.DownloadFailed,
                    Error: $"The updater is larger than the {MaxUpdaterBytes / (1024 * 1024)} MB limit.");
            }

            Directory.CreateDirectory(directory);
            PruneCache(directory);
            path = Path.Combine(directory, $"updater-{Guid.NewGuid():N}.exe");
            await DownloadAsync(response, path, progress, cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                verifyPackage(path);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return new(false, Failure: RazerFirmwareInstallFailure.InvalidPackage, Error: exception.Message);
            }

            var size = new FileInfo(path).Length;
            progress?.Report(100);
            cancellationToken.ThrowIfCancellationRequested();
            verified = true;
            return new(true, path, SourceUrl: finalUri.AbsoluteUri, FileSize: size);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(false, Failure: RazerFirmwareInstallFailure.DownloadFailed,
                Error: "The firmware download timed out.");
        }
        catch (HttpRequestException exception)
        {
            return new(false, Failure: RazerFirmwareInstallFailure.DownloadFailed, Error: exception.Message);
        }
        catch (IOException exception)
        {
            return new(false, Failure: RazerFirmwareInstallFailure.DownloadFailed, Error: exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            return new(false, Failure: RazerFirmwareInstallFailure.DownloadFailed, Error: exception.Message);
        }
        finally
        {
            if (!verified && path is not null) TryDelete(path);
        }
    }

    private static async Task DownloadAsync(
        HttpResponseMessage response,
        string path,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        var temporary = path + ".download";
        var length = response.Content.Headers.ContentLength;
        await using var source = await response.Content
            .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(
            temporary,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            81920,
            useAsync: true);

        var buffer = new byte[81920];
        try
        {
            long total = 0;
            var lastPercent = -1;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                total += read;
                if (total > MaxUpdaterBytes)
                {
                    throw new IOException(
                        $"The updater is larger than the {MaxUpdaterBytes / (1024 * 1024)} MB limit.");
                }

                if (length > 0)
                {
                    var percent = (int)Math.Min(99, total * 100 / length.Value);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(percent);
                    }
                }
            }

            await target.FlushAsync(cancellationToken).ConfigureAwait(false);
            target.Close();
            if (total == 0 || length is { } expected && total != expected)
                throw new IOException("The updater download length does not match the server response.");
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            target.Close();
            TryDelete(temporary);
            throw;
        }

    }

    public static RazerFirmwareInstallResult LaunchVerifiedUpdater(string path) =>
        LaunchVerifiedUpdaterCore(path, candidate => RazerDriverInstaller.VerifyPackage(candidate),
            startInfo =>
            {
                using var process = Process.Start(startInfo);
                return process is not null;
            });

    internal static RazerFirmwareInstallResult LaunchVerifiedUpdaterCore(
        string path, Action<string> verifyPackage, Func<ProcessStartInfo, bool> start)
    {
        try
        {
            // Re-verify at the elevation boundary: the cache directory is user-writable.
            verifyPackage(path);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            TryDelete(path);
            return new(false, RazerFirmwareInstallFailure.InvalidPackage, exception.Message);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = path,
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = true,
            Verb = "runas",
        };

        try
        {
            return !start(startInfo)
                ? new(false, RazerFirmwareInstallFailure.LaunchFailed, "The updater did not start.")
                : new(true);
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            return new(false, RazerFirmwareInstallFailure.Cancelled);
        }
        catch (Win32Exception exception)
        {
            return new(false, RazerFirmwareInstallFailure.LaunchFailed, exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return new(false, RazerFirmwareInstallFailure.LaunchFailed, exception.Message);
        }
    }

    internal static bool IsAllowedInstallerHost(string host) =>
        host.Equals("dl.razerzone.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("cdn.razersynapse.com", StringComparison.OrdinalIgnoreCase);

    internal static bool IsUpdaterSizeAllowed(long? contentLength) =>
        contentLength is not > MaxUpdaterBytes;

    private static void PruneCache(string directory)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.exe"))
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-30))
                {
                    TryDelete(file);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task<RazerPeripheralFirmwareCheck?> CheckSupportAsync(
        ushort productId,
        string? currentVersion,
        string deviceName,
        HttpClient client,
        CancellationToken cancellationToken)
    {
        var query = new JsonObject
        {
            ["query"] = $"{SearchName(deviceName)} Firmware Updater",
            ["hitsPerPage"] = 10,
        }.ToJsonString();
        using var request = new HttpRequestMessage(HttpMethod.Post, SupportSearchEndpoint)
        {
            Content = new StringContent(query, Encoding.UTF8, "application/json"),
        };
        request.Headers.Referrer = new Uri("https://mysupport.razer.com/");
        request.Headers.TryAddWithoutValidation("Origin", "https://mysupport.razer.com");

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        ValidateMetadataLocation(response, new Uri(SupportSearchEndpoint));
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var payload = ParseObject(
            await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return ParseSupport(payload, productId, currentVersion, deviceName);
    }

    internal static RazerPeripheralFirmwareCheck? ParseSupport(
        JsonObject? payload,
        ushort productId,
        string? currentVersion,
        string deviceName)
    {
        if (payload?["hits"] is not JsonArray hits)
        {
            return null;
        }

        var modelKey = ModelKey(deviceName);
        foreach (var hit in hits.OfType<JsonObject>())
        {
            var title = Text(hit["Title_en_us"]);
            var answer = Text(hit["Answer_en_us"]);
            if (title is null || answer is null || !TitleMatches(title, modelKey))
            {
                continue;
            }

            var rawAnswer = answer;
            answer = CleanHtml(answer);
            var versions = FirmwareVersionPattern.Matches(answer).Cast<Match>()
                .Where(match => NormalizeFirmwareVersion(match.Groups["version"].Value) is not null).ToArray();
            var receiver = deviceName.Contains("dongle", StringComparison.OrdinalIgnoreCase) ||
                deviceName.Contains("receiver", StringComparison.OrdinalIgnoreCase);
            var version = versions.FirstOrDefault(match =>
                receiver == IsReceiverComponent(match.Groups["component"].Value)) ?? versions.FirstOrDefault();
            var link = DownloadLinkPattern.Matches(WebUtility.HtmlDecode(rawAnswer)).Cast<Match>()
                .FirstOrDefault(match => IsUpdaterUrl(match.Value));
            if (version is null)
            {
                continue;
            }

            var latestVersion = version.Groups["version"].Value;
            var receiverVersion = IsReceiverComponent(version.Groups["component"].Value);
            var guide = Text(hit["URL_en_us"]);
            return new RazerPeripheralFirmwareCheck(
                productId,
                deviceName,
                currentVersion,
                latestVersion,
                receiver == receiverVersion ? CompareVersions(productId, currentVersion, latestVersion) : null,
                link?.Value,
                IsSupportUrl(guide) ? guide : null,
                null,
                null,
                ReleaseNotes(answer))
            {
                SourceUrl = IsSupportUrl(guide) ? guide : "https://mysupport.razer.com/",
                CanCompareDeviceVersion = receiver == receiverVersion,
                Components = versions.Select(match => new RazerPeripheralFirmwareComponent(
                    match.Groups["component"].Value is { Length: > 0 } name ? name : "Device",
                    match.Groups["version"].Value)).Distinct().ToArray(),
                InstallationSteps = ReadSection(answer, ["Installation Instructions", "Step-by-step Process"],
                    ["Is this answer helpful", "Email this page", "Print"]),
                ConnectionRequirements = ReadSection(answer, ["Connection requirements", "Requirements"],
                    ["Installation Instructions", "Step-by-step Process", "Release notes"]),
                ReleaseDate = Regex.Match(answer,
                    @"\b(?:January|February|March|April|May|June|July|August|September|October|November|December)\s+\d{1,2},\s+\d{4}\b",
                    RegexOptions.IgnoreCase).Value is { Length: > 0 } date ? date : null,
            };
        }

        return null;
    }

    internal static bool IsReceiverComponent(string name) =>
        name.Equals("Dongle", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Receiver", StringComparison.OrdinalIgnoreCase);

    private static bool TitleMatches(string title, string modelKey)
    {
        var suffix = title.IndexOf("Firmware Updater", StringComparison.OrdinalIgnoreCase);
        var device = suffix > 0 ? title[..suffix] : title;
        return ModelKey(device) == modelKey;
    }

    private static string ModelKey(string value)
    {
        var text = SearchName(value).ToLowerInvariant();
        text = text.Replace("razer", string.Empty, StringComparison.Ordinal);
        return new string(text.Where(char.IsLetterOrDigit).ToArray());
    }

    internal static string SearchName(string value)
    {
        var normalized = Regex.Replace(
            value,
            @"\s*\((?:wired|wireless|bluetooth|2\.4\s*ghz)\)\s*$",
            string.Empty,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Razer's support article calls the 02A7 TKL the "Huntsman V3 Pro Tenkeyless 8KHz".
        return normalized.Contains("Huntsman V3 Pro TKL", StringComparison.OrdinalIgnoreCase)
            ? Regex.Replace(normalized, @"\bTKL\b", "Tenkeyless 8KHz",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            : normalized;
    }

    private static IReadOnlyList<string> ReleaseNotes(string answer)
        => ReadSection(answer, ["Release notes"],
            ["Follow the detailed instructions", "Connection requirements", "Requirements",
             "Installation Instructions", "Step-by-step Process"]);

    internal static RazerPeripheralFirmwareCheck? Parse(
        string configJson,
        string? releaseJson,
        string? currentVersion,
        string language)
    {
        if (ParseObject(configJson) is not { } config)
        {
            return null;
        }

        var latestVersion = NormalizeFirmwareVersion(Text(config["lastVersion"]));
        if (latestVersion is null || ReadProductId(config["productId"]) is not { } productId)
        {
            return null;
        }

        var release = releaseJson is null ? null : ParseObject(releaseJson);
        if (release is not null &&
            (release.ContainsKey("productId") && ReadProductId(release["productId"]) != productId ||
             release.ContainsKey("version") &&
             RazerFirmwareUpdateClient.CompareVersions(latestVersion, Text(release["version"])) != 0)) return null;

        return new RazerPeripheralFirmwareCheck(
            productId,
            Text(config["name"]),
            currentVersion,
            latestVersion,
            CompareVersions(productId, currentVersion, latestVersion),
            Text(release?["cfuDownloadUrl"]),
            IsSupportUrl(Text(release?["guideUrl"])) ? Text(release?["guideUrl"]) : null,
            Text(release?["fileSize"]),
            Text(release?["releaseDate"]),
            ReadLines(release?["notes"], language))
        {
            InstallationSteps = ReadLines(release?["installationSteps"], language),
            ConnectionRequirements = ReadLines(release?["connectionRequirements"], language),
            Components = [new("Device", latestVersion)],
        };
    }

    public static bool IsUpdaterUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host.Equals("rzr.to", StringComparison.OrdinalIgnoreCase) &&
         Regex.IsMatch(uri.AbsolutePath, @"^/[A-Za-z0-9]+$") ||
         IsAllowedInstallerHost(uri.Host) && uri.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

    private static JsonObject? ParseObject(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
