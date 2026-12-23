using Microsoft.UI.Xaml;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunPreviewSpeedQaAsync()
    {
        var output=Path.Combine(AppContext.BaseDirectory,"preview-speed-qa.json");var samples=new List<object>();
        try
        {
            await SelectQaDisplayAsync();
            var path=Environment.GetCommandLineArgs().Skip(1).First(File.Exists);
            await OpenLocalFileAsync(path);await Task.Delay(400,lifetime.Token);
            if(selected==null||timeline==null||thumbnailImage==null)throw new InvalidOperationException("Actual playback and preview controls are required");
            thumbnailWarmCancellation?.Cancel();HideSeekPreview();OnThumbnailIdle(null,new object());await DrainThumbnailWorkAsync();
            previewQaSalt=Guid.NewGuid().ToString("N");
            async Task Ready(string kind,double fraction)
            {
                var position=timeline.Maximum*fraction;var before=thumbnailImage.Source;
                var timer=Stopwatch.StartNew();ShowSeekPreview(selected,position,timeline.ActualWidth*fraction);
                var key=thumbnailKey??throw new InvalidOperationException("Preview request was not created");
                while(timer.ElapsedMilliseconds<8000)
                {
                    var owns=thumbnailTimes.ContainsKey(key+".exact")||thumbnailTimes.ContainsKey(key);
                    var visible=thumbnailSurface?.Visibility==Visibility.Visible&&thumbnailImage.Source!=null;
                    if(owns&&visible&&!ReferenceEquals(before,thumbnailImage.Source))break;
                    await Task.Delay(5,lifetime.Token);
                }
                var first=timer.Elapsed.TotalMilliseconds;
                if(first>=8000||thumbnailImage.Source==null)throw new InvalidOperationException(kind+" did not display the requested frame");
                var actual=thumbnailTimes.GetValueOrDefault(key+".exact",thumbnailTimes.GetValueOrDefault(key));
                if(HdrSceneRequested)
                {
                    while(timer.ElapsedMilliseconds<8000)
                    {
                        playerOverlay!.UpdateLayout();await hdrSceneImageTask;
                        await hdrSceneRenderer!.PrepareImagesAsync(playerOverlay,lifetime.Token);hdrSceneDirty=true;PaintHdrScene();
                        if(hdrSceneRenderer.IsImagePrepared(thumbnailImage.Source))break;
                        await Task.Delay(16,lifetime.Token);
                    }
                    if(!hdrSceneRenderer!.IsImagePrepared(thumbnailImage.Source))throw new InvalidOperationException("HDR preview pixels were not prepared: "+JsonSerializer.Serialize(new{width=thumbnailImage.ActualWidth,height=thumbnailImage.ActualHeight,rootWidth=playerOverlay!.ActualWidth,rootHeight=playerOverlay.ActualHeight,file=thumbnailImage.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage bitmap?ArtworkImages.ResolvedFile(bitmap):null,unsupported=hdrSceneRenderer.Unsupported}));
                }
                var presented=timer.Elapsed.TotalMilliseconds;
                double? refinedMilliseconds=null;
                if(Math.Abs(fraction-.55)<.001)
                {
                    var preciseFirst=Math.Abs(actual-PreviewSeconds(position))<=.15;
                    while(!preciseFirst&&timer.ElapsedMilliseconds<8000&&!thumbnailTimes.ContainsKey(key+".exact"))await Task.Delay(5,lifetime.Token);
                    var settled=thumbnailTimes.GetValueOrDefault(key+".exact",actual);
                    if(Math.Abs(settled-PreviewSeconds(position))>.15)throw new InvalidOperationException("Settled preview did not refine");
                    refinedMilliseconds=timer.Elapsed.TotalMilliseconds;
                }
                samples.Add(new{kind,fraction,firstReadyMilliseconds=HdrSceneRequested?presented:first,decodedBitmapMilliseconds=first,presentedMilliseconds=presented,refinedMilliseconds,actualSeconds=actual,requestedSeconds=PreviewSeconds(position),decoder=thumbnailSession!=null,hdrPresented=HdrSceneRequested});
                HideSeekPreview();await DrainThumbnailWorkAsync();
            }
            await Ready("cold-decoder-and-cache",.21);
            foreach(var value in new[]{.28,.37,.46,.55,.64,.73})await Ready("warm-decoder-new-frame",value);
            thumbnailImage.Source=null;await Ready("memory-cache",.37);
            OnThumbnailIdle(null,new object());await DrainThumbnailWorkAsync();thumbnailBitmaps.Clear();thumbnailBitmapOrder.Clear();thumbnailTimes.Clear();thumbnailImage.Source=null;
            await Ready("disk-cache-decoder-released",.46);
            if(thumbnailSession!=null)throw new InvalidOperationException("A disk cache hit recreated the decoder");
            await Ready("cold-decoder-after-idle",.81);
            // Use only the salted QA namespace. A truncated JPEG and a
            // non-finite timestamp must each be replaceable on the first try.
            foreach(var fraction in new[]{.16,.84})
            {
                var cacheKey=PreviewKey(selected,PreviewSeconds(timeline.Maximum*fraction));
                var jpeg=Path.Combine(thumbnailDirectory,cacheKey+".jpg");
                await File.WriteAllBytesAsync(jpeg,[0xff,0xd8,0xff],lifetime.Token);
                await File.WriteAllTextAsync(jpeg+".time",fraction<.5?"12":"NaN",lifetime.Token);
                await Ready(fraction<.5?"corrupt-image-recovered":"corrupt-time-recovered",fraction);
                if(new FileInfo(jpeg).Length<100||!thumbnailTimes.TryGetValue(cacheKey,out var time)||
                   !double.IsFinite(time)||Math.Abs(time-PreviewSeconds(timeline.Maximum*fraction))>15)
                    throw new InvalidOperationException("Corrupted preview was not replaced with the correct frame");
            }
            // Queue actual hover requests faster than decoding can complete.
            // The final picture must belong to the last position, with no
            // stale completion replacing it and no seek of the playing video.
            var playbackBefore=player.Snapshot.Position.TotalSeconds;
            var scrub=Stopwatch.StartNew();
            foreach(var value in new[]{.12,.22,.32,.42,.52,.62,.72,.82,.92})
            {ShowSeekPreview(selected,timeline.Maximum*value,timeline.ActualWidth*value);await Task.Delay(16,lifetime.Token);}
            var finalKey=thumbnailKey!;
            while(scrub.ElapsedMilliseconds<8000&&!thumbnailTimes.ContainsKey(finalKey)&&!thumbnailTimes.ContainsKey(finalKey+".exact"))await Task.Delay(5,lifetime.Token);
            if(!thumbnailTimes.ContainsKey(finalKey)&&!thumbnailTimes.ContainsKey(finalKey+".exact"))throw new InvalidOperationException("Rapid preview movement did not converge on the latest request");
            var playbackAfter=player.Snapshot.Position.TotalSeconds;
            if(Math.Abs(playbackAfter-playbackBefore)>scrub.Elapsed.TotalSeconds+5)throw new InvalidOperationException("Preview movement sought the playing video");
            samples.Add(new{kind="rapid-hover-latest-frame",requests=9,firstReadyMilliseconds=scrub.Elapsed.TotalMilliseconds,playbackBefore,playbackAfter});
            HideSeekPreview();OnThumbnailIdle(null,new object());await DrainThumbnailWorkAsync();await ClosePlayerAsync();
            await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed=true,samples,display=displayColor,scope="Actual thumbnail decode, bitmap readiness, cache tiers and latest-request behavior; times exclude physical display scanout"},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed=false,samples,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
        finally{previewQaSalt="";HideSeekPreview();}
    }
}
