using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
using System.Runtime.CompilerServices;
using Windows.Foundation;
using Windows.Graphics.DirectX;

namespace Luma.App;

// Optical decoration belongs to composition, not the control's XAML/UIA tree.
// Identical visible rims share an immutable raster; the final unloading host
// releases its texture. Animation only transforms the parent visual.
internal static class GlassRimBrush
{
    private static readonly ConditionalWeakTable<FrameworkElement,RimVisual> hosts=new();
    private static readonly ConditionalWeakTable<Compositor,SurfacePool> pools=new();
    private readonly record struct RimKey(int Width,int Height,double Radius,double Scale,double Strength,bool Dark);
    private const long RasterBudget=16*1024*1024;
    private static readonly Dictionary<RimKey,(byte[] Pixels,LinkedListNode<RimKey> Node)> rasters=new();
    private static readonly LinkedList<RimKey> recentRasters=new();
    private static long rasterBytes;
    private static byte[] Raster(RimKey key)
    {
        if(rasters.TryGetValue(key,out var hit))
        {recentRasters.Remove(hit.Node);recentRasters.AddLast(hit.Node);return hit.Pixels;}
        var pixels=GlassRimProfile.Rasterize(key.Width,key.Height,key.Radius,key.Scale,key.Strength,key.Dark);
        if(pixels.LongLength>RasterBudget)return pixels;
        while(rasterBytes+pixels.LongLength>RasterBudget&&recentRasters.First is {} first)
        {rasterBytes-=rasters[first.Value].Pixels.LongLength;rasters.Remove(first.Value);recentRasters.RemoveFirst();}
        rasters.Add(key,(pixels,recentRasters.AddLast(key)));rasterBytes+=pixels.LongLength;return pixels;
    }
    public static double? Strength(FrameworkElement host)=>hosts.TryGetValue(host,out var rim)?rim.Strength:null;
    internal static byte[] SharedRaster(int width,int height,double radius,double scale,double strength,bool dark)=>Raster(new(width,height,radius,scale,strength,dark));
    internal static bool IsPainted(FrameworkElement host)=>hosts.TryGetValue(host,out var rim)&&rim.IsPainted;
    internal static Rect? RenderedContour(FrameworkElement host,UIElement space)=>hosts.TryGetValue(host,out var rim)?rim.RenderedContour(space):null;
    public static void RefreshDevice(){foreach(var entry in hosts)entry.Value.RefreshDevice();}
    internal static void ReleaseAll()
    {foreach(var entry in hosts)entry.Value.Release();rasters.Clear();recentRasters.Clear();rasterBytes=0;}

    public static void Attach(FrameworkElement host,double? strength=null)
    {
        if(host is Border border){border.BorderBrush=null;border.BorderThickness=new(0);}
        else if(host is Control control){control.BorderBrush=null;control.BorderThickness=new(0);}
        else if(host is Grid grid){grid.BorderBrush=null;grid.BorderThickness=new(0);}
        var rim=hosts.GetValue(host,element=>new(element));
        if(strength is {} value)rim.SetStrength(value);
    }

    private sealed class SurfacePool(Compositor compositor)
    {
        private readonly Dictionary<CanvasDevice,SurfaceGroup> groups=new(ReferenceEqualityComparer.Instance);
        internal SurfaceLease Acquire(CanvasDevice device,RimKey key)
        {
            if(!groups.TryGetValue(device,out var group))
            {group=new(CanvasComposition.CreateCompositionGraphicsDevice(compositor,device));groups.Add(device,group);}
            if(!group.Surfaces.TryGetValue(key,out var entry))
            {
                var surface=group.Graphics.CreateDrawingSurface(new Size(key.Width,key.Height),Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized,Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
                try
                {
                    // A bounded CPU cache survives page retirement without
                    // retaining GPU surfaces or recalculating identical bevels.
                    var pixels=Raster(key);
                    using var bitmap=CanvasBitmap.CreateFromBytes(device,pixels,key.Width,key.Height,DirectXPixelFormat.B8G8R8A8UIntNormalized,96,CanvasAlphaMode.Premultiplied);
                    using(var drawing=CanvasComposition.CreateDrawingSession(surface))
                    {drawing.Clear(Microsoft.UI.Colors.Transparent);drawing.DrawImage(bitmap);}
                    entry=new(surface);group.Surfaces.Add(key,entry);
                }
                catch
                {
                    surface.Dispose();
                    if(group.Surfaces.Count==0){groups.Remove(device);group.Graphics.Dispose();}
                    throw;
                }
            }
            entry.References++;
            return new(entry.Surface,()=>
            {
                if(--entry.References!=0)return;
                group.Surfaces.Remove(key);entry.Surface.Dispose();
                if(group.Surfaces.Count==0){groups.Remove(device);group.Graphics.Dispose();}
            });
        }
        private sealed class SurfaceGroup(CompositionGraphicsDevice graphics)
        {
            internal readonly CompositionGraphicsDevice Graphics=graphics;
            internal readonly Dictionary<RimKey,SurfaceEntry> Surfaces=new();
        }
        private sealed class SurfaceEntry(CompositionDrawingSurface surface)
        {
            internal readonly CompositionDrawingSurface Surface=surface;
            internal int References;
        }
    }
    private sealed class SurfaceLease(CompositionDrawingSurface surface,Action release):IDisposable
    {
        internal CompositionDrawingSurface Surface=>surface;
        private Action? release=release;
        public void Dispose()=>Interlocked.Exchange(ref release,null)?.Invoke();
    }

