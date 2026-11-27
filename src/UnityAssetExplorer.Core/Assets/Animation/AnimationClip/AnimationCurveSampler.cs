using System.Numerics;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>Evaluates Unity Hermite/weighted/stepped curves without repeatedly searching keys.</summary>
public static class AnimationCurveSampler
{
    public static Vector4 Evaluate(AnimationCurveData curve, float time)
    {
        if (curve.Keys.Count == 0) throw new InvalidDataException("Cannot evaluate an empty curve.");
        if (time <= curve.Keys[0].Time) return curve.Keys[0].Value;
        if (time >= curve.Keys[^1].Time) return curve.Keys[^1].Value;
        var lo = 0;
        var hi = curve.Keys.Count - 1;
        while (hi - lo > 1)
        {
            var mid = lo + (hi - lo) / 2;
            if (curve.Keys[mid].Time <= time) lo = mid; else hi = mid;
        }
        var left = curve.Keys[lo];
        var right = curve.Keys[hi];
        var duration = (double)right.Time - left.Time;
        var t = ((double)time - left.Time) / duration;
        if (curve.LinearSamples) return Vector4.Lerp(left.Value, right.Value, (float)t);
        var value = Vector4.Zero;
        for (var axis = 0; axis < curve.Dimension; axis++)
        {
            var a = left.Value[axis];
            var b = right.Value[axis];
            var outSlope = left.OutSlope[axis];
            var inSlope = right.InSlope[axis];
            if (float.IsInfinity(outSlope) || float.IsInfinity(inSlope)) { value[axis] = a; continue; }
            if ((left.WeightedMode & 2) != 0 || (right.WeightedMode & 1) != 0)
            {
                var w0 = (left.WeightedMode & 2) != 0 ? left.OutWeight[axis] : 1d / 3;
                var w1 = (right.WeightedMode & 1) != 0 ? right.InWeight[axis] : 1d / 3;
                // Solve the monotone Bezier time parameter by bisection to the precision of
                // double arithmetic, not a user-visible sample/keyframe/depth limit.
                var lower = 0d;
                var upper = 1d;
                var u = t;
                while (true)
                {
                    var x = Bezier(0, w0, 1 - w1, 1, u);
                    if (x < t) lower = u; else upper = u;
                    var next = (lower + upper) / 2;
                    if (next == u || next == lower || next == upper) break;
                    u = next;
                }
                value[axis] = (float)Bezier(a, a + outSlope * duration * w0,
                    b - inSlope * duration * w1, b, u);
            }
            else
            {
                var t2 = t * t;
                var t3 = t2 * t;
                value[axis] = (float)((2 * t3 - 3 * t2 + 1) * a + (t3 - 2 * t2 + t) * duration * outSlope +
                    (-2 * t3 + 3 * t2) * b + (t3 - t2) * duration * inSlope);
            }
        }
        return value;
    }

    private static double Bezier(double a, double b, double c, double d, double t)
    {
        var s = 1 - t;
        return s * s * s * a + 3 * s * s * t * b + 3 * s * t * t * c + t * t * t * d;
    }
}
