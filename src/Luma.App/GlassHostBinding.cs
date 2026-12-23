using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
using Windows.UI;

namespace Luma.App;

// A loaded material is registered again when cached pages return. Uniform
// backgrounds use their actual colour; they still pass through the same optics
// (an untextured background naturally has no visible chromatic fringe).
internal sealed class GlassHostBinding
{
    private readonly FrameworkElement host;
    private CompositionGraphicsDevice? graphics;
    private CanvasBitmap? uniformBitmap;
    private CanvasDevice? device;
    internal PlayerGlassBrush Brush {get;private set;}
    internal Color? Uniform {get;private set;}
    internal bool HasRim {get;set;}
    private readonly Action<FrameworkElement,PlayerGlassBrush> register;
    internal GlassHostBinding(FrameworkElement host,PlayerGlassBrush brush,Action<FrameworkElement,PlayerGlassBrush> register)
    {
        this.host=host;Brush=brush;this.register=register;
        host.Loaded+=(_,_)=>Bind();host.SizeChanged+=(_,_)=>{if(Uniform!=null)PaintUniform();};
        host.Unloaded+=(_,_)=>host.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
        {
            // Unloaded can be delivered after a same-tick reparent has already
            // reloaded this host. Retire only genuinely detached materials.
            if(UiTheme.IsGlassHostLoaded(host))Bind();else{Brush.ReleaseVideo();DisposeUniform();}
        });
    }
    internal void Update(PlayerGlassBrush brush,Color? uniform)
    {
        if(!ReferenceEquals(brush,Brush)||Uniform!=uniform){Brush.ReleaseVideo();DisposeUniform();}
        Brush=brush;Uniform=uniform;Bind();
    }
    private void Bind(){if(Uniform!=null)PaintUniform();else register(host,Brush);}
    internal void RefreshDisplaySurface()
    {
        if(Uniform!=null&&UiTheme.IsGlassHostLoaded(host))PaintUniform();
    }
    private void PaintUniform()
    {
        if(GlassRenderWork.IsStopping||!host.IsLoaded||Uniform is not {} color||host.ActualWidth<1||host.ActualHeight<1)return;
        var nextDevice=UiCanvasDevice.Current;
        if(!ReferenceEquals(device,nextDevice)){Brush.ReleaseVideo();DisposeUniform();device=nextDevice;}
        graphics??=CanvasComposition.CreateCompositionGraphicsDevice(ElementCompositionPreview.GetElementVisual(host).Compositor,nextDevice);
        uniformBitmap??=CanvasBitmap.CreateFromColors(nextDevice,[color],1,1);
        var radius=host is Border border?border.CornerRadius.TopLeft:host is Control control?control.CornerRadius.TopLeft:host is Grid grid?grid.CornerRadius.TopLeft:0;
        // Extend beyond the maximum lens sampling distance, so a constant
        // underlay cannot acquire artificial edges at the texture boundary.
        var transform=Matrix3x2.CreateScale((float)host.ActualWidth+128,(float)host.ActualHeight+128)*Matrix3x2.CreateTranslation(-64,-64);
        Brush.PaintVideo(uniformBitmap,graphics,transform,host.ActualWidth,host.ActualHeight,radius,1,background:color,rasterScale:host.XamlRoot?.RasterizationScale??1);
    }
    private void DisposeUniform(){uniformBitmap?.Dispose();uniformBitmap=null;graphics?.Dispose();graphics=null;device=null;}
}
