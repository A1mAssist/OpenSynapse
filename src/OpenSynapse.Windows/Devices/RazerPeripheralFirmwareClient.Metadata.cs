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
            cached.ConnectionRequirements is null || cached.Components is null ||
            NormalizeFirmwareVersion(cached.LatestVersion) is null)
            return null;
        return cached with
        {
            CurrentVersion = currentVersion,
            Comparison = cached.CanCompareDeviceVersion
                ? CompareVersions(productId, currentVersion, cached.LatestVersion) : null,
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
        var manifestProductId = FirmwareProductId(productId);
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Exception? failure = null;
        async Task<string?> ReadAsync(string url, bool optional = true, bool guideShortLink = false)
        {
            try { return await TryReadAsync(client, url, cancellationToken, optional, guideShortLink).ConfigureAwait(false); }
            catch (Exception exception) when (IsMetadataRequestFailure(exception, cancellationToken))
            {
                failure ??= exception;
                return null;
            }
        }

        var productManifestUrl = RazerManifestResources.ManifestUri(manifestProductId).AbsoluteUri;
        var productJson = await ReadAsync(productManifestUrl, optional: false).ConfigureAwait(false);
        var product = productJson is null ? null : ParseObject(productJson);
        if (productJson is not null && product is null)
            failure ??= new HttpRequestException("Invalid Synapse product manifest.");
        var manifest = ParseProductManifest(product, productId, currentVersion, language);
        var lookupName = !string.IsNullOrWhiteSpace(deviceName) ? deviceName :
            manifest?.Name ?? Text(product?["deviceName"]) ?? Text(product?["name"]);

        // Synapse enables the Windows FW SDK only for 02D0. Its release history is
        // not a latest-version declaration. checkNeedUpdate also needs per-IC data.
        var sdk = manifestProductId == 0x02D0
            ? await ReadAsync($"https://fwsdk.razersynapse.com/Windows/{manifestProductId}/deviceConfig.json")
                .ConfigureAwait(false) : null;

        // FW-releases is a useful supplemental feed, but may lag the Synapse product
        // manifest. Never merge an older release's updater into a newer target.
        var configUrl = $"{ManifestRoot}{manifestProductId}/deviceConfig.json";
        var configJson = await ReadAsync(configUrl).ConfigureAwait(false);
        var config = configJson is null ? null : ParseObject(configJson);
        var latest = Text(config?["lastVersion"]);
        if (NormalizeFirmwareVersion(latest) is { } normalized &&
            ReadProductId(config?["productId"]) == manifestProductId &&
            (manifest is null || SameVersion(manifest.LatestVersion, normalized)))
        {
            var releaseJson = await ReadAsync($"{ManifestRoot}{manifestProductId}/{Uri.EscapeDataString(latest!)}.json")
                .ConfigureAwait(false);
            if ((Parse(configJson!, releaseJson, currentVersion, language) ??
                Parse(configJson!, null, currentVersion, language)) is { } legacy)
            {
                legacy = legacy with { ProductId = productId, SourceUrl = configUrl,
                    Comparison = CompareVersions(productId, currentVersion, legacy.LatestVersion),
                    MetadataError = releaseJson is null ? failure?.Message : null };
                manifest = manifest is null ? legacy : MergeSupplement(manifest, legacy);
            }
        }

        // Exact-model support articles can supply release notes or setup instructions.
        // They only supplement an existing target when their release version matches.
        if ((manifest?.TargetUrl is null || manifest.ReleaseNotes.Count == 0 ||
             manifest.InstallationSteps.Count == 0 || manifest.ConnectionRequirements.Count == 0) &&
            !string.IsNullOrWhiteSpace(lookupName))
        {
            RazerPeripheralFirmwareCheck? support = null;
            try
            {
                support = await CheckSupportAsync(productId, currentVersion, lookupName, client, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (IsMetadataRequestFailure(exception, cancellationToken))
            {
                failure ??= exception;
            }
            if (support is not null)
            {
                if (manifest is null) manifest = support;
                else if (support.CanCompareDeviceVersion && SameVersion(manifest.LatestVersion, support.LatestVersion))
                    manifest = MergeSupplement(manifest, support);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (manifest is null)
        {
            if (failure is not null) throw new HttpRequestException(failure.Message, failure);
            return null;
        }
        if (sdk is not null) manifest = AddSdkReleaseNotes(manifest, sdk, language);
        if (manifest.GuideUrl is { } guide && (IsSupportUrl(guide) || IsShortLink(guide)) &&
            (manifest.InstallationSteps.Count == 0 || manifest.ConnectionRequirements.Count == 0))
        {
            var html = await ReadAsync(guide, guideShortLink: IsShortLink(guide)).ConfigureAwait(false);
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

        cancellationToken.ThrowIfCancellationRequested();
        return manifest with
        {
            CheckedAt = DateTimeOffset.UtcNow,
            MetadataError = manifest.MetadataError ?? failure?.Message,
        };
    }

    // The BLE identities share the same firmware page, but have distinct driver packages.
    private static ushort FirmwareProductId(ushort productId) => productId switch
    {
        0x00C9 => 0x00C7,
        0x00D2 => 0x00D0,
        _ => RazerProductAliases.Canonical(productId),
    };

    private static bool IsMetadataRequestFailure(Exception exception, CancellationToken token) =>
        (exception is HttpRequestException or IOException or OperationCanceledException or TimeoutException) &&
        !token.IsCancellationRequested;

    private static bool SameVersion(string left, string right) =>
        RazerFirmwareUpdateClient.CompareVersions(left, right) == 0;

    private static RazerPeripheralFirmwareCheck MergeSupplement(
        RazerPeripheralFirmwareCheck target, RazerPeripheralFirmwareCheck supplement) => target with
    {
        DownloadUrl = target.TargetUrl ?? supplement.TargetUrl,
        GuideUrl = target.GuideUrl ?? supplement.GuideUrl,
        ReleaseNotes = target.ReleaseNotes.Count > 0 ? target.ReleaseNotes : supplement.ReleaseNotes,
        InstallationSteps = target.InstallationSteps.Count > 0 ? target.InstallationSteps : supplement.InstallationSteps,
        ConnectionRequirements = target.ConnectionRequirements.Count > 0
            ? target.ConnectionRequirements : supplement.ConnectionRequirements,
        Components = target.Components.Any(c => IsReceiverComponent(c.Name)) ? target.Components :
            supplement.Components.Any(c => IsReceiverComponent(c.Name)) ? supplement.Components : target.Components,
        ReleaseDate = target.ReleaseDate ?? supplement.ReleaseDate,
        FileSize = target.TargetUrl is null && supplement.TargetUrl is not null ? supplement.FileSize :
            target.FileSize ?? supplement.FileSize,
    };

    internal static RazerPeripheralFirmwareCheck? ParseProductManifest(
        JsonObject? manifest, ushort requestedProductId, string? currentVersion, string language)
    {
        var pid = FirmwareProductId(requestedProductId);
        if (manifest?["latestFirmwareInfo"] is not JsonObject firmware ||
            manifest.ContainsKey("productId") && ReadProductId(manifest["productId"]) != pid ||
            firmware.ContainsKey("productId") && ReadProductId(firmware["productId"]) != pid)
            return null;

        var deviceVersion = NormalizeFirmwareVersion(Text(firmware["versionDevice"]) ?? Text(firmware["version"]));
        if (deviceVersion is null) return null;

        var receiverVersion = NormalizeFirmwareVersion(Text(firmware["versionDongle"]));
        var components = new List<RazerPeripheralFirmwareComponent> { new("Device", deviceVersion) };
        if (receiverVersion is not null) components.Add(new("Receiver", receiverVersion));

        var originalUpdater = Text(firmware["url"]);
        var originalGuide = Text(firmware["guide"]);
        // Synapse frequently puts the same rzr.to support article in both fields.
        var guide = IsSupportUrl(originalGuide) || IsShortLink(originalGuide) ? originalGuide :
            IsSupportUrl(originalUpdater) ? originalUpdater : null;
        var updater = IsUpdaterUrl(originalUpdater) && originalUpdater != guide ? originalUpdater : null;
        var bytes = firmware["size"] is JsonValue size && size.TryGetValue<long>(out var length) && length > 0
            ? length : (long?)null;
        var releaseDate = firmware["releaseDate"] is JsonValue dateValue && dateValue.TryGetValue<long>(out var timestamp)
            ? FormatUnixMilliseconds(timestamp) : Text(firmware["releaseDate"]);

        return new RazerPeripheralFirmwareCheck(
            requestedProductId,
            Text(manifest["deviceName"]) ?? Text(manifest["name"]),
            currentVersion,
            deviceVersion,
            CompareVersions(requestedProductId, currentVersion, deviceVersion),
            updater,
            guide,
            bytes is null ? null : $"{bytes.Value / (1024d * 1024):0.##} MiB",
            releaseDate,
            ReadManifestNotes(firmware["details"] ?? firmware["releaseNotes"], language))
        {
            SourceUrl = RazerManifestResources.ManifestUri(pid).AbsoluteUri,
            Components = components,
        };
    }

    private static RazerPeripheralFirmwareCheck AddSdkReleaseNotes(
        RazerPeripheralFirmwareCheck target, string json, string language)
    {
        if (!target.CanCompareDeviceVersion || ParseObject(json) is not { } sdk ||
            ReadProductId(sdk["vid"]) != 0x1532 || ReadProductId(sdk["mainPid"]) != FirmwareProductId(target.ProductId) ||
            sdk["releaseNote"] is not JsonArray releases) return target;
        var release = releases.OfType<JsonObject>().FirstOrDefault(entry =>
            NormalizeFirmwareVersion(Text(entry["version"])) is { } version && SameVersion(target.LatestVersion, version));
        if (release is null) return target;
        var notes = target.ReleaseNotes;
        if (notes.Count == 0 && release["multiLanguage"] is JsonArray translations)
        {
            var localized = translations.OfType<JsonObject>().SelectMany(item => item).ToArray();
            foreach (var key in LanguageKeys(language))
            {
                notes = localized.Where(item => item.Key == key).Select(item => CleanHtml(Text(item.Value)))
                    .Where(text => text.Length > 0).ToArray();
                if (notes.Count > 0) break;
            }
        }
        var date = target.ReleaseDate;
        if (date is null && release["releaseDate"] is JsonValue value && value.TryGetValue<long>(out var seconds) &&
            seconds is > 0 and <= 253402300799)
            date = DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return target with { ReleaseNotes = notes, ReleaseDate = date };
    }

    private static string[] LanguageKeys(string language) => language switch
    {
        "zh" => ["zh-cn", "zh", "cn", "en"],
        "ko" => ["ko", "kr", "en"],
        _ => [language, "en"],
    };

    private static IReadOnlyList<string> ReadManifestNotes(JsonNode? node, string language)
    {
        if (node is not JsonArray items) return ReadLines(node, language);
        var preferred = LanguageKeys(language);
        return items.Select(item =>
            {
                if (item is not JsonObject localized) return Text(item);
                return preferred.Select(key => Text(localized[key])).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            })
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(CleanHtml).Where(value => value.Length > 0).ToArray();
    }

    private static string? FormatUnixMilliseconds(long timestamp)
    {
        try { return DateTimeOffset.FromUnixTimeMilliseconds(timestamp).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static string? NormalizeFirmwareVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var match = Regex.Match(version.Trim(), @"^v?(?<version>\d+(?:\.\d+){1,3})(?:_r\d+)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success || !Version.TryParse(match.Groups["version"].Value, out var parsed) ||
            parsed.Major == 0 && parsed.Minor == 0 && parsed.Build <= 0 && parsed.Revision <= 0)
            return null;
        return match.Groups["version"].Value;
    }

    private static bool IsShortLink(string? value) => IsUpdaterUrl(value) &&
        new Uri(value!).Host.Equals("rzr.to", StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> TryReadAsync(HttpClient client, string url, CancellationToken token,
        bool optional, bool guideShortLink = false)
    {
        using var response = await client.GetAsync(url, token).ConfigureAwait(false);
        ValidateMetadataLocation(response, new Uri(url), guideShortLink);
        if (response.StatusCode == HttpStatusCode.NotFound || optional && response.StatusCode == HttpStatusCode.Forbidden)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    private static void ValidateMetadataLocation(HttpResponseMessage response, Uri source, bool guideShortLink = false)
    {
        var final = response.RequestMessage?.RequestUri;
        var host = final is not null && final.Host.Equals(source.Host, StringComparison.OrdinalIgnoreCase) ||
            final is not null && guideShortLink &&
            source.Host.Equals("rzr.to", StringComparison.OrdinalIgnoreCase) &&
            final.Host.Equals("mysupport.razer.com", StringComparison.OrdinalIgnoreCase);
        if (final is null || final.Scheme != Uri.UriSchemeHttps || !final.IsDefaultPort ||
            final.UserInfo.Length != 0 || !host)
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
