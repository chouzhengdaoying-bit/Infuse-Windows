using Luma.Core;
using Microsoft.UI.Xaml.Controls;

namespace Luma.App;

public sealed partial class MainWindow
{
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? animationEnvironmentTimer;
    private int animationRefreshRate = 60;
    private string animationTraceState = "";
    private bool displayGraphicsPending;
    private long displayGraphicsRevision;
    private void StartAnimationEnvironment()
    {
        StopAnimationEnvironment();
        animationEnvironmentTimer = DispatcherQueue.CreateTimer();
        animationEnvironmentTimer.Interval = TimeSpan.FromSeconds(2);
        animationEnvironmentTimer.Tick += OnAnimationEnvironmentTick;
        animationEnvironmentTimer.Start();
        Windows.System.Power.PowerManager.PowerSupplyStatusChanged += OnAnimationPowerChanged;
        RefreshAnimationEnvironment();
    }
    private void OnAnimationEnvironmentTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender,object args)=>RefreshAnimationEnvironment();
    private void OnAnimationPowerChanged(object? sender, object args) => DispatcherQueue.TryEnqueue(ApplyAnimationPerformance);
    private void RefreshAnimationEnvironment()
    {
        if (shutdownRunning||animationQaRunning) return;
        QueueDisplayHardwareProbe();
        try
        {
            SelectDisplayGraphics(ConnectedPlaybackAdapter());
            // Detached library surfaces can wait until playback and any
            // pending page transition have finished.
            if(displayGraphicsPending&&libraryReady&&playerOverlay==null&&!openingPlayer&&!closingPlayer&&!switchingPlayerGpu&&sceneSlide.IsCompleted&&glassNavigation?.IsOpticalMoving!=true)
            {RebindDisplayGraphics();displayGraphicsPending=false;}
        }
        catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or InvalidOperationException){StartupTrace.Mark("ui-display-device-unavailable",new{error=ex.Message,hresult=ex.HResult});}
        ApplyAnimationPerformance();
        QueueDisplayHdrStateUpdate();
    }
    private void SelectDisplayGraphics(Luma.Infrastructure.DisplayAdapter? output)
    {
        if(!UiCanvasDevice.Select(output))return;
        displayGraphicsRevision++;displayGraphicsPending=true;hdrSceneDirty=true;
    }
    private void ApplyAnimationPerformance()
    {
        if(animationQaRunning)return;
        var plugged = AnimationHardwareState.PluggedIn;
        AnimationCadence.Current = AnimationPerformancePolicy.Resolve(plugged);
        var traceState = $"{AnimationCadence.Current}/{plugged}/{animationRefreshRate}";
        if (traceState == animationTraceState) return;
        animationTraceState = traceState;
        StartupTrace.Mark("animation-policy", new { policy="built-in-power", resolved = AnimationCadence.Current.ToString(), pluggedIn = plugged, targetFps = AnimationCadence.Balanced ? 60 : animationRefreshRate });
    }
    private void StopAnimationEnvironment()
    {
        if(animationEnvironmentTimer!=null){animationEnvironmentTimer.Stop();animationEnvironmentTimer.Tick-=OnAnimationEnvironmentTick;animationEnvironmentTimer=null;}
        Windows.System.Power.PowerManager.PowerSupplyStatusChanged -= OnAnimationPowerChanged;
    }
    private void RebindDisplayGraphics()
    {
        // Change device-bound surfaces only. Rebuilding the page would reset
        // scroll, text input, selections and focus in the middle of a drag.
        ReleasePlayerGlass();
        UiTheme.RefreshDisplaySurfaces();
        glassNavigation?.RefreshDisplaySurface();
        libraryGlass?.Queue();
        detailGlass?.RefreshDisplaySurface();
        hdrSceneDirty=true;
        StartupTrace.Mark("ui-display-device-applied",new{adapter=ConnectedPlaybackAdapter()?.Name});
    }
}
