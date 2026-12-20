namespace OpenSynapse.Windows.Protocols;

/// <summary>A point on the dynamic sensitivity graph: input speed and output/input ratio.</summary>
public readonly record struct RazerDynamicSensitivityAnchor(float InputSpeed, float Ratio);

/// <summary>
/// Anchor representation of the custom dynamic sensitivity curve. X is input
/// speed 0..70 counts/ms and Y is the output/input ratio 0.2..6.0. The two
/// endpoints span the whole X axis; internal anchors stay ordered and distinct.
/// The 250-point sensor curve follows a monotone cubic through the anchors,
/// matching the smooth curve drawn by Synapse rather than straight segments.
/// </summary>
public sealed class RazerDynamicSensitivityAnchorCurve
{
    // Maximum ratio error at any of the 250 samples when an existing curve is
    // simplified into anchors. 0.001 is far below any visible or felt difference.
    public const float ExtractionTolerance = 0.001f;
    // One sample step at the end of the X axis keeps anchors distinguishable.
    public const float MinimumAnchorGap = RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum /
        (RazerDynamicSensitivityProtocol.CustomCurvePointCount - 1);

    private readonly List<RazerDynamicSensitivityAnchor> _anchors;

    private RazerDynamicSensitivityAnchorCurve(List<RazerDynamicSensitivityAnchor> anchors) => _anchors = anchors;

    public IReadOnlyList<RazerDynamicSensitivityAnchor> Anchors => _anchors;

    public int Count => _anchors.Count;

    public static RazerDynamicSensitivityAnchorCurve FromCurve(ReadOnlySpan<float> curve)
    {
        if (curve.Length != RazerDynamicSensitivityProtocol.CustomCurvePointCount)
            throw new ArgumentException("A dynamic sensitivity curve must contain 250 ratios.", nameof(curve));
        var ratios = new float[curve.Length];
        for (var index = 0; index < ratios.Length; index++)
        {
            if (!float.IsFinite(curve[index]))
                throw new ArgumentException("Dynamic sensitivity curve points must be finite.", nameof(curve));
            ratios[index] = ClampRatio(curve[index]);
        }

        var kept = new List<int> { 0, ratios.Length - 1 };
        var pending = new Stack<(int Start, int End)>();
        pending.Push((0, ratios.Length - 1));
        while (pending.Count > 0)
        {
            var (start, end) = pending.Pop();
            if (end - start <= 1) continue;
            var maxError = 0f;
            var split = -1;
            for (var index = start + 1; index < end; index++)
            {
                var expected = ratios[start] + (ratios[end] - ratios[start]) *
                    ((index - start) / (float)(end - start));
                var error = Math.Abs(ratios[index] - expected);
                if (error > maxError)
                {
                    maxError = error;
                    split = index;
                }
            }
            if (split >= 0 && maxError > ExtractionTolerance)
            {
                kept.Add(split);
                pending.Push((start, split));
                pending.Push((split, end));
            }
        }

        kept.Sort();
        var anchors = kept.Select(index => new RazerDynamicSensitivityAnchor(
            RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum * index / (ratios.Length - 1),
            ratios[index])).ToList();
        return new(anchors);
    }

