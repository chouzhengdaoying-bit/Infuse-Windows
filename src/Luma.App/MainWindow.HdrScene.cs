using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.DirectX;

namespace Luma.App;

public sealed partial class MainWindow
{
    // Production uses the display-calibrated FP16 scene. Local diagnostics can
    // still exercise the original renderer independently for regression checks.
    private readonly bool hdrSceneRequested = !StartupTrace.LocalQa || File.Exists(Path.Combine(AppContext.BaseDirectory,".hdr-scene-qa"));
    private bool hdrSceneFailed,hdrSceneFrameQueued,hdrSceneNeedsRaise,hdrScenePresentedEmpty;
    private bool HdrSceneRequested => hdrSceneRequested&&!hdrSceneFailed;
    private HdrUiSurface? hdrScene;
    private NativeVideoHost? hdrSceneWindow;
    private Microsoft.UI.Composition.Visual? hdrXamlVisual;
    private float hdrXamlOpacity;
    private CanvasRenderTarget? hdrSceneFrame;
    private HdrUiTreeRenderer? hdrSceneRenderer;
    private CanvasDevice? hdrSceneDevice;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? hdrSceneTimer;
    private FrameworkElement? hdrSceneRoot;
    private HdrDisplayProfile? hdrSceneProfile;
    private nint hdrSceneVideo;
    private bool hdrScenePreparing, hdrSceneDirty=true;
    private CancellationTokenSource? hdrSceneCancellation;
    private Task hdrSceneImageTask=Task.CompletedTask;
    private DateTimeOffset hdrSceneInput, hdrScenePrepared, hdrScenePainted;
    private DependencyObject? hdrSceneHover;
    private (int Width,int Height,float Dpi) hdrSceneSize;
    private long hdrSceneFrames;
    private double hdrSceneLastMilliseconds;
    private sealed record HdrPaintSample(double PrepareMs,double TreeMs,double CommitMs,int Primitives);
    private List<HdrPaintSample>? hdrPaintSamples;

