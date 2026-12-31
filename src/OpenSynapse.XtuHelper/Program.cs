using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.ServiceModel;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.XtuHelper;

// The Intel SDK uses .NET Framework WCF. Keep its static state and native dependencies
// in a disposable child process, never in WinUI or the service itself.
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Contains("--qa-xtu-tuning", StringComparer.OrdinalIgnoreCase))
        {
            Exit(XtuTuningQa.Run());
            return;
        }

        try
        {
            var json = new JavaScriptSerializer { MaxJsonLength = 16384 };
            var request = json.Deserialize<IntelXtuRequest>(Console.ReadLine()?.TrimStart('\uFEFF') ?? "");
            var platform = IntelXtuPlatform.For(request.ProductId)
                ?? throw new InvalidDataException("Unsupported Blade model.");
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Razer", "Razer IntelOverClock", "IntelOverclockingSDK.dll");
            if (args.Contains("--machine-service") && (request.Monitor ||
                !NativeMethods.SetDefaultDllDirectories(0x1000) ||
                NativeMethods.AddDllDirectory(Path.GetDirectoryName(path)) == IntPtr.Zero))
                throw new InvalidOperationException("Cannot isolate XTU service dependencies.");
            var name = AssemblyName.GetAssemblyName(path);
            if (name.Name != "IntelOverclockingSDK" || name.Version.ToString() != platform.SdkVersion ||
                BitConverter.ToString(name.GetPublicKeyToken()) != "69-2E-2E-AD-06-42-4A-D0")
                throw new InvalidDataException("Unexpected Intel XTU SDK version or publisher.");

            Console.Error.WriteLine("stage=sdk-load");
            var sdk = Assembly.LoadFrom(path);
            dynamic library = Activator.CreateInstance(sdk.GetType(
                "Intel.Overclocking.SDK.IntelOverclockingLibrary", true));
            var info = Initialize(sdk, "ServiceInfo.IServiceInfoLibrary", (object)library.SystemInfoLib);
            Console.Error.WriteLine("stage=platform-check");
            if (!library.PlatformCompatibilityCheck())
                throw new InvalidOperationException(string.Join(", ",
                    (IEnumerable<string>)info.GetMethod("ListPlatformCompatibilityIssues").Invoke((object)library.SystemInfoLib, null)));
            if (request.Monitor)
            {
                XtuMonitoring.Run(sdk, (object)library, json);
                Exit(0);
                return;
            }
            // The full SDK also starts monitoring and both profile services, neither needed for PL1/PL2.
            Initialize(sdk, "Tuning.ITuningLibrary", (object)library.TuningLib);
            var session = new SdkSession(sdk, (object)library.TuningLib);
            var tuning = new XtuTuning(platform, session.Read, session.Submit);
            session.Uses = tuning.Uses;
            var result = tuning.Execute(request);
            Console.Error.WriteLine("stage=serialize");
            Console.WriteLine(json.Serialize(result));
            GC.KeepAlive(library);
            Exit(0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException().Message);
            Exit(1);
        }
    }

    private static void Exit(int code)
    {
        // The SDK leaves WCF/service-client threads and finalizers that can make
        // Environment.Exit block for minutes. The parent already has a short deadline,
        // kills us, and loses our result, so flush the response and terminate directly.
        try
        {
            Console.Out.Flush();
            Console.Error.Flush();
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
        }

        NativeMethods.TerminateProcess(NativeMethods.GetCurrentProcess(), (uint)code);
        Environment.Exit(code);
    }

    internal static Type Initialize(Assembly sdk, string contract, object component)
    {
        // SDK 7 returns void; in SDK 10 the obsolete InitializeCheck calls Initialize again.
        var type = sdk.GetType("Intel.Overclocking.SDK." + contract, true);
        Console.Error.WriteLine("stage=" + contract);
        // SDK 10 retries internally. One first-chance exception doesn't establish a persistent denial.
        int reported = 0;
        int reportedDenial = 0;
        long firstDenial = 0;
        void OnFailure(object sender, FirstChanceExceptionEventArgs args)
        {
            if (args.Exception is not (CommunicationException or TimeoutException)) return;
            var first = Interlocked.Exchange(ref reported, 1) == 0;
            var repeated = false;
            if (args.Exception is AddressAccessDeniedException)
            {
                var now = Stopwatch.GetTimestamp();
                var previous = Interlocked.CompareExchange(ref firstDenial, now, 0);
                repeated = previous != 0 && now - previous >= Stopwatch.Frequency / 4 &&
                    Interlocked.Exchange(ref reportedDenial, 1) == 0;
            }
            if (!first && !repeated) return;
            try { Console.Error.WriteLine($"stage={contract} wcf={args.Exception.GetType().Name}" +
                (repeated ? " repeated=true" : "")); }
            catch (IOException) { }
        }
        AppDomain.CurrentDomain.FirstChanceException += OnFailure;
        try
        {
            var result = type.GetMethod("Initialize").Invoke(component, null);
            if ((result ?? type.GetMethod("InitializeCheck").Invoke(component, null)) is not true)
                throw new InvalidOperationException($"XTU {contract} initialization failed.");
            return type;
        }
        finally { AppDomain.CurrentDomain.FirstChanceException -= OnFailure; }
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll")]
        internal static extern bool SetDefaultDllDirectories(uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern IntPtr AddDllDirectory(string path);

        [DllImport("kernel32.dll")]
        internal static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool TerminateProcess(IntPtr process, uint exitCode);
    }
}

