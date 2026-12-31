using System;
using System.IO;

namespace OpenSynapse.Core.Storage;

/// <summary>
/// User data deliberately lives outside the Velopack-managed install root.
/// Velopack removes %LOCALAPPDATA%\OpenSynapse during MSI uninstall/upgrade.
/// </summary>
public static partial class AppDataPaths
{
    public const string VendorName = "A1mAssist";
    public const string FolderName = "OpenSynapse";

#if !OPENSYNAPSE_PRIVATE_QA || !NET
    public static string Root => ProductionRoot;
#endif

    public static string ProductionRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), VendorName, FolderName);

    public static string TransitionalRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OpenSynapseData");

    public static string Combine(params string[] parts) => Path.Combine([Root, .. parts]);
}
