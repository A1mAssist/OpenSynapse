using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Windows.Devices;

public static partial class RazerPeripheralFirmwareClient
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> CacheWriteGates =
        new(StringComparer.OrdinalIgnoreCase);

    public static Task<RazerPeripheralFirmwareQuery> CheckWithCacheAsync(
        ushort productId, string? currentVersion, string? deviceName = null,
        CancellationToken cancellationToken = default, string? cacheKey = null) =>
        CheckWithCacheCoreAsync(productId, currentVersion, deviceName, Client,
            AppDataPaths.Combine("FirmwareCache", "metadata"), cancellationToken, cacheKey);

    internal static async Task<RazerPeripheralFirmwareQuery> CheckWithCacheCoreAsync(
        ushort productId, string? currentVersion, string? deviceName, HttpClient client,
        string cacheDirectory, CancellationToken cancellationToken = default, string? cacheKey = null)
    {
        RazerPeripheralFirmwareCheck? check;
        try
        {
            check = await CheckOnlineAsync(productId, currentVersion, deviceName, client, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or IOException or
            InvalidOperationException or OperationCanceledException)
        {
            var cached = await ReadCachedAsync(productId, currentVersion, cacheDirectory, cancellationToken, cacheKey)
                .ConfigureAwait(false);
            if (cached is null) throw;
            return new(cached, IsCached: true, Error: exception.Message);
        }

        if (check is null)
        {
            var cached = await ReadCachedAsync(productId, currentVersion, cacheDirectory, cancellationToken, cacheKey)
                .ConfigureAwait(false);
            return new(cached, IsCached: cached is not null,
                Error: cached is null ? null : "Official firmware metadata is unavailable for this device.");
        }

        var path = CachePath(cacheDirectory, productId);
        var gate = CacheWriteGates.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            Directory.CreateDirectory(cacheDirectory);
            var entries = await ReadCacheEntriesAsync(path, cancellationToken).ConfigureAwait(false);
            entries[cacheKey ?? string.Empty] = check;
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(entries), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new(check, Error: $"Could not save firmware details: {exception.Message}");
        }
        finally
        {
            TryDelete(temporary);
            gate.Release();
        }
        return new(check, Error: check.MetadataError);
    }

    internal static async Task<RazerPeripheralFirmwareCheck?> ReadCachedAsync(
        ushort productId, string? currentVersion, string cacheDirectory, CancellationToken token,
        string? cacheKey = null)
    {
        var entries = await ReadCacheEntriesAsync(CachePath(cacheDirectory, productId), token).ConfigureAwait(false);
        if (!entries.TryGetValue(cacheKey ?? string.Empty, out var cached) ||
            cached is null || cached.ProductId != productId || cached.CheckedAt is null ||
            string.IsNullOrWhiteSpace(cached.SourceUrl) || string.IsNullOrWhiteSpace(cached.LatestVersion) ||
            cached.ReleaseNotes is null || cached.InstallationSteps is null ||
            cached.ConnectionRequirements is null || cached.Components is null)
            return null;
        return cached with
        {
            CurrentVersion = currentVersion,
            Comparison = cached.CanCompareDeviceVersion
                ? RazerFirmwareUpdateClient.CompareVersions(currentVersion, cached.LatestVersion) : null,
        };
    }

    private static async Task<Dictionary<string, RazerPeripheralFirmwareCheck>> ReadCacheEntriesAsync(
        string path, CancellationToken token)
    {
        try
        {
            if (!File.Exists(path)) return new(StringComparer.Ordinal);
            return JsonSerializer.Deserialize<Dictionary<string, RazerPeripheralFirmwareCheck>>(
                await File.ReadAllTextAsync(path, token).ConfigureAwait(false)) ?? new(StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }

    private static string CachePath(string directory, ushort productId) =>
        Path.GetFullPath(Path.Combine(directory, $"{productId:X4}.json"));

    internal static async Task<RazerPeripheralFirmwareCheck?> CheckOnlineAsync(
        ushort productId, string? currentVersion, string? deviceName, HttpClient client,
        CancellationToken cancellationToken = default)
    {
        var manifestProductId = RazerProductAliases.Canonical(productId);
        var configUrl = $"{ManifestRoot}{manifestProductId}/deviceConfig.json";
        var configJson = await TryReadAsync(client, configUrl, cancellationToken).ConfigureAwait(false);
        var config = configJson is null ? null : ParseObject(configJson);
        var latest = Text(config?["lastVersion"]);
        RazerPeripheralFirmwareCheck? manifest = null;
        if (!string.IsNullOrWhiteSpace(latest) && ReadProductId(config?["productId"]) == manifestProductId)
        {
            manifest = Parse(configJson!, null, currentVersion,
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
            try
            {
                var releaseJson = await TryReadAsync(client,
                    $"{ManifestRoot}{manifestProductId}/{Uri.EscapeDataString(latest)}.json", cancellationToken)
                    .ConfigureAwait(false);
                manifest = Parse(configJson!, releaseJson, currentVersion,
                    CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? manifest;
            }
            catch (Exception exception) when (manifest is not null &&
                (exception is HttpRequestException or IOException or OperationCanceledException) &&
                !cancellationToken.IsCancellationRequested)
            {
                manifest = manifest with { MetadataError = exception.Message };
            }
            if (manifest is not null) manifest = manifest with { ProductId = productId, SourceUrl = configUrl };
        }

        // The index can supply updater instructions omitted by the web manifest.
        if ((manifest?.TargetUrl is null || manifest.ReleaseNotes.Count == 0 ||
             manifest.InstallationSteps.Count == 0 || manifest.ConnectionRequirements.Count == 0) &&
            !string.IsNullOrWhiteSpace(deviceName))
        {
            RazerPeripheralFirmwareCheck? support = null;
            try
            {
                support = await CheckSupportAsync(productId, currentVersion, deviceName, client, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (manifest is not null &&
                (exception is HttpRequestException or IOException or OperationCanceledException) &&
                !cancellationToken.IsCancellationRequested)
            {
                manifest = manifest with { MetadataError = exception.Message };
            }
            if (support is not null)
            {
                if (manifest is null) manifest = support;
                else if (RazerFirmwareUpdateClient.CompareVersions(manifest.LatestVersion, support.LatestVersion) == 0)
                    manifest = manifest with
                    {
                        DownloadUrl = manifest.TargetUrl ?? support.DownloadUrl,
                        GuideUrl = manifest.GuideUrl ?? support.GuideUrl,
                        ReleaseNotes = manifest.ReleaseNotes.Count > 0 ? manifest.ReleaseNotes : support.ReleaseNotes,
                        InstallationSteps = manifest.InstallationSteps.Count > 0 ? manifest.InstallationSteps : support.InstallationSteps,
                        ConnectionRequirements = manifest.ConnectionRequirements.Count > 0
                            ? manifest.ConnectionRequirements : support.ConnectionRequirements,
                        Components = support.Components,
                        ReleaseDate = manifest.ReleaseDate ?? support.ReleaseDate,
                        FileSize = manifest.FileSize ?? support.FileSize,
                    };
            }
        }

        if (manifest is { GuideUrl: { } guide } && IsSupportUrl(guide) &&
            (manifest.InstallationSteps.Count == 0 || manifest.ConnectionRequirements.Count == 0))
        {
            string? html = null;
            try { html = await TryReadAsync(client, guide, cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (
                (exception is HttpRequestException or IOException or OperationCanceledException) &&
                !cancellationToken.IsCancellationRequested)
            {
                manifest = manifest with { MetadataError = exception.Message };
            }
            if (html is not null)
            {
                var text = CleanHtml(html);
                manifest = manifest with
                {
                    InstallationSteps = manifest.InstallationSteps.Count > 0 ? manifest.InstallationSteps :
                        ReadSection(text, ["Installation Instructions", "Step-by-step Process"],
                            ["Is this answer helpful", "Email this page", "Print"]),
                    ConnectionRequirements = manifest.ConnectionRequirements.Count > 0 ? manifest.ConnectionRequirements :
                        ReadSection(text, ["Connection requirements", "Requirements"],
                            ["Installation Instructions", "Step-by-step Process", "Release notes"]),
                };
            }
        }

        return manifest is null ? null : manifest with { CheckedAt = DateTimeOffset.UtcNow };
    }

    private static async Task<string?> TryReadAsync(HttpClient client, string url, CancellationToken token)
    {
        using var response = await client.GetAsync(url, token).ConfigureAwait(false);
        ValidateMetadataLocation(response, new Uri(url));
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    private static void ValidateMetadataLocation(HttpResponseMessage response, Uri source)
    {
        var final = response.RequestMessage?.RequestUri;
        if (final is null || final.Scheme != Uri.UriSchemeHttps || !final.IsDefaultPort ||
            final.UserInfo.Length != 0 || !final.Host.Equals(source.Host, StringComparison.OrdinalIgnoreCase))
            throw new HttpRequestException("Razer returned an unexpected firmware metadata location.");
    }

    internal static string CleanHtml(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var text = Regex.Replace(value, @"<(script|style|iframe|object)\b[^>]*>.*?</\1\s*>", string.Empty,
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"<(?:br\s*/?|/(?:p|div|li|h[1-6]|tr|section))\s*>", "\n", RegexOptions.IgnoreCase);
        text = WebUtility.HtmlDecode(Regex.Replace(text, @"<[^>]+>", " ", RegexOptions.Singleline));
        return string.Join("\n", text.Split('\n').Select(line => Regex.Replace(line, @"\s+", " ").Trim())
            .Where(line => line.Length > 0));
    }

    private static IReadOnlyList<string> ReadSection(string text, string[] headings, string[] ends)
    {
        var start = headings.Select(heading => (Heading: heading, Index: text.IndexOf(heading, StringComparison.OrdinalIgnoreCase)))
            .Where(item => item.Index >= 0).OrderBy(item => item.Index).FirstOrDefault();
        if (start.Heading is null) return [];
        var offset = start.Index + start.Heading.Length;
        var end = ends.Select(marker => text.IndexOf(marker, offset, StringComparison.OrdinalIgnoreCase))
            .Where(index => index >= offset).DefaultIfEmpty(text.Length).Min();
        return text[offset..end].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Trim(':', ' ', '-', '|').Length > 0).ToArray();
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static ushort? ReadProductId(JsonNode? node) =>
        ushort.TryParse(Text(node), out var productId) ? productId :
        node is JsonValue value && value.TryGetValue<ushort>(out productId) ? productId : null;

    private static IReadOnlyList<string> ReadLines(JsonNode? node, string language)
    {
        if (node is JsonObject localized) node = localized[language] ?? localized["en"] ?? localized["zh"];
        if (node is JsonArray lines)
            return lines.Select(item => CleanHtml(Text(item))).Where(text => text.Length > 0).ToArray();
        var text = CleanHtml(Text(node));
        return text.Length > 0 ? text.Split('\n') : [];
    }

    private static bool IsSupportUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host.Equals("mysupport.razer.com", StringComparison.OrdinalIgnoreCase);
}