internal sealed class SdkSession(Assembly sdk, dynamic tuning)
{
    private readonly Type _contract = sdk.GetType("Intel.Overclocking.SDK.Tuning.ITuningLibrary", true);
    public Func<uint, bool> Uses { get; set; } = _ => false;

    public Dictionary<uint, XtuControl> Read()
    {
        Console.Error.WriteLine("stage=hardware-refresh");
        tuning.RefreshActiveValuesFromHardwareAccess(false);
        Console.Error.WriteLine("stage=controls");
        var controls = new Dictionary<uint, XtuControl>();
        // Both SDK generations implement this member explicitly on ITuningLibrary.
        foreach (dynamic item in (IEnumerable)_contract.GetMethod("GetAvailableControls").Invoke((object)tuning, null))
        {
            uint id = item.Id;
            if (!Uses(id)) continue;
            var values = (List<decimal>?)item.SupportedValues;
            controls.Add(id, new XtuControl(id, item.ActiveValue,
                item.Enabled && !item.ReadOnly && !item.RequiresReboot,
                values?.ToArray() ?? Array.Empty<decimal>(), item.Units ?? ""));
        }
        return controls;
    }

    public void Submit(Dictionary<uint, decimal> changes, Action<IReadOnlyList<XtuProposedChange>> validate)
    {
        const string prefix = "Intel.Overclocking.SDK.Tuning.";
        var proposalType = sdk.GetType(prefix + "ClientTuningProposal", true);
        var proposals = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(proposalType));
        foreach (var item in changes)
        {
            var proposal = Activator.CreateInstance(proposalType);
            proposalType.GetProperty("Id").SetValue(proposal, item.Key);
            proposalType.GetProperty("Value").SetValue(proposal, item.Value);
            proposals.Add(proposal);
        }

        // Propose first: Tune would commit before we can reject reboot-only or unrelated deltas.
        object?[] args = [proposals, null, false, false, false];
        try
        {
            Console.Error.WriteLine("stage=propose");
            dynamic result = _contract.GetMethod("ProposeChange").Invoke((object)tuning, args);
            if (!(bool)result || args[2] is not false || args[1] is not IEnumerable delta)
                throw new InvalidOperationException($"rejected the proposal: {result}");
            var proposed = new List<XtuProposedChange>();
            foreach (dynamic change in delta)
                proposed.Add(new XtuProposedChange(change.Id, (decimal)change.Value, (bool)change.RebootRequired));
            validate(proposed);
            Console.Error.WriteLine("stage=apply");
            result = tuning.ApplyChanges(false);
            if (!(bool)result) throw new InvalidOperationException($"apply rejected: {result}");
        }
        catch
        {
            tuning.DiscardChanges();
            throw;
        }
    }
}
