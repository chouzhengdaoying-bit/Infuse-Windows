using Luma.Core;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Luma.App;

public sealed partial class MainWindow
{
    private static readonly bool sceneInputTrace=File.Exists(Path.Combine(AppContext.BaseDirectory,".input-qa"));
    private bool buildingScene;
    private Action? finishSceneSlide;
    private Task sceneSlide = Task.CompletedTask;

    private void CancelSceneSlide() => finishSceneSlide?.Invoke();

    private void OpenDetail(MediaItem item, double offset = 0)
    {
        CacheNavigationPage();SwitchScene(() => {if(!RestoreDetachedDetail(item,offset))DrawDetail(item,offset);}, true);
    }

    private void SwitchScene(Action build, bool forward)
    {
        CancelSceneSlide();
        if (!preferences.GetToggle("页面切换动画",true) || pageHost.Children.Count == 0)
        { build(); return; }
        // Retain the outgoing elements for one transition, without a bitmap
        // readback or another layout-sized glass layer. They cannot take input.
        var outgoing = new Grid { Background = shell.Background, IsHitTestVisible = false };
        while (pageHost.Children.Count > 0)
        {
            var child = pageHost.Children[0];
            pageHost.Children.RemoveAt(0); outgoing.Children.Add(child);
        }
        shell.Children.Insert(shell.Children.IndexOf(pageHost)+(forward?0:1), outgoing);
        try
        {
            buildingScene = true; build();
            SlideScene(pageHost, outgoing, forward, () => {shell.Children.Remove(outgoing);outgoing.Children.Clear();});
        }
        catch { shell.Children.Remove(outgoing);outgoing.Children.Clear();throw; }
        finally { buildingScene = false; }
    }

