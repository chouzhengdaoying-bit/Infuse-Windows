using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Numerics;
using Windows.Foundation;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics.DirectX;
using Luma.Infrastructure;

namespace Luma.App;
public sealed partial class MainWindow
{
    private CompositionDrawingSurface? glassFrame;
    private CompositionGraphicsDevice? glassGraphics;
    private CanvasBitmap? glassBitmap;
    private CanvasDevice? glassDevice;
    private Size glassFrameSize;
    private bool glassFrameBusy;
    private long glassFrameGeneration;
    private DateTimeOffset lastGlassFrame;
    private bool glassRendering;
    private double lastGlassCaptureMilliseconds;
    private long glassFrameSamples;
    private GpuGlassRegion[] directGlassRegions=[];
    private bool DirectVideoGlass=>Engine.SupportsGpuGlass&&(!StartupTrace.LocalQa||Environment.GetEnvironmentVariable("WINFUSE_QA_DIRECT_GLASS")!="0");
    private void UpdateDirectVideoGlass()
    {
        if(playerOverlay==null||videoPanel==null)return;
        var scale=(float)(playerOverlay.XamlRoot?.RasterizationScale??1);
        var regions=new List<GpuGlassRegion>();
        foreach(var reference in playerGlassBrushes)
        {
            if(!reference.Brush.TryGetTarget(out var brush)||!reference.Host.TryGetTarget(out var host)||!PlayerGlassHostVisible(host))continue;
            if(playerDevicePanel!=null&&ReferenceEquals(playerMenu,playerDevicePanel)&&!HasDevicePanelAncestor(host))continue;
            var area=host.TransformToVisual(videoPanel).TransformBounds(new Rect(0,0,host.ActualWidth,host.ActualHeight));
            var radius=host is Microsoft.UI.Xaml.Controls.Border b?b.CornerRadius.TopLeft:host is Microsoft.UI.Xaml.Controls.Control c?c.CornerRadius.TopLeft:host is Microsoft.UI.Xaml.Controls.Grid g?g.CornerRadius.TopLeft:0;
            var optics=brush.DirectOptics;brush.SetDirectVideo(true);
            var shapeScale=(float)Math.Min(area.Width/host.ActualWidth,area.Height/host.ActualHeight);
            regions.Add(new((float)area.X*scale,(float)area.Y*scale,(float)area.Width*scale,(float)area.Height*scale,(float)radius*scale*shapeScale,optics.Depth*scale*shapeScale,optics.Spread*scale*shapeScale,optics.Blur*scale*shapeScale,optics.Readability,GlassMaterialProfile.ContactWidth*scale*shapeScale));
            if(regions.Count==48)break;
        }
        var next=regions.ToArray();if(next.AsSpan().SequenceEqual(directGlassRegions))return;
        if(!Engine.SetGpuGlassRegions(next))return;
        directGlassRegions=next;
        StartupTrace.Mark("player-gpu-glass-regions",new{count=next.Length,readback=false});
        if(player.Snapshot.State==Luma.Core.PlaybackState.Paused)_=Engine.SetAsync("video-pan-x",Engine.Read("video-pan-x")??"0");
    }
    private void StartPlayerGlassRendering()
    {
        if(glassRendering)return;glassRendering=true;CompositionTarget.Rendering+=OnPlayerGlassRendering;
    }
    private void StopPlayerGlassRendering()
    {
        if(!glassRendering)return;glassRendering=false;CompositionTarget.Rendering-=OnPlayerGlassRendering;
    }
    private void OnPlayerGlassRendering(object? sender,object args)
    {
        if(openingPlayer||closingPlayer||shutdownRunning||playerOverlay==null||glassFrameBusy||Engine.IsSeekingObserved)return;
        if(DirectVideoGlass){UpdateDirectVideoGlass();return;}
        if(!playerGlassBrushes.Any(reference=>reference.Host.TryGetTarget(out var host)&&PlayerGlassHostVisible(host)))return;
        if(toast==null&&playbackInfo==null&&playerChrome?.Visibility!=Visibility.Visible&&playerMenu==null&&playerAdvanced==null)return;
        if(!NeedsGlassFrame(player.Snapshot))return;
        var fps=Engine.ObservedDiagnostics.SourceFps;
        var interval=TimeSpan.FromSeconds(1/Math.Clamp(fps>0?fps:30,24,60));
        if(DateTimeOffset.UtcNow-lastGlassFrame>=interval)_=UpdateGlassFrameAsync();
    }
    private double lastGlassPosition=-1;
    private Size lastGlassViewport;
    private VideoFrame? glassPixels;
    private long glassPaintRevision;
    private bool NeedsGlassFrame(Luma.Core.PlaybackSnapshot snapshot)=>
        snapshot.State!=Luma.Core.PlaybackState.Paused||Math.Abs(snapshot.Position.TotalSeconds-lastGlassPosition)>.02||
        playerOverlay!=null&&lastGlassViewport!=new Size(playerOverlay.ActualWidth,playerOverlay.ActualHeight);
    private async Task UpdateGlassFrameAsync()
    {
        if(glassFrameBusy||closingPlayer||shutdownRunning||playerOverlay==null)return;
        using var renderWork=GlassRenderWork.TryBegin();if(renderWork==null)return;
        glassFrameBusy=true;lastGlassFrame=DateTimeOffset.UtcNow;var stage=playerOverlay;var generation=glassFrameGeneration;
        var position=player.Snapshot.Position.TotalSeconds;var viewport=new Size(stage.ActualWidth,stage.ActualHeight);
        try
        {
            var sample=System.Diagnostics.Stopwatch.StartNew();
            var frame=await Task.Run(()=>Engine.CaptureFrame(640));
            if(generation!=glassFrameGeneration||closingPlayer||shutdownRunning||!ReferenceEquals(stage,playerOverlay))return;
            glassPixels=frame;
            lastGlassPosition=position;lastGlassViewport=viewport;
            var device=UiCanvasDevice.Current;
            if(!ReferenceEquals(device,glassDevice))
            {
                foreach(var reference in playerGlassBrushes)if(reference.Brush.TryGetTarget(out var brush))brush.ReleaseVideo();
                glassBitmap?.Dispose();glassBitmap=null;glassFrame?.Dispose();glassFrame=null;glassGraphics?.Dispose();glassGraphics=null;glassFrameSize=default;
                glassDevice=device;
            }
            glassGraphics??=CanvasComposition.CreateCompositionGraphicsDevice(ElementCompositionPreview.GetElementVisual(stage).Compositor,device);
            var size=new Size(frame.Width,frame.Height);
            glassFrame??=glassGraphics.CreateDrawingSurface(size,Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized,Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
            if(glassFrameSize!=size)CanvasComposition.Resize(glassFrame,size);
            glassFrameSize=size;
            if(glassBitmap==null||glassBitmap.SizeInPixels.Width!=frame.Width||glassBitmap.SizeInPixels.Height!=frame.Height)
            {glassBitmap?.Dispose();glassBitmap=CanvasBitmap.CreateFromBytes(device,frame.Bgra,frame.Width,frame.Height,DirectXPixelFormat.B8G8R8A8UIntNormalized);}
            else glassBitmap.SetPixelBytes(frame.Bgra);
            using(var drawing=CanvasComposition.CreateDrawingSession(glassFrame))
            {drawing.Clear(Microsoft.UI.Colors.Transparent);drawing.DrawImage(glassBitmap);}
            glassPaintRevision++;UpdateGlassGeometry();
            lastGlassCaptureMilliseconds=sample.Elapsed.TotalMilliseconds;glassFrameSamples++;
            StartupTrace.Mark("player-glass-sample",new{sample=glassFrameSamples,milliseconds=lastGlassCaptureMilliseconds,position,paintedPosition=player.Snapshot.Position.TotalSeconds});
        }
        catch(Exception ex) when(ex is IOException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {StartupTrace.Mark("player-glass-frame-failed",new{error=ex.Message,hresult=ex.HResult});}
        finally{if(generation==glassFrameGeneration)glassFrameBusy=false;}
    }
    private void UpdateGlassGeometry()
    {
        if(glassFrame==null||videoPanel==null||playerOverlay==null||glassFrameSize.Width<=0)return;
        var width=videoPanel.ActualWidth;var height=videoPanel.ActualHeight;if(width<=0||height<=0)return;
        foreach(var reference in playerGlassBrushes)
        {
            if(!reference.Brush.TryGetTarget(out var brush)||!reference.Host.TryGetTarget(out var host))continue;
            if(!PlayerGlassHostVisible(host))continue;
            if(playerDevicePanel!=null&&ReferenceEquals(playerMenu,playerDevicePanel)&&!HasDevicePanelAncestor(host))continue;
            var origin=videoPanel.TransformToVisual(host).TransformPoint(new Point(0,0));
            var transform=new Matrix3x2((float)(width/glassFrameSize.Width),0,0,(float)(height/glassFrameSize.Height),(float)origin.X,(float)origin.Y);
            var radius=host is Microsoft.UI.Xaml.Controls.Border border?border.CornerRadius.TopLeft:host is Microsoft.UI.Xaml.Controls.Control control?control.CornerRadius.TopLeft:host is Microsoft.UI.Xaml.Controls.Grid grid?grid.CornerRadius.TopLeft:0;
            if(glassBitmap!=null&&glassGraphics!=null)
                brush.PaintVideo(glassBitmap,glassGraphics,transform,host.ActualWidth,host.ActualHeight,radius,glassPaintRevision);
            if(glassPixels is {} pixels)
            {
                double light=0;var count=0;
                for(var y=0;y<4;y++)for(var x=0;x<4;x++)
                {
                    var px=(int)((host.ActualWidth*(x+.5)/4-origin.X)/width*pixels.Width);
                    var py=(int)((host.ActualHeight*(y+.5)/4-origin.Y)/height*pixels.Height);
                    if(px<0||py<0||px>=pixels.Width||py>=pixels.Height)continue;
                    var index=(py*pixels.Width+px)*4;
                    light+=(.2126*pixels.Bgra[index+2]+.7152*pixels.Bgra[index+1]+.0722*pixels.Bgra[index])/255;count++;
                }
                brush.SetLuminance(count>0?light/count:0);
            }
        }
    }
    private static bool PlayerGlassHostVisible(FrameworkElement host)
    {
        if(!host.IsLoaded||host.ActualWidth<=0||host.ActualHeight<=0)return false;
        for(DependencyObject? node=host;node!=null;node=VisualTreeHelper.GetParent(node))
            if(node is UIElement element&&(element.Visibility!=Visibility.Visible||element.Opacity<.01))return false;
        return true;
    }
    private bool HasDevicePanelAncestor(FrameworkElement host)
    {
        Microsoft.UI.Xaml.DependencyObject? node=host;
        while(node!=null){if(ReferenceEquals(node,playerDevicePanel))return true;node=VisualTreeHelper.GetParent(node);}
        return false;
    }
    private void ReleasePlayerGlass()
    {
        FinishPlayerOriginMotions();
        if(directGlassRegions.Length>0){Engine.SetGpuGlassRegions([]);directGlassRegions=[];}
        StopPlayerGlassRendering();
        glassFrameGeneration++;glassFrameBusy=false;
        foreach(var reference in playerGlassBrushes)if(reference.Brush.TryGetTarget(out var brush))brush.ReleaseVideo();
        playerGlassBrushes.Clear();glassBitmap?.Dispose();glassBitmap=null;glassFrame?.Dispose();glassFrame=null;glassGraphics?.Dispose();glassGraphics=null;glassDevice=null;glassFrameSize=default;lastGlassFrame=default;glassPixels=null;lastGlassPosition=-1;lastGlassViewport=default;
    }
}
