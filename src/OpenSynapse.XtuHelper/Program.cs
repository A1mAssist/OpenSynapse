using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.XtuHelper;

// The Intel SDK uses .NET Framework WCF. Keep its static state and native dependencies
// in a user process, never in WinUI or the SYSTEM service.
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            var json = new JavaScriptSerializer { MaxJsonLength = 16384 };
            var request = json.Deserialize<IntelXtuRequest>(Console.ReadLine()?.TrimStart('\uFEFF') ?? "");
            var platform = IntelXtuPlatform.For(request.ProductId)
                ?? throw new InvalidDataException("Unsupported Blade model.");
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Razer", "Razer IntelOverClock", "IntelOverclockingSDK.dll");
            var name = AssemblyName.GetAssemblyName(path);
            if (name.Name != "IntelOverclockingSDK" || name.Version.ToString() != platform.SdkVersion ||
                BitConverter.ToString(name.GetPublicKeyToken()) != "69-2E-2E-AD-06-42-4A-D0")
                throw new InvalidDataException("Unexpected Intel XTU SDK version or publisher.");

            var sdk = Assembly.LoadFrom(path);
            dynamic library = Activator.CreateInstance(sdk.GetType(
                "Intel.Overclocking.SDK.IntelOverclockingLibrary", true));
            if (request.Monitor)
            {
                XtuMonitoring.Run(sdk, (object)library, json);
                Environment.Exit(0);
                return;
            }
            library.Initialize();
            if (!library.InitializeCheck() || !library.PlatformCompatibilityCheck())
                throw new InvalidOperationException("Intel XTU: " + string.Join(", ",
                    (IEnumerable<string>)library.SystemInfoLib.ListPlatformCompatibilityIssues()));

            var session = new SdkSession(sdk, (object)library.TuningLib);
            var tuning = new XtuTuning(platform, session.Read, session.Submit);
            session.Uses = tuning.Uses;
            var result = tuning.Execute(request);
            Console.WriteLine(json.Serialize(result));
            GC.KeepAlive(library);
            Environment.Exit(0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException().Message);
            Environment.Exit(1);
        }
    }
}

internal sealed class SdkSession(Assembly sdk, dynamic tuning)
{
    public Func<uint, bool> Uses { get; set; } = _ => false;

    public Dictionary<uint, XtuControl> Read()
    {
        tuning.RefreshActiveValuesFromHardwareAccess(false);
        var controls = new Dictionary<uint, XtuControl>();
        foreach (dynamic item in tuning.GetAvailableControls())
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

    public void Submit(Dictionary<uint, decimal> changes)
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
            dynamic result = sdk.GetType(prefix + "ITuningLibrary", true)
                .GetMethod("ProposeChange").Invoke((object)tuning, args);
            if (!(bool)result || args[2] is not false || args[1] is not IEnumerable delta)
                throw new InvalidOperationException($"Intel XTU rejected the proposal: {result}");
            var pending = new HashSet<uint>(changes.Keys);
            foreach (dynamic change in delta)
            {
                uint id = change.Id;
                if (!pending.Remove(id) || (bool)change.RebootRequired || changes[id] != (decimal)change.Value)
                    throw new InvalidOperationException($"Intel XTU proposed an unexpected change to {id}.");
            }
            if (pending.Count != 0)
                throw new InvalidOperationException($"Intel XTU omitted control {pending.First()}.");
            result = tuning.ApplyChanges(false);
            if (!(bool)result) throw new InvalidOperationException($"Intel XTU: {result}");
        }
        catch
        {
            tuning.DiscardChanges();
            throw;
        }
    }
}
