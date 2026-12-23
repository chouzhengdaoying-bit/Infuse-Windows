using Luma.Core;
using Luma.Infrastructure;
namespace Luma.App;
public sealed partial class MainWindow
{
    private PreparedPlayback? preparedSourcePlayback;
    private MediaSource? preparedSource;
    private readonly NfsPlaybackGateway nfsGateway=new();
    private Task sourceStopTask=Task.CompletedTask;
    private async Task PrepareSourcePlaybackAsync(MediaItem item,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(switchingPlayerGpu&&preparedSourcePlayback?.Media.Id==item.Id)return;
        preparedSourcePlayback=null;preparedSource=sources.FirstOrDefault(s=>s.Id==item.SourceId);
        if(preparedSource==null)return;
        var secret=SourceSecret(preparedSource.Id);
        if(preparedSource.Kind==SourceKind.Nfs&&preparedSource.Location.StartsWith("nfs://",StringComparison.OrdinalIgnoreCase))
        {preparedSourcePlayback=new(await nfsGateway.RegisterAsync(preparedSource,item,secret,ct),[]);return;}
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(30)};var network=new NetworkMediaSources(http,"");
        if(preparedSource.Kind==SourceKind.Cloud&&preparedSource.Location.StartsWith("cloud://",StringComparison.OrdinalIgnoreCase))
        {var cloud=new CloudMediaSources(http);secret=await cloud.RefreshAsync(preparedSource.Provider??"",secret,ct);ct.ThrowIfCancellationRequested();SaveSourceSecret(preparedSource.Id,secret);preparedSourcePlayback=await cloud.ResolveAsync(preparedSource,item,secret,ct);}
        else if(preparedSource.Kind is SourceKind.Plex or SourceKind.Emby or SourceKind.Jellyfin)
        {
            secret=await network.AuthenticateAsync(preparedSource,secret,ct);ct.ThrowIfCancellationRequested();SaveSourceSecret(preparedSource.Id,secret);
            var bandwidth=preferences.GetChoice("转码码率","20 Mbps")=="8 Mbps"?8_000_000:preferences.GetChoice("转码码率","20 Mbps")=="40 Mbps"?40_000_000:20_000_000;
            preparedSourcePlayback=await network.PreparePlaybackAsync(preparedSource,item,secret,preferences.GetChoice("服务器播放方式","自动"),bandwidth,ct);
        }
    }
    private void ReleaseSourcePlayback()
    {
        if(switchingPlayerGpu)return;
        var playback=preparedSourcePlayback;var source=preparedSource;preparedSourcePlayback=null;preparedSource=null;nfsGateway.Clear();
        if(playback?.StopUrl!=null&&source!=null)sourceStopTask=StopSourcePlaybackAsync(source,playback);
    }
    private static async Task StopSourcePlaybackAsync(MediaSource source,PreparedPlayback playback)
    {
        try{using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(5)};await new NetworkMediaSources(http,"").StopPlaybackAsync(source,playback,SourceSecret(source.Id),default);}
        catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or IOException){}
    }
}
