namespace OpenSynapse.Core.Profiles;

/// <summary>A Synapse custom-curve anchor: input speed and output/input ratio.</summary>
public sealed class MouseDynamicSensitivityPoint
{
    public float InputSpeed { get; set; }
    public float Ratio { get; set; }

    public MouseDynamicSensitivityPoint Clone() => new() { InputSpeed = InputSpeed, Ratio = Ratio };
}

public sealed class MouseDynamicSensitivityProfile
{
    public bool Enabled { get; set; }
    public byte Mode { get; set; }
    public List<float>? CustomCurve { get; set; }
    // Synapse stores the editor graph points separately from the sampled 250-point table.
    // Keeping them avoids reconstructing a smooth curve as dozens of inferred anchors.
    public List<MouseDynamicSensitivityPoint>? Anchors { get; set; }

    public MouseDynamicSensitivityProfile Clone() => new()
    {
        Enabled = Enabled,
        Mode = Mode,
        CustomCurve = CustomCurve is null ? null : [.. CustomCurve],
        Anchors = Anchors is null ? null : Anchors.Select(point => point.Clone()).ToList(),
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
        if (Anchors is not null)
        {
            if (Anchors.Count is < 2 or > 64)
                throw new InvalidDataException("Mouse dynamic sensitivity anchors must contain 2..64 graph points.");
            var previous = float.NegativeInfinity;
            foreach (var anchor in Anchors)
            {
                if (anchor is null || !float.IsFinite(anchor.InputSpeed) || !float.IsFinite(anchor.Ratio) ||
                    anchor.InputSpeed < 0 || anchor.Ratio <= 0)
                    throw new InvalidDataException("Mouse dynamic sensitivity anchors must be finite non-negative points.");
                if (anchor.InputSpeed <= previous)
                    throw new InvalidDataException("Mouse dynamic sensitivity anchors must be ordered by input speed.");
                previous = anchor.InputSpeed;
            }
        }
    }
}
