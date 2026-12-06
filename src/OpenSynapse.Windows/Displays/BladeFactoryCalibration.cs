using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Displays;

internal static class BladeFactoryCalibration
{
    internal static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Portrait Displays", "Razer");

    internal static bool HasData => HasCalibrationFiles(DirectoryPath);

    internal static bool HasCalibrationFiles(string directory) =>
        new[] { "Native.bin", "cvt_DisplayP3.csv" }.All(name =>
            File.Exists(Path.Combine(directory, name)) && new FileInfo(Path.Combine(directory, name)).Length > 0);

    internal static IReadOnlyDictionary<string, byte[]> ReadFirmware()
    {
        // ACPI table IDs use little endian; the returned table signature is RZR0.
        const uint provider = 0x41435049;
        const uint tableId = 0x30525A52;
        var size = GetSystemFirmwareTable(provider, tableId, null, 0);
        if (size == 0) throw new NotSupportedException("This machine has no RZR0 factory calibration table.");
        if (size > 1024 * 1024) throw new InvalidDataException("The factory calibration table is too large.");
        var table = new byte[size];
        if (GetSystemFirmwareTable(provider, tableId, table, size) != size)
            throw new IOException("The factory calibration table changed while reading it.");
        return Parse(table);
    }

    internal static IReadOnlyDictionary<string, byte[]> Parse(ReadOnlySpan<byte> table)
    {
        if (table.Length < 0x30 || !table[..4].SequenceEqual("RZR0"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(table[4..]) != table.Length)
            throw new InvalidDataException("Invalid RZR0 table header.");
        var sum = 0;
        foreach (var value in table) sum += value;
        if ((sum & 0xFF) != 0) throw new InvalidDataException("Invalid RZR0 checksum.");
        var payloadSize = BinaryPrimitives.ReadUInt16LittleEndian(table[0x2C..]) - 4;
        if (payloadSize <= 0 || payloadSize > table.Length - 0x30)
            throw new InvalidDataException("Invalid factory calibration ZIP length.");

        using var stream = new MemoryStream(table.Slice(0x30, payloadSize).ToArray(), writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count is 0 or > 64) throw new InvalidDataException("Invalid calibration file count.");
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (name.Length == 0 || name.Contains('/') || name.Contains('\\') || name.Contains(':') ||
                name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ') ||
                !new[] { ".bin", ".csv", ".icc", ".icm" }.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) ||
                (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000 ||
                entry.Length is <= 0 or > 4 * 1024 * 1024 || (total += entry.Length) > 16 * 1024 * 1024)
                throw new InvalidDataException("Invalid factory calibration ZIP entry.");
            using var input = entry.Open();
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = input.Read(buffer)) != 0)
            {
                if (output.Length + read > entry.Length)
                    throw new InvalidDataException("The calibration ZIP entry exceeds its declared size.");
                output.Write(buffer, 0, read);
            }
            if (output.Length != entry.Length || !files.TryAdd(name, output.ToArray()))
                throw new InvalidDataException("Invalid or duplicate calibration file.");
        }
        if (!files.ContainsKey("Native.bin") || !files.ContainsKey("cvt_DisplayP3.csv"))
            throw new InvalidDataException("The firmware does not contain the required calibration files.");
        return files;
    }

    internal static void Restore(IReadOnlyDictionary<string, byte[]> files, string destination)
    {
        if (!files.TryGetValue("Native.bin", out var native) || native.Length == 0 ||
            !files.TryGetValue("cvt_DisplayP3.csv", out var report) || report.Length == 0)
            throw new InvalidDataException("Incomplete factory calibration.");
        destination = Path.GetFullPath(destination);
        var parent = Path.GetDirectoryName(destination)!;
        RejectReparsePoints(destination);
        Directory.CreateDirectory(parent);
        var stage = Path.Combine(parent, $"Razer.restore-{Guid.NewGuid():N}");
        var backup = Path.Combine(parent, $"Razer.backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        var movedOriginal = false;
        try
        {
            if (Directory.Exists(destination))
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(destination, "*", SearchOption.AllDirectories))
                {
                    RejectReparsePoints(path);
                    var target = Path.Combine(stage, Path.GetRelativePath(destination, path));
                    if (Directory.Exists(path)) Directory.CreateDirectory(target);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(path, target);
                    }
                }
            }
            foreach (var (name, bytes) in files)
            {
                if (Path.GetFileName(name) != name || name.Contains(':') || name.Contains('\\'))
                    throw new InvalidDataException("Invalid calibration file name.");
                File.WriteAllBytes(Path.Combine(stage, name), bytes);
            }
            if (!HasCalibrationFiles(stage)) throw new InvalidDataException("Incomplete factory calibration.");
            RejectReparsePoints(destination);
            if (Directory.Exists(destination))
            {
                Directory.Move(destination, backup);
                movedOriginal = true;
            }
            try
            {
                Directory.Move(stage, destination);
            }
            catch
            {
                if (movedOriginal) Directory.Move(backup, destination);
                throw;
            }
            // Keep the old directory as a recovery copy, including unrelated original files.
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    private static void RejectReparsePoints(string path)
    {
        for (var current = new DirectoryInfo(path); current is not null; current = current.Parent)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Calibration paths cannot contain symbolic links or junctions.");
        }
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Calibration files cannot be symbolic links.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint tableId, [Out] byte[]? buffer, uint size);
}
