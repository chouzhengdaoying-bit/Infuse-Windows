using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Numerics;
using System.Runtime.CompilerServices;
using Windows.Foundation;
using Luma.Core;

namespace Luma.App;

public sealed partial class MainWindow
{
    private sealed record MotionOrigin(WeakReference<FrameworkElement> Anchor,Rect Bounds,XamlRoot Root);
    private static MotionOrigin? invokedMotionOrigin;
    private readonly ConditionalWeakTable<FrameworkElement,MotionOrigin> popupMotionOrigins=new();
    private sealed record OriginRun(Action Finish);
    private readonly ConditionalWeakTable<FrameworkElement,OriginRun> originRuns=new();
    private readonly HashSet<Action> popupRetirements=[];
    private void FinishPlayerOriginMotions()
    {
        foreach(var retire in popupRetirements.ToArray())retire();
        foreach(var run in originRuns.ToArray())run.Value.Finish();
    }
    private sealed record PageOriginState(double ScrollOffset,string AnchorName);
    private readonly ConditionalWeakTable<FrameworkElement,PageOriginState> pageOriginStates=new();

    private void RememberPageOrigin(FrameworkElement page,FrameworkElement parent)
    {
        RememberPopupOrigin(page);
        var scroll=GlassDescendants(parent).OfType<ScrollViewer>().FirstOrDefault();
        var name=invokedMotionOrigin?.Anchor.TryGetTarget(out var source)==true?AutomationProperties.GetName(source):"";
        pageOriginStates.Add(page,new(scroll?.VerticalOffset??0,name));
    }
    private void RestorePageOrigin(FrameworkElement child,FrameworkElement parent)
    {
        if(!pageOriginStates.TryGetValue(child,out var state))return;
        GlassDescendants(parent).OfType<ScrollViewer>().FirstOrDefault()?.ChangeView(null,state.ScrollOffset,null,true);
        parent.UpdateLayout();
        if(state.AnchorName.Length==0)return;
        var anchor=GlassDescendants(parent).OfType<FrameworkElement>().FirstOrDefault(x=>AutomationProperties.GetName(x)==state.AnchorName);
        if(anchor!=null&&CaptureMotionOrigin(anchor) is {} origin){popupMotionOrigins.Remove(child);popupMotionOrigins.Add(child,origin);}
    }

    private static MotionOrigin? CaptureMotionOrigin(FrameworkElement anchor)
    {
        if(!PlayerGlassHostVisible(anchor)||anchor.XamlRoot==null)return null;
        return new(new(anchor),anchor.TransformToVisual(null).TransformBounds(new(0,0,anchor.ActualWidth,anchor.ActualHeight)),anchor.XamlRoot);
    }
    private void RememberPopupOrigin(FrameworkElement surface)
    {
        var origin=invokedMotionOrigin??(playerActionsGlass is {} anchor?CaptureMotionOrigin(anchor):null);
        if(origin!=null){popupMotionOrigins.Remove(surface);popupMotionOrigins.Add(surface,origin);}
    }
    private Action? StartOriginMotion(FrameworkElement surface,bool returning)
    {
        if(originRuns.TryGetValue(surface,out var preceding))preceding.Finish();
        if(!surface.IsLoaded||surface.ActualWidth<=0||surface.ActualHeight<=0||!popupMotionOrigins.TryGetValue(surface,out var saved)||saved.Root!=surface.XamlRoot)return null;
        var origin=saved.Bounds;
        if(saved.Anchor.TryGetTarget(out var anchor)&&CaptureMotionOrigin(anchor) is {} current&&current.Root==saved.Root)origin=current.Bounds;
        var target=surface.TransformToVisual(null).TransformBounds(new(0,0,surface.ActualWidth,surface.ActualHeight));
        var delta=new Vector3((float)(origin.X+origin.Width/2-target.X-target.Width/2),(float)(origin.Y+origin.Height/2-target.Y-target.Height/2),0);
        var collapsed=new Vector3((float)Math.Clamp(origin.Width/target.Width,.01,1),(float)Math.Clamp(origin.Height/target.Height,.01,1),1);
        var visual=ElementCompositionPreview.GetElementVisual(surface);var compositor=visual.Compositor;
        visual.CenterPoint=new((float)surface.ActualWidth/2,(float)surface.ActualHeight/2,0);
        var easing=AnimationCadence.Easing(compositor);var scale=compositor.CreateVector3KeyFrameAnimation();var opacity=compositor.CreateScalarKeyFrameAnimation();
        scale.Duration=opacity.Duration=TimeSpan.FromMilliseconds(180);
        foreach(var time in AnimationCadence.Samples(180,24))
        {
            var t=(float)(time/180);var progress=AnimationPerformancePolicy.SceneProgress(t);
            scale.InsertKeyFrame(t,Vector3.Lerp(returning?Vector3.One:collapsed,returning?collapsed:Vector3.One,progress),easing);
            opacity.InsertKeyFrame(t,returning?1-progress:progress,easing);
        }
        var hdrClock=System.Diagnostics.Stopwatch.StartNew();
        HdrCompositionState.Register(surface,()=>
        {
            var time=AnimationCadence.Balanced?AnimationPerformancePolicy.QuantizeTime(hdrClock.Elapsed.TotalMilliseconds):hdrClock.Elapsed.TotalMilliseconds;
            var progress=AnimationPerformancePolicy.SceneProgress(Math.Clamp(time/180,0,1));return new(Opacity:returning?1-progress:progress);
        });
        visual.StartAnimation("Scale",scale);visual.StartAnimation("Opacity",opacity);
        var move=StartPlayerMotion(surface,returning?Vector3.Zero:delta,returning?delta:Vector3.Zero,180);
        StartupTrace.Mark("player-origin-motion",new{returning,origin=new{origin.X,origin.Y,origin.Width,origin.Height},target=new{target.X,target.Y,target.Width,target.Height},delta,collapsed});
        var completed=false;
        void Finish(){if(completed)return;completed=true;move();HdrCompositionState.Remove(surface);visual.StopAnimation("Scale");visual.StopAnimation("Opacity");visual.Scale=Vector3.One;visual.Opacity=1;surface.Translation=Vector3.Zero;scale.Dispose();opacity.Dispose();easing.Dispose();originRuns.Remove(surface);}
        originRuns.Add(surface,new(Finish));return Finish;
    }
    private bool ClosePopupToOrigin(FrameworkElement surface,Action remove)
    {
        if(closingPlayer||shutdownRunning||!preferences.GetToggle("页面切换动画",true))return false;
        var finish=StartOriginMotion(surface,true);if(finish==null)return false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var done = false;
        void OnRendering(object? sender, object args)
        {
            if (clock.ElapsedMilliseconds >= 180) Retire();
        }
        void Retire()
        {
            if (done) return;
            done = true;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
            popupRetirements.Remove(Retire);
            finish();
            remove();
        }

        popupRetirements.Add(Retire);
        surface.IsHitTestVisible = false;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
        _ = CompleteWhenOccludedAsync();
        return true;

        // Rendering can stop when minimized. Retire on the UI thread in either case.
        async Task CompleteWhenOccludedAsync()
        {
            try { await Task.Delay(180, lifetime.Token); }
            catch (OperationCanceledException) { }
            finally { Retire(); }
        }
    }
}
