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
            if(Path.IsPathFullyQualified(item.Path)&&!await Task.Run(()=>BluRayMedia.RevisionPath(item.Path)!=null,ct).WaitAsync(ct))return;
            ct.ThrowIfCancellationRequested();
            if(selected?.Id!=item.Id||thumbnailSession!=null)return;
            var seconds=PreviewSeconds(start??(playerOverlay==null?item.PositionSeconds:player.Snapshot.Position.TotalSeconds));
            var key=PreviewKey(item,seconds);var path=Path.Combine(thumbnailDirectory,key+".jpg");
            if(await TryReadCachedPreviewAsync(key+".exact",ct)||await TryReadCachedPreviewAsync(key,ct))return;
            ct.ThrowIfCancellationRequested();
            if(selected?.Id!=item.Id||thumbnailSession!=null||thumbnailKey!=null)return;
            session=thumbnailSession=MpvPlayerController.CreateThumbnailSession(ResolvePlayback(item),PlaybackHeaders(item));
            var actual=await session.CreateFastAsync(seconds,path,ct);
            await RememberPreviewAsync(path,key,actual,ct);
            ct.ThrowIfCancellationRequested();if(selected?.Id!=item.Id||thumbnailSession!=session)return;
            prepared=true;
            if(thumbnailKey==null)ScheduleThumbnailIdle();
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(IsPreviewError(ex)){StartupTrace.Mark("preview-warm-failed",new{type=ex.GetType().Name});}
        finally
        {
            // A real hover can adopt the warming session while its first
            // request is being cancelled. Only retire it if it is still idle.
            if(!prepared&&session!=null&&ReferenceEquals(thumbnailSession,session)&&thumbnailKey==null)
            {thumbnailSession=null;await session.DisposeAsync();}
        }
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
        thumbnailSurface=PlayerGlass(content,14,panel:true);thumbnailSurface.Visibility=Visibility.Collapsed;thumbnailCanvas.Children.Add(thumbnailSurface);playerChrome!.Children.Add(thumbnailCanvas);
        timeline!.Hovered+=(seconds,x)=>{if(selected is {} current)ShowSeekPreview(current,seconds,x);};timeline.HoverEnded+=HideSeekPreview;
    }
    private double PreviewSeconds(double position)
    {
        var maximum=timeline?.Maximum??selected?.DurationSeconds??1;
        var interval=Math.Clamp(maximum/Math.Max(1,timeline?.ActualWidth??1000),1,5);
        return Math.Floor(Math.Clamp(position,0,Math.Max(0,maximum-.1))/interval)*interval;
    }
    private static string previewQaSalt="";
    private static string PreviewKey(MediaItem item,double seconds)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        FormattableString.Invariant($"v6|{previewQaSalt}{item.Id}|{item.Path}|{item.FileSize}|{item.Technical?.FileModifiedAt.UtcTicks}|{item.Technical?.Hdr}|{seconds:R}"))));
    private void ShowSeekPreview(MediaItem item,double position,double x)
    {
        if(timeline==null||playerChrome==null||thumbnailSurface==null||thumbnailCanvas==null)return;
        TouchPlayer();thumbnailIdleTimer?.Stop();
        var seconds=PreviewSeconds(position);
        var origin=timeline.TransformToVisual(thumbnailCanvas).TransformPoint(new Windows.Foundation.Point(x,0));
        Canvas.SetLeft(thumbnailSurface,Math.Clamp(origin.X-105,8,Math.Max(8,playerChrome.ActualWidth-218)));Canvas.SetTop(thumbnailSurface,Math.Max(8,origin.Y-156));
        // Keep the last decoded picture and its actual time while a new request
        // runs. The first popup remains hidden until a real bitmap is ready.
        if(thumbnailKey!=null&&thumbnailImage?.Source!=null)thumbnailSurface.Visibility=Visibility.Visible;
        var key=PreviewKey(item,seconds);
        if(thumbnailKey==key)return;
        var continuingHover = thumbnailKey != null;
        thumbnailKey=key;
        thumbnailCancellation?.Cancel();thumbnailCancellation?.Dispose();thumbnailCancellation=new();
        if(TryDisplayCachedPreview(key+".exact")){StartupTrace.RecordDuration("preview-memory-hit",0);return;}
        TryDisplayCachedPreview(key);
        TrackThumbnailWork(LoadSeekPreviewAsync(item,seconds,key,continuingHover,thumbnailCancellation.Token));
    }
    private async Task LoadSeekPreviewAsync(MediaItem item,double seconds,string key,bool continuingHover,CancellationToken ct)
    {
        try
        {
            var timer=Stopwatch.StartNew();
            var path=Path.Combine(thumbnailDirectory,key+".jpg");
            var exactPath=Path.Combine(thumbnailDirectory,key+".exact.jpg");
            if(await TryReadCachedPreviewAsync(key+".exact",ct))
            {
                if(!ct.IsCancellationRequested&&thumbnailKey==key&&TryDisplayCachedPreview(key+".exact"))
                    StartupTrace.RecordDuration("preview-disk-hit",timer.Elapsed.TotalMilliseconds);
                return;
            }
            if(!await TryReadCachedPreviewAsync(key,ct))
            {
                // Coalesce nearby pointer events before issuing an expensive uncached seek.
                await Task.Delay(continuingHover ? 48 : 12, ct);
                ct.ThrowIfCancellationRequested();if(playerOverlay==null||selected?.Id!=item.Id||thumbnailKey!=key)return;
                thumbnailSession??=MpvPlayerController.CreateThumbnailSession(ResolvePlayback(item),PlaybackHeaders(item));
                var actual=await thumbnailSession.CreateFastAsync(seconds,path,ct);
                await RememberPreviewAsync(path,key,actual,ct);
            }
            ct.ThrowIfCancellationRequested();if(thumbnailKey!=key||!TryDisplayCachedPreview(key))return;
            StartupTrace.RecordDuration("preview-fast-ready",timer.Elapsed.TotalMilliseconds);
            if(Math.Abs(thumbnailTimes[key]-seconds)<=.15)return;
            // Rapid movement only decodes a nearby keyframe. Refine after the pointer settles.
            await Task.Delay(250,ct);
            ct.ThrowIfCancellationRequested();if(playerOverlay==null||selected?.Id!=item.Id||thumbnailKey!=key)return;
            thumbnailSession??=MpvPlayerController.CreateThumbnailSession(ResolvePlayback(item),PlaybackHeaders(item));
            var refined=await thumbnailSession.CreateBestAvailableAsync(seconds,exactPath,ct);
            await RememberPreviewAsync(exactPath,key+".exact",refined,ct);
            ct.ThrowIfCancellationRequested();if(thumbnailKey!=key||!TryDisplayCachedPreview(key+".exact"))return;
            StartupTrace.RecordDuration("preview-refined-ready",timer.Elapsed.TotalMilliseconds);
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(IsPreviewError(ex))
        {
            StartupTrace.Mark("preview-load-failed",new{type=ex.GetType().Name});
            if(!ct.IsCancellationRequested&&thumbnailKey==key&&!TryDisplayCachedPreview(key))
            {
                thumbnailKey=null;
                if(thumbnailSurface!=null)thumbnailSurface.Visibility=Visibility.Collapsed;
            }
        }
    }
    private bool TryDisplayCachedPreview(string cacheKey)
    {
        if(thumbnailImage==null||thumbnailSurface==null||!thumbnailBitmaps.TryGetValue(cacheKey,out var bitmap)||!thumbnailTimes.TryGetValue(cacheKey,out var actual))return false;
        thumbnailImage.Source=bitmap;thumbnailTime!.Text=PlayerClock(TimeSpan.FromSeconds(actual));thumbnailSurface.Visibility=Visibility.Visible;return true;
    }
    private static bool IsPreviewError(Exception ex)=>ex is IOException or UnauthorizedAccessException or
        InvalidOperationException or TimeoutException or ArgumentException or System.Runtime.InteropServices.COMException;
    private async Task<bool> TryReadCachedPreviewAsync(string cacheKey,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(thumbnailBitmaps.ContainsKey(cacheKey)&&thumbnailTimes.ContainsKey(cacheKey))return true;
        var path=Path.Combine(thumbnailDirectory,cacheKey+".jpg");
        if(!File.Exists(path)||!File.Exists(path+".time"))return false;
        try
        {
            var text=await File.ReadAllTextAsync(path+".time",ct);
            if(!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var actual)||
               !double.IsFinite(actual)||actual<0||actual>=TimeSpan.MaxValue.TotalSeconds)return false;
            await ReadPreviewBitmapAsync(path,cacheKey,ct);
            ct.ThrowIfCancellationRequested();thumbnailTimes[cacheKey]=actual;return true;
        }
        catch(Exception ex)when(IsPreviewError(ex))
        {
            // The cache can be evicted or damaged independently of the
            // movie. Let this same request regenerate it in the decoder.
            StartupTrace.Mark("preview-cache-miss",new{type=ex.GetType().Name});return false;
        }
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
            if(bitmap.PixelWidth<1||bitmap.PixelHeight<1)throw new IOException("Empty preview frame");
            if(thumbnailBitmaps.TryAdd(cacheKey,bitmap))thumbnailBitmapOrder.Enqueue(cacheKey);
            else bitmap=thumbnailBitmaps[cacheKey];
            while(thumbnailBitmapOrder.Count>64){var expired=thumbnailBitmapOrder.Dequeue();thumbnailBitmaps.Remove(expired);thumbnailTimes.Remove(expired);}
        }
        return bitmap;
    }
    private async Task RememberPreviewAsync(string path,string cacheKey,double actual,CancellationToken ct)
    {
        if(!double.IsFinite(actual)||actual<0||actual>=TimeSpan.MaxValue.TotalSeconds)throw new IOException("Invalid preview time");
        // A partial timestamp must never be treated as a different valid
        // position if the pointer moves while we write it.
        var timeFile=path+".time";
        var staging=timeFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            await File.WriteAllTextAsync(staging,actual.ToString("R",CultureInfo.InvariantCulture),ct);
            File.Move(staging,timeFile,true);
        }
        finally{try{File.Delete(staging);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}}
        await ReadPreviewBitmapAsync(path,cacheKey,ct);
        ct.ThrowIfCancellationRequested();thumbnailTimes[cacheKey]=actual;
        if(DateTimeOffset.UtcNow-lastThumbnailCleanup<=TimeSpan.FromSeconds(30))return;
        lastThumbnailCleanup=DateTimeOffset.UtcNow;
        // The HDR renderer resolves the original file again on a device
        // change, even when XAML still has a decoded bitmap in memory.
        var resident=thumbnailBitmaps.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _=Task.Run(()=>TrimPreviewCache(resident));
    }
    private void TrimPreviewCache(HashSet<string> resident)
    {
        try
        {
            foreach(var file in new DirectoryInfo(thumbnailDirectory).EnumerateFiles("*.jpg")
                .Where(f=>!resident.Contains(Path.GetFileNameWithoutExtension(f.Name)))
                .OrderByDescending(f=>f.LastWriteTimeUtc).Skip(Math.Max(0,128-resident.Count)))
            {
                try{file.Delete();File.Delete(file.FullName+".time");}
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
            }
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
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
        // Retain decoded pictures, release the decoder and reference frames.
        thumbnailIdleTimer.Stop();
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
