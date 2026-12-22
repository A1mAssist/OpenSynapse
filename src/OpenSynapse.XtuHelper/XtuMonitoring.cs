using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;

namespace OpenSynapse.XtuHelper;

internal static class XtuMonitoring
{
    public static void Run(Assembly sdk, dynamic library, JavaScriptSerializer json)
    {
        // SDK 7 implements Initialize explicitly (void); SDK 10 returns bool.
        void Initialize(string contract, object component)
        {
            var type = sdk.GetType("Intel.Overclocking.SDK." + contract, true);
            var result = type.GetMethod("Initialize").Invoke(component, null);
            if ((result ?? type.GetMethod("InitializeCheck").Invoke(component, null)) is not true)
                throw new InvalidOperationException("XTU monitoring initialization failed.");
        }

        Initialize("ServiceInfo.IServiceInfoLibrary", (object)library.SystemInfoLib);
        if (!library.PlatformCompatibilityCheck()) throw new InvalidOperationException("Incompatible XTU platform.");
        dynamic monitor = library.MonitoringLib;
        Initialize("Monitoring.IMonitoringLibrary", (object)monitor);
        var units = new Dictionary<uint, string>();
        foreach (dynamic item in monitor.GetAvailableMonitors()) units[item.Id] = item.Units ?? "";
        var ids = Assembly.Load(sdk.GetReferencedAssemblies().Single(a => a.Name == "XtuCommon"))
            .GetType("IronCity.Common.MonitorIdHelper", true);
        uint[] Cores(string property) => ((IEnumerable<uint>)ids.GetProperty(property).GetValue(null))
            .Where(units.ContainsKey).ToArray();
        var decoder = new XtuSensorDecoder(units, Cores("CoreFrequency"), Cores("ECoreFrequency"),
            Cores("CoreVoltage").Concat(Cores("ECoreVoltage")).ToArray(),
            Cores("CoreTemperature").Concat(Cores("ECoreTemperature")).ToArray());
        try
        {
            monitor.Start();
            var empty = 0;
            while (Console.ReadLine() == "sample")
            {
                // MonitorIsReady checks membership in this same sample dictionary.
                if (!monitor.IsRunning()) throw new IOException("XTU monitoring stopped.");
                var values = (IReadOnlyDictionary<uint, decimal>)monitor.GetValues();
                var data = decoder.Decode(values);
                if (data.HasReadings()) empty = 0;
                else if (++empty >= 3) throw new IOException("No usable XTU monitors.");
                Console.WriteLine(json.Serialize(empty == 0 ? data : null));
            }
        }
        finally { monitor.Stop(); }
    }
}
