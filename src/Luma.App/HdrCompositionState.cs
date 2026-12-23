using Microsoft.UI.Xaml;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Luma.App;

// Mirror the same application-owned animation samples into the FP16 renderer.
// Composition property getters expose base values, not a running animation's
// sampled opacity/pose. No bitmap capture or pointer redirection is involved.
internal static class HdrCompositionState
{
    internal readonly record struct Pose(Matrix3x2? Matrix=null,float? Opacity=null);
    private static readonly ConditionalWeakTable<FrameworkElement,Func<Pose>> states=new();
    private sealed class Activity{internal int Count;}
    private static readonly ConditionalWeakTable<FrameworkElement,Activity> activities=new();
    internal static bool IsDynamic(FrameworkElement element)=>activities.TryGetValue(element,out var activity)&&activity.Count>0;
    internal static Action Dynamic(FrameworkElement element)
    {
        var activity=activities.GetValue(element,_=>new());activity.Count++;var stopped=false;
        return ()=>{if(stopped)return;stopped=true;activity.Count--;};
    }
    internal static void Register(FrameworkElement element,Func<Pose> sample){states.Remove(element);states.Add(element,sample);}
    internal static Pose Read(FrameworkElement element)=>states.TryGetValue(element,out var sample)?sample():default;
    internal static void Remove(FrameworkElement element)=>states.Remove(element);
    internal static void ReleaseAll(){states.Clear();activities.Clear();}
}
