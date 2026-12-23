using Luma.Core;
using Luma.Infrastructure;
namespace Luma.App;
public sealed partial class MainWindow
{
    private readonly SemaphoreSlim traktPlaybackGate=new(1,1);
    private MediaItem? traktPlayingItem;
    private string? traktLastAction;
    private DateTimeOffset traktLastReport;
    private bool switchingPlayerGpu;
    private Task traktLastSend=Task.CompletedTask;
    private readonly HttpClient traktPlaybackHttp=new(){Timeout=TimeSpan.FromSeconds(15)};
    private TraktService? traktPlaybackService;
    private string traktClientSignature="";
    private void StartTraktPlayback(MediaItem item)
    {
        if(StartupTrace.LocalQa)return;
        if(traktPlayingItem?.Id!=item.Id){traktPlayingItem=item;traktLastAction=null;}
        UpdateTraktPlayback(player.Snapshot);
    }
    private void UpdateTraktPlayback(PlaybackSnapshot snapshot,bool stop=false)
    {
        var item=traktPlayingItem;
        if(item==null||!TraktConnected||!preferences.GetToggle("自动记录播放",true)||snapshot.Duration.TotalSeconds<=0)return;
        var action=stop||snapshot.State==PlaybackState.Ended?"stop":snapshot.State==PlaybackState.Playing?"start":snapshot.State==PlaybackState.Paused?"pause":null;
        if(action==null||action==traktLastAction&&(action!="start"||DateTimeOffset.UtcNow-traktLastReport<TimeSpan.FromMinutes(5)))return;
        traktLastAction=action;traktLastReport=DateTimeOffset.UtcNow;
        traktLastSend=SendTraktPlaybackAsync(item,action,snapshot.Position.TotalSeconds/snapshot.Duration.TotalSeconds*100);
        if(stop)traktPlayingItem=null;
    }
    private async Task FlushTraktPlaybackAsync()
    {
        UpdateTraktPlayback(player.Snapshot,true);
        try{await traktLastSend.WaitAsync(TimeSpan.FromSeconds(3));}catch(TimeoutException){}
    }
    private async Task SendTraktPlaybackAsync(MediaItem item,string action,double progress)
    {
        try
        {
            await traktPlaybackGate.WaitAsync(lifetime.Token);
            try
            {
                if(TraktSavedToken() is not {} token)return;
                var client=token.ClientId??Credential("Trakt");var secret=token.RedirectUri==null?Credential("TraktSecret"):"";
                var signature=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(client+"|"+secret+"|"+token.RedirectUri)));
                if(traktPlaybackService==null||signature!=traktClientSignature){traktPlaybackService=TraktClient(traktPlaybackHttp,token);traktClientSignature=signature;}
                SaveTraktToken(await traktPlaybackService.ScrobbleAsync(item,token,action,progress,lifetime.Token));
            }
            finally{traktPlaybackGate.Release();}
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(ex is HttpRequestException or IOException or System.Text.Json.JsonException)
        {DispatcherQueue.TryEnqueue(()=>Notify("Trakt 播放记录发送失败，观看进度已保存在本机"));}
    }
}