    private sealed class RimVisual
    {
        private readonly FrameworkElement host;
        private readonly Microsoft.UI.Dispatching.DispatcherQueue dispatcher;
        private SurfaceLease? surface;
        private CompositionSurfaceBrush? brush;
        private SpriteVisual? sprite;
        private ContainerVisual? layer;
        private Visual? previous;
        private RimKey geometry;
        private double strength=1;
        private bool queued;
        private XamlRoot? root;
        public double Strength=>strength;
        public bool IsPainted=>surface!=null&&sprite?.Brush!=null;
        internal Rect? RenderedContour(UIElement space)=>IsPainted&&host.IsLoaded?host.TransformToVisual(space).TransformBounds(new Rect(0,0,host.ActualWidth,host.ActualHeight)):null;
        public void RefreshDevice(){Release();QueuePaint();}
        public RimVisual(FrameworkElement element)
        {
            host=element;dispatcher=element.DispatcherQueue;
            host.Loaded+=(_,_)=>{BindRoot();QueuePaint();};
            host.SizeChanged+=(_,_)=>QueuePaint();
            host.Unloaded+=(_,_)=>dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
            {if(UiTheme.IsGlassHostLoaded(host)&&!GlassRenderWork.IsStopping){BindRoot();QueuePaint();}else Release();});
            QueuePaint();
        }
        private void BindRoot()
        {
            var next=host.XamlRoot;if(ReferenceEquals(root,next))return;
            if(root!=null)root.Changed-=OnRootChanged;root=next;
            if(root!=null)root.Changed+=OnRootChanged;
        }
        private void OnRootChanged(XamlRoot sender,XamlRootChangedEventArgs args)=>QueuePaint();
        public void SetStrength(double value)
        {
            value=Math.Clamp(value,0,1);if(strength==value)return;
            strength=value;QueuePaint();
        }
        private void QueuePaint()
        {
            if(!UiTheme.NativeGlassEnabled)return;
            if(queued||GlassRenderWork.IsStopping||!UiTheme.IsGlassHostLoaded(host))return;
            queued=dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
            {
                queued=false;
                if(GlassRenderWork.IsStopping||!UiTheme.IsGlassHostLoaded(host)||host.ActualWidth<1||host.ActualHeight<1)return;
                try{BindRoot();Paint();}
                catch(Exception ex)when(ex is System.Runtime.InteropServices.COMException or ArgumentException)
                {Release();StartupTrace.Mark("glass-bevel-failed",new{error=ex.Message,hresult=ex.HResult});}
            });
        }
        private void Paint()
        {
            var scale=Math.Clamp(host.XamlRoot?.RasterizationScale??1,2,4);
            var radius=host switch{Border b=>b.CornerRadius.TopLeft,Control c=>c.CornerRadius.TopLeft,Grid g=>g.CornerRadius.TopLeft,_=>0};
            var next=new RimKey((int)Math.Ceiling(host.ActualWidth*scale),(int)Math.Ceiling(host.ActualHeight*scale),radius,scale,strength,UiTheme.Dark);
            if(surface!=null&&geometry==next)return;
            var compositor=ElementCompositionPreview.GetElementVisual(host).Compositor;
            var replacement=pools.GetValue(compositor,owner=>new(owner)).Acquire(UiCanvasDevice.Current,next);
            try
            {
                if(layer==null)
                {
                    brush=compositor.CreateSurfaceBrush();brush.Stretch=CompositionStretch.Fill;
                    sprite=compositor.CreateSpriteVisual();sprite.Brush=brush;
                    layer=compositor.CreateContainerVisual();
                    previous=ElementCompositionPreview.GetElementChildVisual(host);
                    if(previous!=null){ElementCompositionPreview.SetElementChildVisual(host,null);layer.Children.InsertAtBottom(previous);}
                    layer.Children.InsertAtTop(sprite);ElementCompositionPreview.SetElementChildVisual(host,layer);
                }
                brush!.Surface=replacement.Surface;
                sprite!.Size=new Vector2((float)host.ActualWidth,(float)host.ActualHeight);
                surface?.Dispose();surface=replacement;geometry=next;
            }
            catch{replacement.Dispose();throw;}
        }
        public void Release()
        {
            try
            {
                if(root!=null)root.Changed-=OnRootChanged;
                if(layer!=null)
                {
                    if(ReferenceEquals(ElementCompositionPreview.GetElementChildVisual(host),layer))ElementCompositionPreview.SetElementChildVisual(host,null);
                    layer.Children.RemoveAll();
                    if(previous!=null&&ElementCompositionPreview.GetElementChildVisual(host)==null)ElementCompositionPreview.SetElementChildVisual(host,previous);
                }
            }
            catch(ObjectDisposedException){}
            catch(System.Runtime.InteropServices.COMException ex)when(ex.HResult==unchecked((int)0x80000013)){}
            root=null;
            previous=null;
            // XAML can retire the old compositor before a weak host is swept.
            // Detaching an already closed visual is redundant; still release
            // every owned surface and clear its references exactly once.
            try{if(sprite!=null)sprite.Brush=null;}
            catch(ObjectDisposedException){}
            catch(System.Runtime.InteropServices.COMException ex)when(ex.HResult==unchecked((int)0x80000013)){}
            try{if(brush!=null)brush.Surface=null;}
            catch(ObjectDisposedException){}
            catch(System.Runtime.InteropServices.COMException ex)when(ex.HResult==unchecked((int)0x80000013)){}
            surface?.Dispose();surface=null;
            brush?.Dispose();brush=null;sprite?.Dispose();sprite=null;layer?.Dispose();layer=null;geometry=default;
        }
    }
}
