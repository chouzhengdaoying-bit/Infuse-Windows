namespace Luma.Core;

public enum AnimationPerformanceMode { Balanced, HighPerformance }

public static class AnimationPerformancePolicy
{
    // Built-in policy: power alone controls animation cadence. GPU selection
    // independently follows the physical display; legacy manual choices are inert.
    public static AnimationPerformanceMode Resolve(bool? pluggedIn) => pluggedIn == true
            ? AnimationPerformanceMode.HighPerformance : AnimationPerformanceMode.Balanced;

    // Keep duration and spring response intact. Balanced samples the same curve
    // at 60 Hz; High Performance leaves interpolation to the display compositor.
    public static IEnumerable<double> SampleTimes(double duration, bool balanced, int smoothSamples)
    {
        if (duration <= 0) throw new ArgumentOutOfRangeException(nameof(duration));
        if (smoothSamples < 1) throw new ArgumentOutOfRangeException(nameof(smoothSamples));
        if (balanced)
        {
            for (int frame = 0; frame * (1000.0 / 60) < duration; frame++) yield return frame * (1000.0 / 60);
            yield return duration;
        }
        else for (int frame = 0; frame <= smoothSamples; frame++) yield return frame * duration / smoothSamples;
    }

    public static double QuantizeTime(double time) => Math.Floor(Math.Max(0, time) * .06) / .06;

    public static float SceneProgress(double progress)
    {
        // Invert x for the existing cubic Bezier (.22,1),(.36,1).
        var lo = 0.0; var hi = 1.0;
        for (int i = 0; i < 18; i++)
        {
            var u = (lo + hi) * .5; var v = 1 - u;
            var x = 3 * v * v * u * .22 + 3 * v * u * u * .36 + u * u * u;
            if (x < progress) lo = u; else hi = u;
        }
        return progress <= 0 ? 0 : progress >= 1 ? 1 : (float)(1 - Math.Pow(1 - (lo + hi) * .5, 3));
    }
}