    private void SlideScene(FrameworkElement incoming, FrameworkElement outgoing, bool forward, Action complete)
    {
        CancelSceneSlide();
        if (!preferences.GetToggle("页面切换动画",true) || shell.ActualWidth < 1)
        { complete(); sceneSlide = Task.CompletedTask; return; }
        var width = (float)shell.ActualWidth;
        var duration = forward ? 240 : 210;
        var front = forward ? incoming : outgoing;
        var back = forward ? outgoing : incoming;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sceneSlide = ready.Task;
        CompositionScopedBatch? batch=null;
        // Native video / presenter changes can delay the compositor's batch
        // notification well beyond its animation. Release the inert outgoing
        // scene after the duration plus one frame rather than waiting on it.
        var deadline = DispatcherQueue.CreateTimer();
        deadline.Interval = TimeSpan.FromMilliseconds(100);
        deadline.IsRepeating = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var frames=AnimationFrameProbe.Start(forward?"scene-forward":"scene-return");
        AnimationFrameProbe? motionFrames=null;
        void OnFrame(object? sender,object args){frames?.Frame(args);motionFrames?.Frame(args);}
        if(frames!=null)CompositionTarget.Rendering+=OnFrame;
        var trace = sceneInputTrace;
        if(trace)File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"input-debug.txt"),$"scene-start forward={forward} width={width}\n");
        var done = false;var motionStarted=false;var stagingFrames=0;
        var stopHdrFront=HdrCompositionState.Dynamic(front);var stopHdrBack=HdrCompositionState.Dynamic(back);
        Vector3KeyFrameAnimation? frontAnimation=null,backAnimation=null;
        var ease = compositor.CreateCubicBezierEasingFunction(new(.22f, 1), new(.36f, 1));
        var frameEase = AnimationCadence.Balanced?AnimationCadence.Easing(compositor):null;
        void Finish()
        {
            if (done) return; done = true;
            stopHdrFront();stopHdrBack();
            deadline.Stop();deadline.Tick-=OnDeadline;
            if(batch!=null)batch.Completed-=OnBatchCompleted;
            CompositionTarget.Rendering-=OnStagingFrame;
            if(frames!=null){CompositionTarget.Rendering-=OnFrame;frames.Dispose();}
            motionFrames?.Dispose();
            finishSceneSlide = null;
            if(frontAnimation!=null)front.StopAnimation(frontAnimation);
            if(backAnimation!=null)back.StopAnimation(backAnimation);
            front.Translation = back.Translation = Vector3.Zero;
            try{complete();}
            finally
            {
                frontAnimation?.Dispose();backAnimation?.Dispose();frameEase?.Dispose();ease.Dispose();batch?.Dispose();
                ready.TrySetResult();
            }
            refreshVisibleCastPortraits?.Invoke();
            if(trace)File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"input-debug.txt"),$"scene-end forward={forward} milliseconds={clock.Elapsed.TotalMilliseconds:F2}\n");
        }
        finishSceneSlide = Finish;
        Vector3KeyFrameAnimation Move(FrameworkElement element, float from, float to)
        {
            element.Translation = new(from, 0, 0);
            var animation = compositor.CreateVector3KeyFrameAnimation();
            animation.Target = "Translation";
            animation.Duration = TimeSpan.FromMilliseconds(duration);
            if(AnimationCadence.Balanced)
            {
                foreach(var time in AnimationCadence.Samples(duration,1))
                {
                    var progress=(float)(time/duration);
                    animation.InsertKeyFrame(progress,new(from+(to-from)*AnimationPerformancePolicy.SceneProgress(progress),0,0),frameEase);
                }
            }
            else
            {
                animation.InsertKeyFrame(0, new(from, 0, 0));
                animation.InsertKeyFrame(1, new(to, 0, 0), ease);
            }
            element.StartAnimation(animation);
            return animation;
        }
        void StartMotion()
        {
            if(done||motionStarted)return;motionStarted=true;
            CompositionTarget.Rendering-=OnStagingFrame;
            StartupTrace.RecordDuration("scene-ready-before-motion",clock.Elapsed.TotalMilliseconds);
            motionFrames=AnimationFrameProbe.Start(forward?"scene-motion-forward":"scene-motion-return");
            batch=compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed+=OnBatchCompleted;
            frontAnimation=Move(front, forward ? width : 0, forward ? 0 : width);
            backAnimation=Move(back, forward ? 0 : -width * .28f, forward ? -width * .28f : 0);
            batch.End();
            deadline.Stop();deadline.Interval=TimeSpan.FromMilliseconds(duration+20);deadline.Start();
        }
        void OnStagingFrame(object? sender,object args)
        {
            // The first Rendering notification can still carry the timestamp
            // from before the new tree was built. Let its first layout/render
            // commit finish before starting the compositor's motion clock.
            if(++stagingFrames>=2)StartMotion();
        }
        front.Translation=new(forward?width:0,0,0);
        back.Translation=new(forward?0:-width*.28f,0,0);
        CompositionTarget.Rendering+=OnStagingFrame;
        void OnDeadline(Microsoft.UI.Dispatching.DispatcherQueueTimer sender,object args){if(motionStarted)Finish();else StartMotion();}
        void OnBatchCompleted(object sender,CompositionBatchCompletedEventArgs args)=>DispatcherQueue.TryEnqueue(Finish);
        deadline.Tick += OnDeadline;
        deadline.Start();
    }

    private void SlideIntoPlayer(Grid stage)
    {
        pageHost.Visibility = Visibility.Visible;
        SlideScene(stage, pageHost, true, () =>
        {
            if (ReferenceEquals(stage, playerOverlay)) pageHost.Visibility = Visibility.Collapsed;
        });
    }

    private Grid PlayerExitFrame()
    {
        // The latest frame already used by player glass costs no extra capture
        // or decode. Engine teardown waits until this inert page has slid out.
        var page = new Grid { Background = UiTheme.Raw("#000000"), IsHitTestVisible = false };
        if (glassPixels is { } frame)
        {
            var bitmap = new WriteableBitmap(frame.Width, frame.Height);
            using var pixels = bitmap.PixelBuffer.AsStream(); pixels.Write(frame.Bgra);
            bitmap.Invalidate();
            page.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Uniform, IsHitTestVisible = false });
        }
        return page;
    }
}
