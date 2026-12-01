using System.Text.Json;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Core.Devices;

/// <summary>
/// Records the mode each mouse had before this app moved it into driver mode.
/// A crash or a forced kill leaves the mouse in 0x03, where the firmware stops
/// reading its onboard mapping; the record is what lets the next launch put it
/// back. Only recorded products are restored, so a mode Synapse owns is never
/// overwritten.
/// </summary>
public interface IDriverModeOwnershipStore
{
    IReadOnlyDictionary<ushort, byte> Load();
    void Save(ushort productId, byte originalMode);
    void Remove(ushort productId);
}

public sealed class FileDriverModeOwnershipStore : IDriverModeOwnershipStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly object Gate = new();

    public FileDriverModeOwnershipStore(string? filePath = null) =>
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? AppDataPaths.Combine("driver-mode-armed.json")
            : Path.GetFullPath(filePath);

    public string FilePath { get; }

    public IReadOnlyDictionary<ushort, byte> Load()
    {
        lock (Gate)
        {
            return Read();
        }
    }

    public void Save(ushort productId, byte originalMode)
    {
        lock (Gate)
        {
            var entries = Read().ToDictionary(pair => pair.Key, pair => pair.Value);
            entries[productId] = originalMode;
            Write(entries);
        }
    }

    public void Remove(ushort productId)
    {
        lock (Gate)
        {
            var entries = Read().ToDictionary(pair => pair.Key, pair => pair.Value);
            if (entries.Remove(productId))
            {
                Write(entries);
            }
        }
    }

    private Dictionary<ushort, byte> Read()
    {
        var result = new Dictionary<ushort, byte>();
        try
        {
            if (!File.Exists(FilePath)) return result;
            var document = JsonSerializer.Deserialize<Dictionary<string, byte>>(
                File.ReadAllText(FilePath), SerializerOptions);
            if (document is null) return result;
            foreach (var (key, value) in document)
            {
                if (key.Length == 4 && ushort.TryParse(key, System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out var productId))
                {
                    result[productId] = value;
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged record costs one extra driver-mode cycle, never a new
            // failure: the next arming rewrites the file.
            result.Clear();
        }

        return result;
    }

    private void Write(Dictionary<ushort, byte> entries)
    {
        if (entries.Count == 0)
        {
            try
            {
                File.Delete(FilePath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            return;
        }

        var document = entries.ToDictionary(
            pair => pair.Key.ToString("X4", System.Globalization.CultureInfo.InvariantCulture),
            pair => pair.Value);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, SerializerOptions));
        File.Move(temporary, FilePath, overwrite: true);
    }
}
