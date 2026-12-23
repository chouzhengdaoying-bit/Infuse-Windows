using Luma.Core;
using Microsoft.UI.Composition;

namespace Luma.App;

internal static class AnimationCadence
{
    public static AnimationPerformanceMode Current { get; set; } = AnimationPerformanceMode.Balanced;
    public static bool Balanced => Current == AnimationPerformanceMode.Balanced;
    public static IEnumerable<double> Samples(double duration, int smoothSamples) =>
        AnimationPerformancePolicy.SampleTimes(duration, Balanced, smoothSamples);
    public static CompositionEasingFunction Easing(Compositor compositor)
    {
        if (!Balanced) return compositor.CreateLinearEasingFunction();
        // Hold each sampled frame until its next 1/60 s boundary, on the
        // composition thread. Never replace this with a UI-thread timer.
        var step = compositor.CreateStepEasingFunction(1);
        step.IsFinalStepSingleFrame = true;
        return step;
    }
}
