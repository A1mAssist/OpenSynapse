namespace OpenSynapse.Core.Lighting;

/// <summary>Playback never borrows an unapplied edit. The editor can recover from either file.</summary>
public sealed class StudioProjectStore(string directory)
{
    public string EditorPath { get; } = Path.Combine(directory, "studio.json");
    public string PlaybackPath { get; } = Path.Combine(directory, "applied.json");
    public bool HasPlayback => Exists(PlaybackPath);
    public bool HasEditor => Exists(EditorPath) || HasPlayback;
    private static bool Exists(string path) => File.Exists(path) || File.Exists(path + ".bak");

    private static string Read(string path)
    {
        // A reader keeps its old file handle while an autosave replaces the directory entry.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    public (StudioProject Project, string Source) Load(bool playback)
    {
        Exception? failure = null;
        foreach (var file in playback ? new[] { PlaybackPath } : [EditorPath, PlaybackPath])
        foreach (var path in new[] { file, file + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var project = StudioProjectCodec.Deserialize(Read(path), stored: true);
                if (!playback) project.PlaybackScene = null;
                return (project, path);
            }
            catch (Exception error) when (IsDamaged(error) || error is IOException or UnauthorizedAccessException)
            {
                failure ??= error;
            }
        }
        throw failure ?? new FileNotFoundException("Studio project not found.");
    }

    public void Save(string json, bool playback)
    {
        StudioProjectCodec.Deserialize(json, stored: true);
        var path = playback ? PlaybackPath : EditorPath;
        string? backup = null;
        if (File.Exists(path))
        {
            var previous = Read(path);
            if (previous == json) return;
            try
            {
                StudioProjectCodec.Deserialize(previous, stored: true);
                backup = path + ".bak";
            }
            catch (Exception error) when (IsDamaged(error))
            {
                // Do not rotate a truncated file over the last usable backup.
                backup = path + ".corrupt";
            }
        }
        StudioProjectCodec.WriteAtomically(path, json, durable: true, backup: backup);
    }

    public void ClearPlayback()
    {
        File.Delete(PlaybackPath + ".bak");
        File.Delete(PlaybackPath);
    }

    private static bool IsDamaged(Exception error) =>
        error is InvalidDataException or InvalidOperationException or ArgumentException or FormatException or OverflowException;
}
