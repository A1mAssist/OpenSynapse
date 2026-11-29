namespace OpenSynapse.Core.Profiles;

public sealed class MouseDynamicSensitivityProfile
{
    public bool Enabled { get; set; }
    public byte Mode { get; set; }
    public List<float>? CustomCurve { get; set; }

    public MouseDynamicSensitivityProfile Clone() => new()
    {
        Enabled = Enabled,
        Mode = Mode,
        CustomCurve = CustomCurve is null ? null : [.. CustomCurve],
    };

    public void Validate()
    {
        if (Mode > 3)
            throw new InvalidDataException("Mouse dynamic sensitivity mode must be Classic (0), Natural (1), Jump (2), or Custom (3).");
        if (Enabled && Mode == 3 && CustomCurve is null)
            throw new InvalidDataException("Enabled custom dynamic sensitivity requires a curve read from the device.");
        if (CustomCurve is not null &&
            (CustomCurve.Count != 250 || CustomCurve.Any(value => !float.IsFinite(value))))
            throw new InvalidDataException("Mouse dynamic sensitivity curves must contain exactly 250 finite float32 values.");
    }
}
