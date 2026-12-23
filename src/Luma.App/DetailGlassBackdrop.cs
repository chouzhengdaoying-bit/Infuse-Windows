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

// Capture only the static artwork and its fade, never the controls themselves.
// Scrolls reuse this bounded bitmap and update the small lens transforms.
internal sealed class DetailGlassBackdrop : IDisposable
{
    private readonly Grid hero;
    private readonly ScrollViewer scroll;
    private readonly Grid page;
    private readonly Image artwork;
    private readonly List<(Control Host, PlayerGlassBrush Brush)> controls;
    private readonly LibraryGlassBackdrop headerBackdrop;
    private CompositionGraphicsDevice? graphics;
    private CanvasBitmap? bitmap;
    private CanvasDevice? device;
    private bool busy, pending, disposed;
    private long revision;

    public DetailGlassBackdrop(Grid page, Grid hero, ScrollViewer scroll, Image artwork, IEnumerable<Control> controls)
    {
        this.page=page;this.hero=hero;this.scroll=scroll;this.artwork=artwork;
        this.controls=controls.Where(x=>x.Background is PlayerGlassBrush&&Within(x,scroll)).Select(x=>(x,(PlayerGlassBrush)x.Background)).ToList();
        // Header buttons float above the scrolled content, including cast and
        // synopsis text. That scroll viewport excludes the header itself.
        headerBackdrop=new LibraryGlassBackdrop(scroll,controls);
        page.Loaded+=Loaded;page.Unloaded+=Unloaded;hero.SizeChanged+=Resized;
        artwork.ImageOpened+=ImageOpened;scroll.ViewChanged+=Scrolled;
    }
    private static bool Within(DependencyObject host,DependencyObject ancestor)
    {for(DependencyObject? parent=host;parent!=null;parent=VisualTreeHelper.GetParent(parent))if(ReferenceEquals(parent,ancestor))return true;return false;}
    private void Loaded(object sender,RoutedEventArgs e)=>_ = CaptureAsync();
    private void Unloaded(object sender,RoutedEventArgs e)=>Dispose();
    private void Resized(object sender,SizeChangedEventArgs e)=>_ = CaptureAsync();
    private void ImageOpened(object sender,RoutedEventArgs e)=>_ = CaptureAsync();
    private void Scrolled(object? sender,ScrollViewerViewChangedEventArgs e)=>Paint();
    public void Refresh()=>_ = CaptureAsync();
    private async Task CaptureAsync()
    {
        if(disposed||!hero.IsLoaded||hero.ActualWidth<1||hero.ActualHeight<1)return;
        if(busy){pending=true;return;}
        using var renderWork=GlassRenderWork.TryBegin();if(renderWork==null)return;
        busy=true;
        try
        {
            var scale=Math.Min(1,1024/hero.ActualWidth);
            var target=new RenderTargetBitmap();
            await target.RenderAsync(hero,Math.Max(1,(int)(hero.ActualWidth*scale)),Math.Max(1,(int)(hero.ActualHeight*scale)));
            if(disposed)return;
            var buffer=await target.GetPixelsAsync();if(disposed||buffer.Length==0)return;
            var pixels=new byte[buffer.Length];using(var reader=DataReader.FromBuffer(buffer))reader.ReadBytes(pixels);
            var nextDevice=UiCanvasDevice.Current;
            if(!ReferenceEquals(device,nextDevice))
            {
                foreach(var (_,brush) in controls)brush.ReleaseVideo();
                bitmap?.Dispose();bitmap=null;graphics?.Dispose();graphics=null;device=nextDevice;
            }
            graphics??=CanvasComposition.CreateCompositionGraphicsDevice(ElementCompositionPreview.GetElementVisual(page).Compositor,nextDevice);
            var previous=bitmap;
            bitmap=CanvasBitmap.CreateFromBytes(nextDevice,pixels,target.PixelWidth,target.PixelHeight,DirectXPixelFormat.B8G8R8A8UIntNormalized,96);
            revision++;Paint();previous?.Dispose();StartupTrace.Mark("detail-glass-ready");
        }
        catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException)
        {
            // Keep the readable neutral material if an artwork surface is unavailable.
        }
        finally
        {
            busy=false;if(pending&&!disposed){pending=false;_ = CaptureAsync();}
        }
    }
    private void Paint()
    {
        if(disposed||bitmap==null||graphics==null)return;
        foreach(var (host,brush) in controls)
        {
            if(!host.IsLoaded||host.ActualWidth<1||host.ActualHeight<1){brush.ReleaseVideo();continue;}
            var origin=hero.TransformToVisual(host).TransformPoint(new Point(0,0));
            var transform=new Matrix3x2((float)(hero.ActualWidth/bitmap.SizeInPixels.Width),0,0,(float)(hero.ActualHeight/bitmap.SizeInPixels.Height),(float)origin.X,(float)origin.Y);
            brush.PaintVideo(bitmap,graphics,transform,host.ActualWidth,host.ActualHeight,host.CornerRadius.TopLeft,revision,background:UiTheme.Page);
        }
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        page.Loaded-=Loaded;page.Unloaded-=Unloaded;hero.SizeChanged-=Resized;
        artwork.ImageOpened-=ImageOpened;scroll.ViewChanged-=Scrolled;
        foreach(var (_,brush) in controls)brush.ReleaseVideo();
        headerBackdrop.Dispose();
        bitmap?.Dispose();graphics?.Dispose();bitmap=null;graphics=null;
    }
}
