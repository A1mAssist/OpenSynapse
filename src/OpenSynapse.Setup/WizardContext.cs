using System;

namespace OpenSynapse.Setup;

internal enum StartupIntent { Unknown, Off, On, Silent }

internal sealed class WizardContext
{
    public Version Version { get; set; }
    public string Folder { get; set; }
    public bool Uninstall { get; set; }
    public bool Upgrade { get; set; }
    public bool Personal { get; set; }
    public bool Desktop { get; set; }
    public StartupIntent Startup { get; set; }
    public string Blocked { get; set; }
    public string ProductCode { get; set; }
    public string PreviousCode { get; set; }
    public string Msi { get; set; }
    public long PackageBytes { get; set; }

    public StartupIntent SelectedStartup(bool changed, bool on, bool silent) =>
        Uninstall || !Personal ? StartupIntent.Unknown : !changed ? Startup :
            !on ? StartupIntent.Off : silent ? StartupIntent.Silent : StartupIntent.On;

    public bool DeleteSettings(bool keep) => Uninstall && Personal && !keep;

#if PREVIEW
    public static WizardContext Preview(bool uninstall, bool upgrade) => new WizardContext
    {
        Version = typeof(WizardContext).Assembly.GetName().Version,
        Folder = @"C:\Program Files\OpenSynapse",
        Uninstall = uninstall,
        Upgrade = !uninstall && upgrade,
        Personal = true,
        Desktop = !uninstall,
        Startup = uninstall ? StartupIntent.Off : StartupIntent.Silent,
        PackageBytes = 84L * 1024 * 1024
    };
#endif
}

internal sealed class InstallResult
{
    public InstallResult(bool success, string message, uint code = 0, string log = null, bool canceled = false, bool restart = false)
    {
        Success = success;
        Message = message;
        Code = code;
        Log = log;
        Canceled = canceled;
        Restart = restart;
    }

    public bool Success { get; }
    public string Message { get; }
    public uint Code { get; }
    public string Log { get; }
    public bool Canceled { get; }
    public bool Restart { get; }
}
