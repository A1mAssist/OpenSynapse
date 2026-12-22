using System;
using System.IO;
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
            if (!request.Monitor) throw new InvalidDataException("Expected monitoring mode.");
            XtuMonitoring.Run(sdk, (object)library, json);
            Environment.Exit(0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException().Message);
            Environment.Exit(1);
        }
    }
}
