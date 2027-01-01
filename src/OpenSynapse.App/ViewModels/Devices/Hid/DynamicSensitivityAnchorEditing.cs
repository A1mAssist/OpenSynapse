using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private IReadOnlyList<RazerDynamicSensitivityAnchor>? _dynamicSensitivityAnchors;

    public IReadOnlyList<RazerDynamicSensitivityAnchor>? DynamicSensitivityAnchors => _dynamicSensitivityAnchors;

    public void UpdateDynamicSensitivityCurve(
        IReadOnlyList<float> curve, IReadOnlyList<RazerDynamicSensitivityAnchor>? anchors = null)
    {
        if (curve.Count != RazerDynamicSensitivityProtocol.CustomCurvePointCount)
            throw new ArgumentException("A dynamic sensitivity curve must contain 250 points.", nameof(curve));
        var copy = curve.ToArray();
        foreach (var point in copy)
        {
            if (!float.IsFinite(point) || point < RazerDynamicSensitivityProtocol.CurveMinimumRatio ||
                point > RazerDynamicSensitivityProtocol.CurveMaximumRatio)
                throw new ArgumentOutOfRangeException(nameof(curve),
                    FormattableString.Invariant(
                        $"Dynamic sensitivity curve points must stay between {RazerDynamicSensitivityProtocol.CurveMinimumRatio:0.0#} and {RazerDynamicSensitivityProtocol.CurveMaximumRatio:0.0#}."));
        }
        var model = AnchorsOf(anchors);
        if (model is null) model = RazerDynamicSensitivityAnchorCurve.FromCurve(copy);
        var sampled = model.ToCurve();
        for (var index = 0; index < copy.Length; index++)
        {
            if (Math.Abs(sampled[index] - copy[index]) <= 0.002f) continue;
            model = RazerDynamicSensitivityAnchorCurve.FromCurve(copy);
            break;
        }
        _dynamicSensitivityCurve = copy;
        _dynamicSensitivityAnchors = model.Anchors.ToArray();
        NotifyDynamicSensitivityChanged();
    }

    private void ResolveDynamicSensitivityAnchorsFromProfile(float[]? curve)
    {
        var saved = ReadProfile(settings => settings.Viper.DynamicSensitivity);
        _dynamicSensitivityAnchors = ResolveDynamicSensitivityAnchors(saved, curve);
    }

    private List<MouseDynamicSensitivityPoint>? DynamicSensitivityAnchorProfile() =>
        _dynamicSensitivityAnchors?.Select(anchor => new MouseDynamicSensitivityPoint
        {
            InputSpeed = anchor.InputSpeed, Ratio = anchor.Ratio,
        }).ToList();

    private static RazerDynamicSensitivityAnchorCurve? AnchorsOf(IReadOnlyList<RazerDynamicSensitivityAnchor>? anchors)
    {
        if (anchors is not { Count: >= 2 }) return null;
        try { return RazerDynamicSensitivityAnchorCurve.FromAnchors(anchors); }
        catch (ArgumentException) { return null; }
    }

    private static IReadOnlyList<RazerDynamicSensitivityAnchor>? AnchorsFromCurve(float[]? curve) =>
        curve is { Length: RazerDynamicSensitivityProtocol.CustomCurvePointCount }
            ? RazerDynamicSensitivityAnchorCurve.FromCurve(curve).Anchors.ToArray()
            : null;

    private static IReadOnlyList<RazerDynamicSensitivityAnchor>? ResolveDynamicSensitivityAnchors(
        MouseDynamicSensitivityProfile? saved, float[]? curve)
    {
        if (curve is not { Length: RazerDynamicSensitivityProtocol.CustomCurvePointCount }) return null;
        if (saved?.Anchors is { Count: >= 2 } stored)
        {
            var anchors = stored
                .Select(point => new RazerDynamicSensitivityAnchor(point.InputSpeed, point.Ratio))
                .ToArray();
            var model = AnchorsOf(anchors);
            if (model is not null)
            {
                var sampled = model.ToCurve();
                var matches = true;
                for (var index = 0; index < curve.Length; index++)
                {
                    if (Math.Abs(sampled[index] - curve[index]) <= 0.002f) continue;
                    matches = false;
                    break;
                }
                if (matches) return anchors;
            }
        }
        return AnchorsFromCurve(curve);
    }
}
