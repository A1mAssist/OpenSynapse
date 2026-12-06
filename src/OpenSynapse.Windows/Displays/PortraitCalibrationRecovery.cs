using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Displays;

internal interface IPortraitCalibrationRecovery
{
    void RestoreDataFiles(CancellationToken cancellationToken);
    void LoadProfiles(Func<IReadOnlyList<string>> installedProfiles, Action requireSameDisplay);
}

internal sealed class PortraitCalibrationRecovery : IPortraitCalibrationRecovery
{
    internal static readonly string[] RequiredDataFiles = ["Native.bin", "cvt_DisplayP3.csv"];
    internal static readonly string[] FactoryProfiles =
        ["DisplayP3_CTR.icm", "AdobeRGB_CTR.icm", "BT709_CTR.icm", "sRGB_CTR.icm", "Native_CTR.icm"];
    internal const string OfficialComponentUri =
        "https://app-assets.razer.com/files/synapse/devices/common/blades/Blade10ToolsSetup-v1.0.0.9.exe";
    internal const string OfficialRecoveryUri = "https://www.portrait.com/razer/";
    internal static string CtrPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Razer", "Blade10Tools", "CTR.dll");

    private readonly string _directory;
    private readonly Func<byte[]> _readFirmware;

    internal PortraitCalibrationRecovery(string directory, Func<byte[]>? readFirmware = null)
    {
        _directory = directory;
        _readFirmware = readFirmware ?? ReadFirmware;
    }

    public void RestoreDataFiles(CancellationToken cancellationToken)
    {
        if (RequiredDataFiles.All(name => File.Exists(Path.Combine(_directory, name)))) return;
        cancellationToken.ThrowIfCancellationRequested();
        // The OEM helper deletes the entire directory and suppresses errors. Read its exact
        // ACPI source instead, keeping existing calibration and only filling missing files.
        var files = DecodeFirmwareArchive(_readFirmware());
        Directory.CreateDirectory(_directory);
        foreach (var name in RequiredDataFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(_directory, name);
            if (File.Exists(path)) continue;
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, files[name]);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: false);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        var missing = RequiredDataFiles.Where(name => !File.Exists(Path.Combine(_directory, name))).ToArray();
        if (missing.Length != 0)
            throw new FileNotFoundException("Factory data recovery did not produce: " + string.Join(", ", missing));
    }

    public void LoadProfiles(Func<IReadOnlyList<string>> installedProfiles, Action requireSameDisplay) =>
        PortraitColorProfileApi.LoadProfiles(CtrPath, installedProfiles, requireSameDisplay);

    internal static IReadOnlyDictionary<string, byte[]> DecodeFirmwareArchive(byte[] table)
    {
        if (table.Length < 48 || !table.AsSpan(0, 4).SequenceEqual("RZR0"u8))
            throw new InvalidDataException("This machine has no valid Razer ACPI RZR0 calibration table.");
        var length = BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(44, 2)) - 4;
        if (length <= 0 || length > table.Length - 48)
            throw new InvalidDataException("The Razer ACPI calibration archive is incomplete.");
        using var data = new MemoryStream(table, 48, length, writable: false);
        using var archive = new ZipArchive(data, ZipArchiveMode.Read);
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in RequiredDataFiles)
        {
            var entries = archive.Entries.Where(entry =>
                string.Equals(entry.FullName, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length != 1 || entries[0].Length is <= 0 or > 1048576)
                throw new InvalidDataException("The original ACPI archive is missing valid " + name + ".");
            using var input = entries[0].Open();
            var bytes = new byte[checked((int)entries[0].Length)];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1)
                throw new InvalidDataException("The original ACPI archive has an invalid length for " + name + ".");
            result.Add(name, bytes);
        }
        return result;
    }

    private static byte[] ReadFirmware()
    {
        const uint acpi = 0x41435049;
        const uint rzr0 = 0x30525A52; // OEM helper's MakeUInt32("0RZR").
        var size = GetSystemFirmwareTable(acpi, rzr0, null, 0);
        if (size == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "The machine's original ACPI RZR0 calibration is unavailable. Recover the original machine's data with Razer Support: https://mysupport.razer.com/");
        if (size > 1048576)
            throw new InvalidDataException("The Razer ACPI calibration table is too large.");
        var table = new byte[checked((int)size)];
        if (GetSystemFirmwareTable(acpi, rzr0, table, size) != size)
            throw new InvalidDataException("The Razer ACPI calibration table changed while reading it.");
        return table;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(
        uint provider, uint tableId, [Out] byte[]? buffer, uint size);
}