    /// <summary>Rebuilds an exact anchor graph, for example one stored in a profile.</summary>
    public static RazerDynamicSensitivityAnchorCurve FromAnchors(IReadOnlyList<RazerDynamicSensitivityAnchor> anchors)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        if (anchors.Count < 2) throw new ArgumentException("A dynamic sensitivity curve needs two endpoints.", nameof(anchors));
        var list = new List<RazerDynamicSensitivityAnchor>(anchors.Count);
        for (var index = 0; index < anchors.Count; index++)
        {
            var anchor = anchors[index];
            if (!float.IsFinite(anchor.InputSpeed) || !float.IsFinite(anchor.Ratio) ||
                anchor.InputSpeed < 0 || anchor.InputSpeed > RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum ||
                anchor.Ratio < RazerDynamicSensitivityProtocol.CurveMinimumRatio ||
                anchor.Ratio > RazerDynamicSensitivityProtocol.CurveMaximumRatio)
                throw new ArgumentException("Dynamic sensitivity anchors are outside the supported range.", nameof(anchors));
            if (index == 0 && anchor.InputSpeed > 1e-4f)
                throw new ArgumentException("The first anchor must sit at zero input speed.", nameof(anchors));
            if (index > 0 && anchor.InputSpeed - anchors[index - 1].InputSpeed < MinimumAnchorGap - 1e-3f)
                throw new ArgumentException("Dynamic sensitivity anchors must be strictly increasing.", nameof(anchors));
            list.Add(anchor);
        }
        if (list[^1].InputSpeed < RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum - 1e-3f)
            throw new ArgumentException("The last anchor must reach the maximum input speed.", nameof(anchors));
        return new(list);
    }

    public RazerDynamicSensitivityAnchorCurve Clone() => new([.. _anchors]);

    /// <summary>Inserts a sorted internal anchor; returns its index or -1 when there is no room.</summary>
    public int AddAnchor(float inputSpeed, float ratio)
    {
        var speed = ClampSpeed(inputSpeed);
        var next = 1;
        while (next < _anchors.Count - 1 && _anchors[next].InputSpeed <= speed) next++;
        var minimum = _anchors[next - 1].InputSpeed + MinimumAnchorGap;
        var maximum = _anchors[next].InputSpeed - MinimumAnchorGap;
        if (minimum > maximum) return -1;
        speed = Math.Clamp(speed, minimum, maximum);
        _anchors.Insert(next, new(speed, ClampRatio(ratio)));
        return next;
    }

    /// <summary>
    /// Moves one anchor. Endpoints keep their X position; internal anchors stay
    /// between their neighbours so the list never needs reordering.
    /// </summary>
    public bool MoveAnchor(int index, float inputSpeed, float ratio)
    {
        if (index < 0 || index >= _anchors.Count) return false;
        var current = _anchors[index];
        var speed = current.InputSpeed;
        if (index > 0 && index < _anchors.Count - 1)
        {
            var minimum = _anchors[index - 1].InputSpeed + MinimumAnchorGap;
            var maximum = _anchors[index + 1].InputSpeed - MinimumAnchorGap;
            speed = minimum <= maximum ? Math.Clamp(ClampSpeed(inputSpeed), minimum, maximum) : current.InputSpeed;
        }
        var updated = new RazerDynamicSensitivityAnchor(speed, ClampRatio(ratio));
        if (updated == current) return false;
        _anchors[index] = updated;
        return true;
    }

    /// <summary>Removes an internal anchor; the two endpoints cannot be removed.</summary>
    public bool RemoveAnchor(int index)
    {
        if (index <= 0 || index >= _anchors.Count - 1) return false;
        _anchors.RemoveAt(index);
        return true;
    }

    /// <summary>Monotone-cubic samples the anchors into the 250 ratios sent to the device.</summary>
    public float[] ToCurve()
    {
        var curve = new float[RazerDynamicSensitivityProtocol.CustomCurvePointCount];
        var count = _anchors.Count;
        var x = new double[count];
        var y = new double[count];
        for (var index = 0; index < count; index++)
        {
            x[index] = _anchors[index].InputSpeed;
            y[index] = _anchors[index].Ratio;
        }
        var slope = new double[count - 1];
        var tangent = new double[count];
        for (var index = 0; index < slope.Length; index++)
            slope[index] = (y[index + 1] - y[index]) / (x[index + 1] - x[index]);
        tangent[0] = slope[0];
        tangent[^1] = slope[^1];
        for (var index = 1; index < count - 1; index++)
        {
            if (slope[index - 1] * slope[index] <= 0) continue;
            var before = x[index] - x[index - 1];
            var after = x[index + 1] - x[index];
            var first = 2 * after + before;
            var second = after + 2 * before;
            tangent[index] = (first + second) / (first / slope[index - 1] + second / slope[index]);
        }

        var segment = 0;
        for (var index = 0; index < curve.Length; index++)
        {
            var speed = (double)RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum * index / (curve.Length - 1);
            while (segment < count - 2 && speed > x[segment + 1]) segment++;
            var span = x[segment + 1] - x[segment];
            var t = Math.Clamp((speed - x[segment]) / span, 0, 1);
            var t2 = t * t;
            var t3 = t2 * t;
            var value = (2 * t3 - 3 * t2 + 1) * y[segment] +
                (t3 - 2 * t2 + t) * span * tangent[segment] +
                (-2 * t3 + 3 * t2) * y[segment + 1] +
                (t3 - t2) * span * tangent[segment + 1];
            curve[index] = ClampRatio((float)value);
        }
        return curve;
    }

    private static float ClampSpeed(float speed) =>
        Math.Clamp(speed, 0, RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum);

    private static float ClampRatio(float ratio) =>
        Math.Clamp(ratio, RazerDynamicSensitivityProtocol.CurveMinimumRatio, RazerDynamicSensitivityProtocol.CurveMaximumRatio);
}
