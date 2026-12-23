using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Numerics;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Storage.Streams;

namespace Luma.App;

// The content viewport excludes floating controls, so captured glass never feeds
// back into itself. Scroll captures are bounded and coalesced; idle pages do no work.
internal sealed class LibraryGlassBackdrop:IDisposable
{
    private readonly FrameworkElement source;
    private readonly List<(FrameworkElement Host,PlayerGlassBrush Brush)> targets=[];
    private readonly HashSet<ScrollViewer> scrollers=[];
    private readonly HashSet<Image> images=[];
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(50)};
    private CompositionGraphicsDevice? graphics;
    private CanvasBitmap? bitmap;
    private CanvasDevice? device;
    private bool disposed,busy,pending;
    private long revision;
    public event Action<CanvasBitmap,Matrix3x2>? DockCaptured;
    public FrameworkElement? Dock {get;set;}
    public Func<bool>? CaptureDeferred {get;set;}
    public Windows.UI.Color Background {get;set;}=UiTheme.Page;
    public LibraryGlassBackdrop(FrameworkElement source,IEnumerable<FrameworkElement> hosts)
    {
        this.source=source;foreach(var host in hosts)Add(host);
        source.Loaded+=Loaded;source.Unloaded+=Unloaded;source.SizeChanged+=Resized;
        WatchScrollers();
        timer.Tick+=Tick;if(source.IsLoaded)Queue();
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {var child=VisualTreeHelper.GetChild(root,i);yield return child;foreach(var descendant in Descendants(child))yield return descendant;}
    }
    public void Add(FrameworkElement host,PlayerGlassBrush? brush=null)
    {
        if(disposed||UiTheme.HasUniformGlass(host))return;
        brush??=host is Border border?border.Background as PlayerGlassBrush:host is Control control?control.Background as PlayerGlassBrush:host is Panel panel?panel.Background as PlayerGlassBrush:null;
        if(brush==null)return;
        for(DependencyObject? parent=host;parent!=null;parent=VisualTreeHelper.GetParent(parent))if(ReferenceEquals(parent,source))return;
        var index=targets.FindIndex(x=>ReferenceEquals(x.Host,host));
        if(index>=0){if(ReferenceEquals(targets[index].Brush,brush))return;targets[index].Brush.ReleaseVideo();targets[index]=(host,brush);}
        else {targets.Add((host,brush));host.SizeChanged+=TargetResized;host.Loaded+=TargetLoaded;host.Unloaded+=TargetUnloaded;}
        Paint();if(bitmap==null)Queue();
    }
    private void Loaded(object sender,RoutedEventArgs e){WatchImages();WatchScrollers();Queue();}
    private void WatchScrollers()
    {
        foreach(var scroll in Descendants(source).OfType<ScrollViewer>().Concat(source is ScrollViewer own?[own]:[]))
            if(scrollers.Add(scroll))scroll.ViewChanged+=Scrolled;
    }
    private void WatchImages()
    {
        foreach(var image in Descendants(source).OfType<Image>())if(images.Add(image))image.ImageOpened+=ImageOpened;
    }
    private void ImageOpened(object sender,RoutedEventArgs e)=>Queue();
    // Idle page warming temporarily reparents the current viewport. The owner
    // disposes this provider on navigation; a transient unload must not leave
    // its still-visible dock permanently on the blur-only fallback.
    private void Unloaded(object sender,RoutedEventArgs e)
    {timer.Stop();source.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>{if(source.IsLoaded)Queue();});}
    private void Resized(object sender,SizeChangedEventArgs e)=>Queue();
    private void TargetResized(object sender,SizeChangedEventArgs e)=>Paint();
    private void TargetLoaded(object sender,RoutedEventArgs e){Paint();if(bitmap==null)Queue();}
    private void TargetUnloaded(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement host)return;
        host.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
        {
            if(disposed)return;if(host.IsLoaded){Paint();return;}
            var index=targets.FindIndex(x=>ReferenceEquals(x.Host,host));if(index<0)return;
            targets[index].Brush.ReleaseVideo();targets.RemoveAt(index);
            host.SizeChanged-=TargetResized;host.Loaded-=TargetLoaded;host.Unloaded-=TargetUnloaded;
        });
    }
    private void Scrolled(object? sender,ScrollViewerViewChangedEventArgs e)=>Queue();
    public void Queue(){if(!disposed&&(targets.Count>0||Dock!=null)&&!timer.IsEnabled)timer.Start();}
    private async void Tick(object? sender,object e){timer.Stop();if(CaptureDeferred?.Invoke()==true){Queue();return;}await CaptureAsync();}
    private async Task CaptureAsync()
    {
        if(disposed||!source.IsLoaded||source.ActualWidth<1||source.ActualHeight<1)return;
        if(busy){pending=true;return;}busy=true;
        using var renderWork=GlassRenderWork.TryBegin();if(renderWork==null){busy=false;return;}
        try
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            WatchImages();WatchScrollers();
            var scale=Math.Min(1,1024/Math.Max(source.ActualWidth,source.ActualHeight));
            var target=new RenderTargetBitmap();await target.RenderAsync(source,Math.Max(1,(int)(source.ActualWidth*scale)),Math.Max(1,(int)(source.ActualHeight*scale)));
            if(disposed)return;var buffer=await target.GetPixelsAsync();if(disposed||buffer.Length==0)return;
            var pixels=new byte[buffer.Length];using(var reader=DataReader.FromBuffer(buffer))reader.ReadBytes(pixels);
            var nextDevice=UiCanvasDevice.Current;
            if(!ReferenceEquals(device,nextDevice))
            {
                foreach(var (_,brush) in targets)brush.ReleaseVideo();
                bitmap?.Dispose();bitmap=null;graphics?.Dispose();graphics=null;device=nextDevice;
            }
            graphics??=CanvasComposition.CreateCompositionGraphicsDevice(ElementCompositionPreview.GetElementVisual(source).Compositor,nextDevice);
            var old=bitmap;bitmap=CanvasBitmap.CreateFromBytes(nextDevice,pixels,target.PixelWidth,target.PixelHeight,DirectXPixelFormat.B8G8R8A8UIntNormalized,96);
            revision++;Paint();
            if(Dock is {IsLoaded:true} dock)
            {
                var origin=source.TransformToVisual(dock).TransformPoint(new Point(0,0));
                DockCaptured?.Invoke(bitmap,new Matrix3x2((float)(source.ActualWidth/bitmap.SizeInPixels.Width),0,0,(float)(source.ActualHeight/bitmap.SizeInPixels.Height),(float)origin.X,(float)origin.Y));
            }
            old?.Dispose();StartupTrace.Mark("library-glass-ready",new{milliseconds=clock.Elapsed.TotalMilliseconds});
        }
        catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException){}
        finally{busy=false;if(pending&&!disposed){pending=false;Queue();}}
    }
    public void Paint()
    {
        if(disposed||bitmap==null||graphics==null)return;
        foreach(var (host,brush) in targets)
        {
            if(!host.IsLoaded||host.ActualWidth<1||host.ActualHeight<1){brush.ReleaseVideo();continue;}
            var origin=source.TransformToVisual(host).TransformPoint(new Point(0,0));
            var transform=new Matrix3x2((float)(source.ActualWidth/bitmap.SizeInPixels.Width),0,0,(float)(source.ActualHeight/bitmap.SizeInPixels.Height),(float)origin.X,(float)origin.Y);
            var radius=host is Border border?border.CornerRadius.TopLeft:host is Control control?control.CornerRadius.TopLeft:host is Grid grid?grid.CornerRadius.TopLeft:0;
            brush.PaintVideo(bitmap,graphics,transform,host.ActualWidth,host.ActualHeight,radius,revision,background:Background);
        }
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;timer.Stop();timer.Tick-=Tick;
        source.Loaded-=Loaded;source.Unloaded-=Unloaded;source.SizeChanged-=Resized;
        foreach(var scroll in scrollers)scroll.ViewChanged-=Scrolled;
        foreach(var image in images)image.ImageOpened-=ImageOpened;images.Clear();
        foreach(var (host,brush) in targets){host.SizeChanged-=TargetResized;host.Loaded-=TargetLoaded;host.Unloaded-=TargetUnloaded;brush.ReleaseVideo();}
        targets.Clear();bitmap?.Dispose();graphics?.Dispose();bitmap=null;graphics=null;
    }
}
