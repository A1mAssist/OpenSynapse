using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace OpenSynapse.Setup;

internal sealed class UninstallMove
{
    private readonly string _home;
    private readonly string _aside;

    internal UninstallMove(string home, string work)
    {
        _home = home;
        _aside = Path.Combine(work, "OpenSynapseUninstall-" + Guid.NewGuid().ToString("N") + ".exe");
    }

    internal void StepAside() => File.Move(_home, _aside);

    internal void ReturnHome()
    {
        if (!File.Exists(_home)) File.Move(_aside, _home);
        else ScheduleDelete(); // MSI rollback may have already restored the file.
    }

    internal void ScheduleDelete()
    {
#if !PREVIEW
        if (!MoveFileEx(_aside, null, 4)) throw new Win32Exception(Marshal.GetLastWin32Error());
#endif
    }

#if !PREVIEW
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string destination, uint flags);
#endif
}
