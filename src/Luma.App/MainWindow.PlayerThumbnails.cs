using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Diagnostics;
namespace Luma.App;

public sealed partial class MainWindow
{
    private Canvas? thumbnailCanvas;
    private Border? thumbnailSurface;
    private Image? thumbnailImage;
    private TextBlock? thumbnailTime;
    private CancellationTokenSource? thumbnailCancellation;
    private CancellationTokenSource? thumbnailWarmCancellation;
    private Task? thumbnailWarmTask;
    private string? thumbnailKey;
    private MpvPlayerController.ThumbnailSession? thumbnailSession;
    private string? thumbnailItemId;
    private DispatcherTimer? thumbnailIdleTimer;
    private readonly Dictionary<string,BitmapImage> thumbnailBitmaps=new();
    private readonly Queue<string> thumbnailBitmapOrder=new();
    private readonly Dictionary<string,double> thumbnailTimes=new();
    private DateTimeOffset lastThumbnailCleanup;
    private readonly HashSet<Task> thumbnailWork=[];
    private void TrackThumbnailWork(Task work)
    {
        thumbnailWork.Add(work);_=Observe();
        async Task Observe()
        {
            try{await work;}
            catch(Exception ex){StartupTrace.Mark("preview-work-failed",new{error=ex.ToString()});}
            finally{thumbnailWork.Remove(work);}
        }
    }
    private async Task DrainThumbnailWorkAsync()
    {while(thumbnailWork.Count>0){try{await Task.WhenAll(thumbnailWork.ToArray());}catch(Exception ex){StartupTrace.Mark("preview-drain-failed",new{error=ex.ToString()});}finally{thumbnailWork.RemoveWhere(x=>x.IsCompleted);}}}
    private async Task WarmCachedSeekPreviewAsync(MediaItem item)
    {
        // Revealing playback controls must not create a second decoder or seek
        // through the media. Disk/memory thumbnails can be prepared cheaply;
        // an uncached frame is decoded when the timeline is actually hovered.
        try
        {
            var seconds=PreviewSeconds(player.Snapshot.Position.TotalSeconds);var key=PreviewKey(item,seconds);
            var path=Path.Combine(thumbnailDirectory,key+".jpg");
            var ready=await Task.Run(()=>File.Exists(path)&&File.Exists(path+".time"),lifetime.Token);
            if(!ready||selected?.Id!=item.Id||closingPlayer)return;
            var text=await File.ReadAllTextAsync(path+".time",lifetime.Token);
            if(!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var actual)||!double.IsFinite(actual)||actual<0)return;
            await ReadPreviewBitmapAsync(path,key,lifetime.Token);thumbnailTimes[key]=actual;
        }
        catch(Exception ex) when(ex is IOException or OperationCanceledException or ObjectDisposedException){}
    }
    private void WarmSeekPreview(MediaItem item,int delay=800,double? start=null)
    {
        // A new media identity retires the decoder, never the live player's
        // preview controls, which may already have been built for this file.
        if(thumbnailItemId!=null&&thumbnailItemId!=item.Id)ReleaseSeekPreview(keepSurface:playerOverlay!=null);
        thumbnailItemId=item.Id;
        if(thumbnailSession!=null){ScheduleThumbnailIdle();return;}
        if(thumbnailWarmTask is {IsCompleted:false})return;
        thumbnailWarmCancellation?.Cancel();thumbnailWarmCancellation?.Dispose();
        thumbnailWarmCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        thumbnailWarmTask=WarmSeekPreviewAsync(item,delay,start,thumbnailWarmCancellation.Token);
        TrackThumbnailWork(thumbnailWarmTask);
    }
    private async Task WarmSeekPreviewAsync(MediaItem item,int delay,double? start,CancellationToken ct)
    {
        MpvPlayerController.ThumbnailSession? session=null;var prepared=false;
        try
        {
            await Task.Delay(delay,ct);
            if(selected?.Id!=item.Id||thumbnailSession!=null)return;
            // Removable/offline paths may stall even File.Exists. Availability
            // belongs to delayed background warming, never detail construction.
            if(Path.IsPathFullyQualified(item.Path)&&!await Task.Run(()=>File.Exists(item.Path),ct).WaitAsync(ct))return;
            ct.ThrowIfCancellationRequested();
            if(selected?.Id!=item.Id||thumbnailSession!=null)return;
            session=thumbnailSession=MpvPlayerController.CreateThumbnailSession(ResolvePlayback(item),PlaybackHeaders(item));
            var seconds=PreviewSeconds(start??(playerOverlay==null?item.PositionSeconds:player.Snapshot.Position.TotalSeconds));
            var key=PreviewKey(item,seconds);var path=Path.Combine(thumbnailDirectory,key+".jpg");
            var actual=await session.CreateFastAsync(seconds,path,ct);
            await File.WriteAllTextAsync(path+".time",actual.ToString("R",CultureInfo.InvariantCulture),ct);
            await ReadPreviewBitmapAsync(path,key,ct);thumbnailTimes[key]=actual;
            ct.ThrowIfCancellationRequested();if(selected?.Id!=item.Id||thumbnailSession!=session)return;
            prepared=true;
            if(thumbnailKey==null)ScheduleThumbnailIdle();
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or TimeoutException or ObjectDisposedException){}
        finally{if(!prepared&&session!=null&&ReferenceEquals(thumbnailSession,session)){thumbnailSession=null;await session.DisposeAsync();}}
    }
    private readonly string thumbnailDirectory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","Thumbnails");
    private void BuildSeekPreview(MediaItem item)
    {
        thumbnailCanvas=new Canvas{IsHitTestVisible=false};
        var content=new StackPanel{Spacing=4,Padding=new(5)};
        var picture=new Grid{Height=112,Width=200,Background=UiTheme.Raw("#000000"),CornerRadius=new(9)};
        thumbnailImage=new Image{Stretch=Stretch.Uniform,Width=200,Height=112};picture.Children.Add(thumbnailImage);
        content.Children.Add(picture);
        thumbnailTime=PlayerText("",14);thumbnailTime.TextAlignment=TextAlignment.Center;content.Children.Add(thumbnailTime);
        thumbnailSurface=PlayerGlass(content,14);thumbnailSurface.Visibility=Visibility.Collapsed;thumbnailCanvas.Children.Add(thumbnailSurface);playerChrome!.Children.Add(thumbnailCanvas);
        timeline!.Hovered+=(seconds,x)=>{if(selected is {} current)ShowSeekPreview(current,seconds,x);};timeline.HoverEnded+=HideSeekPreview;
    }
    private double PreviewSeconds(double position)
    {
        var maximum=timeline?.Maximum??selected?.DurationSeconds??1;
        var interval=Math.Clamp(maximum/Math.Max(1,timeline?.ActualWidth??1000),1,5);
        return Math.Floor(Math.Clamp(position,0,Math.Max(0,maximum-.1))/interval)*interval;
    }
    private static string previewQaSalt="";
    private static string PreviewKey(MediaItem item,double seconds)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("v5|"+previewQaSalt+item.Id+"|"+item.Path+"|"+item.FileSize+"|"+Numeric(seconds))));
    private void ShowSeekPreview(MediaItem item,double position,double x)
    {
        if(timeline==null||playerChrome==null||thumbnailSurface==null||thumbnailCanvas==null)return;
        TouchPlayer();thumbnailIdleTimer?.Stop();
        var seconds=PreviewSeconds(position);
        var origin=timeline.TransformToVisual(thumbnailCanvas).TransformPoint(new Windows.Foundation.Point(x,0));
        Canvas.SetLeft(thumbnailSurface,Math.Clamp(origin.X-105,8,Math.Max(8,playerChrome.ActualWidth-218)));Canvas.SetTop(thumbnailSurface,Math.Max(8,origin.Y-156));
        // Keep the last decoded picture and its actual time while a new request
        // runs. The first popup remains hidden until a real bitmap is ready.
        if(thumbnailImage?.Source!=null)thumbnailSurface.Visibility=Visibility.Visible;
        var key=PreviewKey(item,seconds);
        if(thumbnailKey==key)return;thumbnailKey=key;
        thumbnailCancellation?.Cancel();thumbnailCancellation?.Dispose();thumbnailCancellation=new();
        if(TryDisplayCachedPreview(key+".exact")){StartupTrace.RecordDuration("preview-memory-hit",0);return;}
        TryDisplayCachedPreview(key);
        TrackThumbnailWork(LoadSeekPreviewAsync(item,seconds,key,thumbnailCancellation.Token));
    }
    private async Task LoadSeekPreviewAsync(MediaItem item,double seconds,string key,CancellationToken ct)
    {
        try
        {
            var timer=Stopwatch.StartNew();
            var path=Path.Combine(thumbnailDirectory,key+".jpg");
            var exactPath=Path.Combine(thumbnailDirectory,key+".exact.jpg");
            if(File.Exists(exactPath)&&File.Exists(exactPath+".time")){await DisplaySeekPreviewAsync(exactPath,key+".exact",key,ct);StartupTrace.RecordDuration("preview-disk-hit",timer.Elapsed.TotalMilliseconds);return;}
            if(!File.Exists(path)||!File.Exists(path+".time"))
            {
                await Task.Delay(12,ct);
                ct.ThrowIfCancellationRequested();if(playerOverlay==null||selected?.Id!=item.Id||thumbnailKey!=key)return;
                thumbnailSession??=MpvPlayerController.CreateThumbnailSession(ResolvePlayback(item),PlaybackHeaders(item));
                var actual=await thumbnailSession.CreateFastAsync(seconds,path,ct);
                await File.WriteAllTextAsync(path+".time",actual.ToString("R",CultureInfo.InvariantCulture),ct);
            }
            await DisplaySeekPreviewAsync(path,key,key,ct);
            StartupTrace.RecordDuration("preview-fast-ready",timer.Elapsed.TotalMilliseconds);
            // Rapid movement only decodes a nearby keyframe. Refine after the pointer settles.
            await Task.Delay(250,ct);
            ct.ThrowIfCancellationRequested();if(playerOverlay==null||selected?.Id!=item.Id||thumbnailKey!=key)return;
            thumbnailSession??=MpvPlayerController.CreateThumbnailSession(ResolvePlayback(item),PlaybackHeaders(item));
            var refined=await thumbnailSession.CreateBestAvailableAsync(seconds,exactPath,ct);
            await File.WriteAllTextAsync(exactPath+".time",refined.ToString("R",CultureInfo.InvariantCulture),ct);
            await DisplaySeekPreviewAsync(exactPath,key+".exact",key,ct);
            StartupTrace.RecordDuration("preview-refined-ready",timer.Elapsed.TotalMilliseconds);
            if(DateTimeOffset.UtcNow-lastThumbnailCleanup>TimeSpan.FromSeconds(30))
            {
                lastThumbnailCleanup=DateTimeOffset.UtcNow;
                _ = Task.Run(()=>{try{foreach(var file in new DirectoryInfo(thumbnailDirectory).EnumerateFiles("*.jpg").OrderByDescending(f=>f.LastWriteTimeUtc).Skip(128))try{file.Delete();File.Delete(file.FullName+".time");}catch(IOException){}}catch(IOException){}});
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or TimeoutException or ObjectDisposedException)
        {StartupTrace.Mark("preview-load-failed",new{error=ex.ToString()});if(thumbnailKey==key&&thumbnailImage?.Source==null&&thumbnailSurface!=null)thumbnailSurface.Visibility=Visibility.Collapsed;}
    }
    private bool TryDisplayCachedPreview(string cacheKey)
    {
        if(thumbnailImage==null||thumbnailSurface==null||!thumbnailBitmaps.TryGetValue(cacheKey,out var bitmap)||!thumbnailTimes.TryGetValue(cacheKey,out var actual))return false;
        thumbnailImage.Source=bitmap;thumbnailTime!.Text=PlayerClock(TimeSpan.FromSeconds(actual));thumbnailSurface.Visibility=Visibility.Visible;return true;
    }
    private async Task<BitmapImage> ReadPreviewBitmapAsync(string path,string cacheKey,CancellationToken ct)
    {
        if(!thumbnailBitmaps.TryGetValue(cacheKey,out var bitmap))
        {
            // UriSource defers image loading until after the popup is visible.
            // Fully decode asynchronously first, so no empty/gray frame flashes.
            bitmap=new BitmapImage{DecodePixelWidth=200};
            await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,true);
            using var random=stream.AsRandomAccessStream();await bitmap.SetSourceAsync(random).AsTask(ct);
            ct.ThrowIfCancellationRequested();
            ArtworkImages.RememberFile(bitmap,path);
            thumbnailBitmaps[cacheKey]=bitmap;thumbnailBitmapOrder.Enqueue(cacheKey);
            while(thumbnailBitmapOrder.Count>64){var expired=thumbnailBitmapOrder.Dequeue();thumbnailBitmaps.Remove(expired);thumbnailTimes.Remove(expired);}
        }
        return bitmap;
    }
    private async Task DisplaySeekPreviewAsync(string path,string cacheKey,string requestKey,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();if(thumbnailKey!=requestKey||thumbnailImage==null)return;
        await ReadPreviewBitmapAsync(path,cacheKey,ct);
        var text=await File.ReadAllTextAsync(path+".time",ct);
        if(!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var actual)||!double.IsFinite(actual)||actual<0)return;
        ct.ThrowIfCancellationRequested();if(thumbnailKey!=requestKey||thumbnailImage==null)return;
        thumbnailTimes[cacheKey]=actual;TryDisplayCachedPreview(cacheKey);
    }
    private void HideSeekPreview()
    {
        thumbnailCancellation?.Cancel();thumbnailCancellation?.Dispose();thumbnailCancellation=null;thumbnailKey=null;
        if(thumbnailSurface!=null)thumbnailSurface.Visibility=Visibility.Collapsed;
        ScheduleThumbnailIdle();
    }
    private void ScheduleThumbnailIdle()
    {
        thumbnailIdleTimer??=new DispatcherTimer();
        // Retain decoded pictures, but release the idle hardware decoder and
        // its reference surfaces once the user has left the timeline.
        thumbnailIdleTimer.Interval=TimeSpan.FromSeconds(playerOverlay!=null?15:10);
        thumbnailIdleTimer.Tick-=OnThumbnailIdle;thumbnailIdleTimer.Tick+=OnThumbnailIdle;thumbnailIdleTimer.Start();
    }
    private void OnThumbnailIdle(object? sender,object e){thumbnailIdleTimer?.Stop();var session=thumbnailSession;thumbnailSession=null;if(session!=null)TrackThumbnailWork(session.DisposeAsync().AsTask());}
    private void ReleaseSeekPreview(bool keepSurface=false)
    {
        thumbnailWarmCancellation?.Cancel();thumbnailWarmCancellation?.Dispose();thumbnailWarmCancellation=null;
        thumbnailWarmTask=null;
        thumbnailItemId=null;
        HideSeekPreview();OnThumbnailIdle(null,new object());thumbnailBitmaps.Clear();thumbnailBitmapOrder.Clear();thumbnailTimes.Clear();
        if(keepSurface){if(thumbnailImage!=null)thumbnailImage.Source=null;thumbnailKey=null;}
        else{thumbnailCanvas=null;thumbnailSurface=null;thumbnailImage=null;thumbnailTime=null;}
    }
}
