using System;

namespace OpenSynapse.Core.Devices;

// Linked into the .NET Framework SDK host. Never accept an SDK path or control ID from IPC.
public sealed class IntelXtuPlatform
{
    private IntelXtuPlatform(string xtu, string component, string sdk)
    {
        XtuVersion = xtu;
        ComponentVersion = component;
        SdkVersion = sdk;
    }

    public string XtuVersion { get; }
    public string ComponentVersion { get; }
    public string SdkVersion { get; }
    public bool PerCore => SdkVersion.StartsWith("10.", StringComparison.Ordinal);
    public string ServiceName => PerCore ? "XtuService" : "XTU3SERVICE";

    public static IntelXtuPlatform? For(ushort productId) => productId switch
    {
        0x029F or 0x02A0 or 0x02B7 or 0x02B8 => new("1.0.5.3", "1.0.2.0", "7.13.0.38"),
        0x02C7 => new("1.0.7.0", "1.0.3.0", "10.0.0.44"),
        0x02E1 => new("1.0.8.0", "1.0.4.0", "10.0.1.35"),
        _ => null,
    };
}

public sealed class IntelXtuRequest
{
    public ushort ProductId { get; set; }
    public bool Monitor { get; set; }
}
