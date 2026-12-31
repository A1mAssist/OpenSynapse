using System.Reflection;
using System.Text.RegularExpressions;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Storage;
using Velopack;

namespace OpenSynapse.App.Updates;

internal static partial class ReleaseNotes
{
    private sealed record Entry(string Version, string Date)
    {
        internal List<string> Lines { get; } = [];
        internal string Label => Date.Length == 0 ? $"v{Version}" : $"v{Version}  ·  {Date}";
    }

    private static readonly string Version = typeof(ReleaseNotes).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(ReleaseNotes).Assembly.GetName().Version!.ToString(3);
    private static readonly string SeenPath = AppDataPaths.Combine("release-notes-version.txt");

    private enum Launch { Skip, RecordBaseline, Show }

    private static SemanticVersion? ParseVersion(string text)
    {
        // Our tags use beta10, which sorts before beta9 as a single SemVer label.
        var normalized = Regex.Replace(text, @"-beta([0-9]+)$", "-beta.$1", RegexOptions.IgnoreCase);
        return SemanticVersion.TryParse(normalized, out var version) ? version : null;
    }

    private static Launch Decide(string installed, string? seen, bool firstRun)
    {
        if (ParseVersion(installed) is not { } current) return Launch.Skip;
        if (seen is not null)
        {
            if (ParseVersion(seen) is not { } previous) return Launch.RecordBaseline;
            if (current.CompareTo(previous) <= 0) return Launch.Skip;
        }
        // Existing users have an introduction marker but no release-notes marker yet.
        return firstRun ? Launch.RecordBaseline : Launch.Show;
    }

    private static bool Pending(bool firstRun)
    {
        try
        {
            var seen = File.Exists(SeenPath) ? File.ReadAllText(SeenPath).Trim() : null;
            var action = Decide(Version, seen, firstRun);
            if (action == Launch.RecordBaseline) RememberVersion();
            return action == Launch.Show;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LocalDiagnosticLog.Default.TryWrite("release-notes", e.Message);
            return false;
        }
    }

    private static void RememberVersion()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SeenPath)!);
            File.WriteAllText(SeenPath + ".tmp", Version);
            File.Move(SeenPath + ".tmp", SeenPath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LocalDiagnosticLog.Default.TryWrite("release-notes", e.Message);
        }
    }

    private static List<Entry> ReadHistory(bool chinese)
    {
        var resource = chinese ? "OpenSynapse.CHANGELOG.zh-CN.md" : "OpenSynapse.CHANGELOG.md";
        using var reader = new StreamReader(typeof(ReleaseNotes).Assembly.GetManifestResourceStream(resource)!);
        return Parse(reader, Version);
    }

    private static List<Entry> Parse(TextReader reader, string installed)
    {
        var result = new List<Entry>();
        if (ParseVersion(installed) is not { } current) return result;
        Entry? entry = null, draft = null;
        while (reader.ReadLine()?.Trim() is { } line)
        {
            if (line.StartsWith("## [", StringComparison.Ordinal))
            {
                var end = line.IndexOf(']');
                if (end <= 4) { entry = null; continue; }
                var name = line[4..end];
                entry = new Entry(name, line[(end + 1)..].Trim(' ', '-'));
                if (name == "Unreleased") draft = entry;
                else if (ParseVersion(name) is { } version)
                {
                    var order = version.CompareTo(current);
                    if (order <= 0) result.Add(entry);
                    if (order >= 0) draft = null;
                }
            }
            else if (line.Length != 0) entry?.Lines.Add(line);
        }
        // Local beta builds may precede the versioned section. Never relabel a draft as stable.
        if (current.IsPrerelease && draft is { Lines.Count: > 0 })
            result.Insert(0, draft with { Version = installed });
        result.RemoveAll(item => item.Lines.Count == 0);
        return result;
    }

#if DEBUG
    internal static void VerifyReleaseNotes()
    {
        static void Check(bool passed, string name)
        {
            if (!passed) throw new InvalidOperationException($"Release notes: {name}");
        }
        Check(Decide("1.8.3", null, true) == Launch.RecordBaseline, "first run");
        Check(Decide("1.8.3", null, false) == Launch.Show, "legacy upgrade");
        Check(Decide("1.8.3", "1.8.3", false) == Launch.Skip, "reinstall");
        Check(Decide("1.8.3", "1.8.4", true) == Launch.Skip, "keep high-water mark");
        Check(Decide("1.8.4-beta10", "1.8.4-beta9", false) == Launch.Show, "beta ordering");
        Check(Decide("1.8.4-beta9", "1.8.4-beta10", false) == Launch.Skip, "beta downgrade");
        Check(Decide("1.8.4", "1.8.4-beta10", false) == Launch.Show, "beta to stable");
        const string log = "## [Unreleased]\n- Draft\n## [1.8.3] - 2026-12-27\n### A\n- One\n### B\n- Two\n## [1.8.2]\n- Old";
        var stable = Parse(new StringReader(log), "1.8.3");
        Check(stable.Count == 2 && stable[0].Lines is ["### A", "- One", "### B", "- Two"], "complete sections");
        Check(Parse(new StringReader(log), "1.8.4-beta10")[0].Lines is ["- Draft"], "unreleased beta");
        Check(Parse(new StringReader(log), "1.8.4")[0].Version == "1.8.3", "no stable draft");
        Check(ReadHistory(true).Count > 0 && ReadHistory(false).Count > 0, "embedded changelogs");
    }
#endif
}
