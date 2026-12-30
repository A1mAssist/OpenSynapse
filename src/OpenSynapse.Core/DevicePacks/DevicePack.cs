namespace OpenSynapse.Core.DevicePacks;

/// <summary>Declared model and capabilities, not permission to access an endpoint.</summary>
public sealed record DevicePack(
    string Id,
    string Name,
    Version Version,
    string ProtocolId,
    int ProtocolMajor,
    IReadOnlyList<PackMatch> Matches,
    PackCapabilities Capabilities,
    IOfflineMouseProtocol? OfflineProtocol = null)
{
    internal IOfflineKeyboardProtocol? Keyboard { get; init; }
    public Devices.DeviceCategory Category => Keyboard is null ? Devices.DeviceCategory.Mouse : Devices.DeviceCategory.Keyboard;
    public bool IsOfflineProtocol => OfflineProtocol is not null || Keyboard is not null;
    public bool FromCatalog { get; internal init; }
    internal byte[]? Archive { get; init; }
    public PackPresentation Presentation { get; internal init; } = new();
    public string DisplayName(string language) => Presentation.Translate(language, "name", Name);
    public IReadOnlyList<PackFixture> Fixtures { get; internal init; } = [];
    public IReadOnlyList<PackView> Views { get; internal init; } = [];
    public PackLighting? Lighting { get; internal init; }
    internal Dictionary<string, string> Template { get; init; } = [];
    public IEnumerable<string> ChangesFrom(DevicePack previous) => Template.Keys.Union(previous.Template.Keys)
        .Where(key => Template.GetValueOrDefault(key) != previous.Template.GetValueOrDefault(key))
        .Select(key => $"{key}: {previous.Template.GetValueOrDefault(key, "—")} → {Template.GetValueOrDefault(key, "—")}");
}

public sealed record PackMatch(
    string Transport,
    string? Model = null,
    ushort VendorId = 0,
    ushort ProductId = 0,
    ushort UsagePage = 0,
    ushort Usage = 0,
    ushort FeatureReportLength = 0,
    byte ReportId = 0,
    byte? InterfaceNumber = null);

public enum PackStageSwitch { None, WriteTable, DedicatedCommand, TableThenCurrent }
public enum PackBatteryUnit { None, Percent, Level }
public enum PackChargeLevel { Critical, Low, Medium, High, Full }

/// <summary>Replays a bounded sequence against in-memory replies only. Never an endpoint permission.</summary>
public interface IOfflineMouseProtocol
{
    PackMouseState Replay(Func<byte[], byte[]> reply);

    internal byte[][] Encode(PackJson action, Func<byte[], byte[]> reply) => throw action.Error("unsupported-operation");
    internal void VerifyDpiWrite(PackJson dpi, Func<byte[], byte[]> reply) => throw dpi.Error("unsupported-operation");
}

public sealed record PackKeyboardState(int? Profile = null, int? Percent = null, bool? Charging = null,
    int? ViaVersion = null, int? Layers = null, PackKeyReading[]? Keys = null);

public sealed record PackKeyReading(byte Layer, byte Row, byte Column, ushort Code);

internal interface IOfflineKeyboardProtocol
{
    PackKeyboardState Replay(Func<byte[], byte[]> reply);
    byte[] Encode(PackJson action, Func<byte[], byte[]> reply);
}

public sealed record PackMouseState(
    int? BatteryPercent = null,
    bool? Charging = null,
    PackStageTable? Stages = null,
    int? PollingRate = null,
    (int X, int Y)? CurrentDpi = null,
    PackChargeLevel? ChargeLevel = null,
    int? Slot = null)
{
    public bool HasBatteryReading => BatteryPercent.HasValue || ChargeLevel.HasValue;
}

public sealed record PackCapabilities(
    PackBatteryUnit BatteryUnit,
    PackDpiRange? Stages,
    PackStageSwitch StageSwitch,
    bool PollingRate,
    IReadOnlyList<int> PollingRates,
    PackDpiLimits? CurrentDpi = null)
{
    public bool Battery => BatteryUnit != PackBatteryUnit.None;
    public bool EncodeCurrentDpi { get; internal init; }
    public PackDpiLimits? WriteDpi { get; init; }
    public bool VolatileDpi { get; init; }
    public bool WriteTable => StageSwitch is PackStageSwitch.WriteTable or PackStageSwitch.TableThenCurrent;
    public bool CanSwitchStage => WriteTable || StageSwitch == PackStageSwitch.DedicatedCommand;
}

public record PackDpiLimits(int MinDpi, int MaxDpi, int StepDpi, bool IndependentAxes)
{
    public bool Accepts(int x, int y) => (IndependentAxes || x == y) && Valid(x) && Valid(y);
    private bool Valid(int value) => value >= MinDpi && value <= MaxDpi && (value - MinDpi) % StepDpi == 0;
}

public sealed record PackDpiRange(
    int MinCount,
    int MaxCount,
    int MinDpi,
    int MaxDpi,
    int StepDpi,
    bool IndependentAxes) : PackDpiLimits(MinDpi, MaxDpi, StepDpi, IndependentAxes);

public sealed record InstalledDevicePack(DevicePack Pack, bool Enabled, Version? PreviousVersion)
{
    public bool Revoked { get; internal init; }
}
