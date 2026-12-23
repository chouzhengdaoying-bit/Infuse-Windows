using Microsoft.UI.Xaml;
using System.Diagnostics;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task CheckPreviewIdleQaAsync(List<object> report)
    {
        if(selected==null||timeline==null||playerChrome==null||thumbnailCanvas==null||thumbnailSurface==null||thumbnailImage==null)throw new InvalidOperationException("Preview check requires actual playback: "+System.Text.Json.JsonSerializer.Serialize(new{selected=selected!=null,timeline=timeline!=null,chrome=playerChrome!=null,canvas=thumbnailCanvas!=null,surface=thumbnailSurface!=null,image=thumbnailImage!=null}));
        thumbnailWarmCancellation?.Cancel();HideSeekPreview();OnThumbnailIdle(null,new object());await DrainThumbnailWorkAsync();
        playerChrome.Visibility=Visibility.Collapsed;TouchPlayer();await Task.Delay(1000,lifetime.Token);
        if(thumbnailSession!=null)throw new InvalidOperationException("Control reveal recreated an idle preview decoder");
        var position=PreviewSeconds(Math.Min(timeline.Maximum-1,Math.Max(17,timeline.Maximum*.37)));
        var clock=Stopwatch.StartNew();ShowSeekPreview(selected,position,timeline.ActualWidth*.37);var key=thumbnailKey??throw new InvalidOperationException("Preview hover did not create a request");
        while(clock.Elapsed<TimeSpan.FromSeconds(8))
        {
            if(thumbnailSurface?.Visibility==Visibility.Visible&&thumbnailImage?.Source!=null&&(thumbnailTimes.ContainsKey(key)||thumbnailTimes.ContainsKey(key+".exact")))break;
            await Task.Delay(20,lifetime.Token);
        }
        if(thumbnailImage?.Source==null||thumbnailSurface?.Visibility!=Visibility.Visible||!(thumbnailTimes.ContainsKey(key)||thumbnailTimes.ContainsKey(key+".exact")))throw new InvalidOperationException("Timeline preview did not recover after idle decoder release: "+System.Text.Json.JsonSerializer.Serialize(new{key,thumbnailKey,hasImage=thumbnailImage?.Source!=null,visible=thumbnailSurface?.Visibility.ToString(),times=thumbnailTimes.Keys.ToArray(),session=thumbnailSession!=null}));
        report.Add(new{scene="preview-idle-recovery",revealCreatesDecoder=false,previewReadyMilliseconds=clock.Elapsed.TotalMilliseconds,decoded=thumbnailSession!=null});
        HideSeekPreview();OnThumbnailIdle(null,new object());await DrainThumbnailWorkAsync();
    }
}