    private void StartHdrScene()
    {
        if(!HdrSceneRequested||hdrSceneTimer!=null)return;
        hdrSceneCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        shell.LayoutUpdated+=OnHdrSceneLayout;
        shell.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler(OnHdrSceneInput),true);
        shell.AddHandler(UIElement.PointerMovedEvent,new PointerEventHandler(OnHdrScenePointerMoved),true);
        shell.AddHandler(UIElement.PointerReleasedEvent,new PointerEventHandler(OnHdrSceneInput),true);
        shell.AddHandler(UIElement.KeyDownEvent,new KeyEventHandler(OnHdrSceneKey),true);
        DisplayColorChanged+=OnHdrSceneDisplay;
        hdrSceneTimer=DispatcherQueue.CreateTimer();hdrSceneTimer.Interval=TimeSpan.FromMilliseconds(16);
        hdrSceneTimer.Tick+=OnHdrSceneTick;hdrSceneTimer.Start();
    }
    private void OnHdrSceneTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender,object args)
    {
        if(hdrSceneFrameQueued)return;hdrSceneFrameQueued=true;
        if(!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>{hdrSceneFrameQueued=false;PaintHdrScene();}))hdrSceneFrameQueued=false;
    }
    private void OnHdrSceneInput(object sender,PointerRoutedEventArgs args){hdrSceneInput=DateTimeOffset.UtcNow;hdrSceneDirty=true;}
    private void OnHdrScenePointerMoved(object sender,PointerRoutedEventArgs args)
    {
        var target=args.OriginalSource as DependencyObject;
        while(target!=null&&target is not Microsoft.UI.Xaml.Controls.Control)target=VisualTreeHelper.GetParent(target);
        if(ReferenceEquals(target,hdrSceneHover)&&!args.GetCurrentPoint(shell).Properties.IsLeftButtonPressed)return;
        hdrSceneHover=target;hdrSceneDirty=true;
    }
    private void OnHdrSceneKey(object sender,KeyRoutedEventArgs args){hdrSceneInput=DateTimeOffset.UtcNow;hdrSceneDirty=true;}
    private void OnHdrSceneLayout(object? sender,object args)=>hdrSceneDirty=true;
    private void OnHdrSceneDisplay(HdrDisplayProfile profile){hdrSceneDirty=true;}
    private void PaintHdrScene()
    {
        if(shutdownRunning||hdrSceneTimer==null||shell.ActualWidth<1||shell.ActualHeight<1)return;
        var now=DateTimeOffset.UtcNow;
        var root=playerOverlay??shell;
        var moving=now-hdrSceneInput<TimeSpan.FromMilliseconds(300)||!sceneSlide.IsCompleted||originRuns.Any()||glassNavigation?.IsOpticalMoving==true||openingPlayer||closingPlayer;
        var editing=Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(shell.XamlRoot) is Microsoft.UI.Xaml.Controls.TextBox;
        if(!hdrSceneDirty&&!moving&&ReferenceEquals(hdrSceneRoot,root)&&(!editing||now-hdrScenePainted<TimeSpan.FromMilliseconds(500)))return;
        try
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var device=UiCanvasDevice.Current;
            var dpi=(float)(96*(shell.XamlRoot?.RasterizationScale??1));
            var size=((int)Math.Ceiling(shell.ActualWidth*dpi/96),(int)Math.Ceiling(shell.ActualHeight*dpi/96),dpi);
            if(!ReferenceEquals(hdrSceneDevice,device))
            {
                if(hdrScenePreparing)return;
                ReleaseHdrSceneGraphics();hdrSceneDevice=device;
                // A render-only child keeps the FP16 scene above XAML while
                // HTTRANSPARENT passes real pointer input to its input island.
                // Replacing the parent HWND's top target would intercept that
                // island; placing it below the island hides it behind XAML.
                hdrSceneWindow=new(WinRT.Interop.WindowNative.GetWindowHandle(this),inputPassthrough:true);
                hdrSceneWindow.Resize(0,0,size.Item1,size.Item2);
                hdrScene=new(device,hdrSceneWindow.Handle,size.Item1,size.Item2,dpi);
                hdrSceneWindow.Show(true);hdrSceneNeedsRaise=true;
                if(hdrSceneVideo!=0)hdrScene.SetVideo(hdrSceneVideo);
            }
            if(hdrSceneSize!=size)
            {
                hdrSceneWindow!.Resize(0,0,size.Item1,size.Item2);
                hdrScene!.Resize(size.Item1,size.Item2,dpi);hdrSceneFrame?.Dispose();
                hdrSceneFrame=new(device,(float)shell.ActualWidth,(float)shell.ActualHeight,dpi,DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
                hdrScenePresentedEmpty=false;
                hdrSceneSize=size;
            }
            if(hdrSceneRenderer==null||hdrSceneProfile?.ReferenceWhiteNits!=displayColor.ReferenceWhiteNits)
            {
                // Never dispose an artwork cache while its asynchronous load
                // still owns it. A display update is applied on the next tick.
                if(hdrScenePreparing)return;
                hdrSceneRenderer?.Dispose();hdrSceneRenderer=new(device,(float)displayColor.ReferenceWhiteNits);hdrSceneProfile=displayColor;
                hdrScenePrepared=default;
            }
            hdrSceneRenderer.BackgroundExclusions.Clear();
            if(hdrSceneVideo!=0)
            {
                hdrSceneRenderer.ReleaseUnderlay();
                hdrSceneRenderer.BackgroundExclusions.Add(root);
                if(videoSurface!=null)hdrSceneRenderer.BackgroundExclusions.Add(videoSurface);
            }
            var prepareStarted=watch.Elapsed.TotalMilliseconds;
            if(!hdrScenePreparing&&hdrSceneDirty)hdrSceneImageTask=PrepareHdrSceneImagesAsync(root,hdrSceneRenderer,hdrSceneCancellation!.Token);
            var treeStarted=watch.Elapsed.TotalMilliseconds;
            hdrSceneRenderer.Render(hdrSceneFrame!,root);var commitStarted=watch.Elapsed.TotalMilliseconds;
            SaveHdrPreviewQa();
            // Hidden playback controls can still invalidate layout as their
            // time labels update. Clear the old UI once, then retain that empty
            // surface instead of repeatedly presenting transparent 4K frames.
            var empty=hdrSceneVideo!=0&&hdrSceneRenderer.Primitives==0;
            if(!empty||!hdrScenePresentedEmpty)
            {
                hdrScene!.Draw(hdrSceneFrame!);hdrSceneFrames++;
            }
            hdrScenePresentedEmpty=empty;
            if(hdrSceneNeedsRaise){hdrSceneWindow!.Raise();hdrSceneNeedsRaise=false;}
            if(hdrXamlVisual==null)
            {
                var visual=Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell);var parents=0;
                // Suppress the complete original rendering branch, including
                // its window backdrop. Leaving that ancestor visible lets a
                // Present-hook HUD survive outside the hidden content visual
                // and overlap the video HUD when video presentation pauses.
                while(visual.Parent is {} parent&&parents<64){visual=parent;parents++;}
                hdrXamlVisual=visual;hdrXamlOpacity=visual.Opacity;visual.Opacity=0;
                UiTheme.SetHdrGlass(true);
                StartupTrace.Mark("hdr-xaml-render-branch-hidden",new{parents});
            }
            if(watch.Elapsed.TotalMilliseconds>33.34)StartupTrace.Mark("hdr-scene-slow",new{prepareMs=treeStarted-prepareStarted,treeMs=commitStarted-treeStarted,commitMs=watch.Elapsed.TotalMilliseconds-commitStarted,primitives=hdrSceneRenderer.Primitives,size,route});
            hdrPaintSamples?.Add(new(treeStarted-prepareStarted,commitStarted-treeStarted,watch.Elapsed.TotalMilliseconds-commitStarted,hdrSceneRenderer.Primitives));
            hdrSceneRoot=root;hdrSceneDirty=false;hdrScenePainted=now;hdrSceneLastMilliseconds=watch.Elapsed.TotalMilliseconds;
        }
        catch(Exception ex)when(ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            StartupTrace.Mark("hdr-scene-failed",new{error=ex.Message,ex.HResult});hdrSceneFailed=true;_ = RecoverHdrSceneAsync();
        }
    }
    private async Task RecoverHdrSceneAsync()
    {
        var item=selected;var playing=playerOverlay!=null;
        await StopHdrSceneAsync();
        if(playing&&item!=null&&!shutdownRunning&&!closingPlayer&&selected?.Id==item.Id)await ControlAsync(()=>ReopenForDisplayAdapterAsync(item));
    }
    private async Task PrepareHdrSceneImagesAsync(FrameworkElement root,HdrUiTreeRenderer renderer,CancellationToken token)
    {
        hdrScenePreparing=true;
        try{if(await renderer.PrepareImagesAsync(root,token))hdrSceneDirty=true;hdrScenePrepared=DateTimeOffset.UtcNow;}
        catch(Exception ex)when(ex is OperationCanceledException or IOException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
        {StartupTrace.Mark("hdr-scene-artwork-unavailable",new{error=ex.GetType().Name});}
        finally{hdrScenePreparing=false;}
    }
    private void SetHdrSceneVideo(nint chain)
    {
        hdrSceneVideo=chain;hdrScene?.SetVideo(chain);hdrSceneDirty=true;hdrSceneInput=DateTimeOffset.UtcNow;
    }
    private object HdrSceneState()=>new{enabled=hdrScene!=null,frames=hdrSceneFrames,format="R16G16B16A16Float",display=displayColor,surfaceBytes=hdrScene?.SurfaceBytes??0,artworkBytes=hdrSceneRenderer?.ImageBytes??0,unsupported=hdrSceneRenderer?.Unsupported.ToArray()??[],primitives=hdrSceneRenderer?.Primitives??0,lastRenderMilliseconds=hdrSceneLastMilliseconds,videoAttached=hdrSceneVideo!=0};
    private void ReleaseHdrSceneGraphics()
    {
        UiTheme.SetHdrGlass(false,refresh:!shutdownRunning);
        if(hdrXamlVisual!=null){hdrXamlVisual.Opacity=hdrXamlOpacity;hdrXamlVisual=null;}
        hdrScene?.Dispose();hdrScene=null;hdrSceneWindow?.Dispose();hdrSceneWindow=null;hdrSceneFrame?.Dispose();hdrSceneFrame=null;
        hdrSceneRenderer?.Dispose();hdrSceneRenderer=null;hdrSceneSize=default;hdrSceneProfile=null;hdrSceneDevice=null;hdrScenePresentedEmpty=false;
    }
    private async Task StopHdrSceneAsync()
    {
        if(hdrSceneTimer!=null){hdrSceneTimer.Stop();hdrSceneTimer.Tick-=OnHdrSceneTick;hdrSceneTimer=null;}
        hdrSceneCancellation?.Cancel();shell.LayoutUpdated-=OnHdrSceneLayout;
        shell.RemoveHandler(UIElement.PointerPressedEvent,new PointerEventHandler(OnHdrSceneInput));
        shell.RemoveHandler(UIElement.PointerMovedEvent,new PointerEventHandler(OnHdrScenePointerMoved));
        shell.RemoveHandler(UIElement.PointerReleasedEvent,new PointerEventHandler(OnHdrSceneInput));
        shell.RemoveHandler(UIElement.KeyDownEvent,new KeyEventHandler(OnHdrSceneKey));
        DisplayColorChanged-=OnHdrSceneDisplay;
        // Detach video before the player releases its swap chain, and drain
        // asynchronous image work before disposing its device-bound cache.
        hdrScene?.SetVideo(0);hdrSceneVideo=0;
        await hdrSceneImageTask;ReleaseHdrSceneGraphics();hdrSceneRoot=null;
        hdrSceneCancellation?.Dispose();hdrSceneCancellation=null;
    }
}
