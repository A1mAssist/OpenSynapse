using System;
using System.Linq;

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

// Null fields leave that control alone, including when replaying a watts-only profile.
public struct IntelXtuSettings
{
    public bool? Pl2Enabled { get; set; }
    public decimal? WindowSeconds { get; set; }
    public int? OffsetMillivolts { get; set; }
}

public sealed class IntelXtuState
{
    public const int ManualMaximumWatts = 100;
    // Retain the old schema bounds so existing profiles load without being rewritten.
    public const int MaxLongWatts = 120;
    public const int MaxShortWatts = 160;
    public const int MinOffsetMillivolts = -100;
    public const int MaxWindowSeconds = 128;

    public decimal Pl1 { get; set; }
    public decimal Pl2 { get; set; }
    public decimal MinPl1 { get; set; }
    public decimal MaxPl1 { get; set; }
    public decimal MinPl2 { get; set; }
    public decimal MaxPl2 { get; set; }
    public bool Locked { get; set; }
    public bool CanSetPl2 { get; set; }
    public IntelXtuSettings Current { get; set; }
    public bool CanTogglePl2 { get; set; }
    public decimal[] Windows { get; set; } = [];
    public int[] Offsets { get; set; } = [];

    public bool Supports(IntelXtuSettings settings) =>
        (settings.Pl2Enabled is null || CanTogglePl2) &&
        (settings.WindowSeconds is not { } seconds || Windows.Contains(seconds)) &&
        (settings.OffsetMillivolts is not { } offset || Offsets.Contains(offset));

    public IntelXtuSettings Restorable => new()
    {
        Pl2Enabled = CanTogglePl2 ? Current.Pl2Enabled : null,
        WindowSeconds = Current.WindowSeconds is { } seconds && Windows.Contains(seconds) ? seconds : null,
        OffsetMillivolts = Current.OffsetMillivolts is { } mv && Offsets.Contains(mv) ? mv : null,
    };
}

public sealed class IntelXtuRequest
{
    public ushort ProductId { get; set; }
    public bool Monitor { get; set; }
    public bool Restore { get; set; }
    public decimal? Pl1 { get; set; }
    public decimal? Pl2 { get; set; }
    public IntelXtuSettings Settings { get; set; }
}
