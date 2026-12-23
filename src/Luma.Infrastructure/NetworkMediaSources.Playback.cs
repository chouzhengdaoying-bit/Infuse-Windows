using Luma.Core;
using System.Net.Http.Json;
namespace Luma.Infrastructure;
public record PreparedPlayback(MediaItem Media,IReadOnlyList<string> Headers,string? StopUrl=null,string SessionId="");
public sealed partial class NetworkMediaSources
{
    public async Task<PreparedPlayback> PreparePlaybackAsync(MediaSource source,MediaItem item,SourceCredentials c,string mode,int bitrate,CancellationToken ct)
    {
        var id=item.RemoteId;
        if(string.IsNullOrEmpty(id)||source.Kind is not(SourceKind.Plex or SourceKind.Emby or SourceKind.Jellyfin))return new(item,Headers(source,c));
        var session=Guid.NewGuid().ToString("N");
        if(source.Kind==SourceKind.Plex)
        {
            // libmpv can direct-play all supported files. Transcoding is explicit for bandwidth/device limits.
            if(mode!="转码")return new(item,Headers(source,c));
            var query=new Dictionary<string,string>{["path"]="/library/metadata/"+id,["mediaIndex"]="0",["partIndex"]="0",["protocol"]="hls",["directPlay"]="0",["directStream"]="1",["videoCodec"]="h264",["audioCodec"]="aac",["maxVideoBitrate"]=(bitrate/1000).ToString(),["session"]=session,["X-Plex-Client-Identifier"]="Winfuse-Windows",["X-Plex-Platform"]="Windows",["X-Plex-Product"]="Winfuse",["hasMDE"]="1"};
            var path="video/:/transcode/universal/start.m3u8?"+string.Join('&',query.Select(x=>Uri.EscapeDataString(x.Key)+"="+Uri.EscapeDataString(x.Value)));
            return new(item with{Path=new Uri(Root(source),path).AbsoluteUri},Headers(source,c),new Uri(Root(source),"video/:/transcode/universal/stop?session="+session).AbsoluteUri,session);
        }
        var profile=new{
            Name="Winfuse",MaxStreamingBitrate=bitrate,
            DirectPlayProfiles=new[]{new{Container="mkv,mp4,m4v,mov,avi,webm,ts,m2ts",Type="Video",VideoCodec="h264,hevc,av1,vp9,mpeg2video,mpeg4",AudioCodec="aac,ac3,eac3,dts,truehd,flac,opus,vorbis,mp3,pcm_s16le"}},
            TranscodingProfiles=new[]{new{Container="ts",Type="Video",Protocol="hls",VideoCodec="h264",AudioCodec="aac",Context="Streaming",MaxAudioChannels="2",MinSegments=2,BreakOnNonKeyFrames=false}},
            SubtitleProfiles=new[]{new{Format="srt",Method="External"},new{Format="ass",Method="External"},new{Format="vtt",Method="External"}}
        };
        using var request=Request(source,c,HttpMethod.Post,new Uri(Root(source),$"Items/{Uri.EscapeDataString(id)}/PlaybackInfo").AbsoluteUri);
        request.Content=JsonContent.Create(new{UserId=c.UserId,DeviceProfile=profile,StartTimeTicks=0,MaxStreamingBitrate=bitrate,EnableDirectPlay=mode!="转码",EnableDirectStream=mode!="转码",EnableTranscoding=mode!="直放",AllowVideoStreamCopy=mode!="转码",AllowAudioStreamCopy=mode!="转码",AutoOpenLiveStream=true});
        using var response=await http.SendAsync(request,ct);response.EnsureSuccessStatusCode();using var doc=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));var j=doc.RootElement;
        if(S(j,"ErrorCode").Length>0)throw new IOException("服务器无法准备播放："+S(j,"ErrorCode"));
        var media=A(P(j,"MediaSources")).OrderByDescending(x=>bool.TryParse(S(x,mode=="转码"?"SupportsTranscoding":"SupportsDirectPlay"),out var enabled)&&enabled).FirstOrDefault();
        if(media.ValueKind!=System.Text.Json.JsonValueKind.Object)throw new IOException("服务器没有返回可播放的版本。");
        var playId=S(j,"PlaySessionId");var transcode=S(media,"TranscodingUrl");var direct=S(media,"SupportsDirectPlay")=="True"||S(media,"SupportsDirectPlay")=="true";
        if(mode!="转码"&&direct)return new(item with{Path=new Uri(Root(source),$"Videos/{id}/stream?static=true&MediaSourceId={Uri.EscapeDataString(S(media,"Id"))}").AbsoluteUri},Headers(source,c));
        if(mode=="直放"||transcode.Length==0)throw new IOException("服务器不支持当前播放方式，请选择自动或转码。");
        var root=Root(source);var url=new Uri(root,transcode.StartsWith(root.AbsolutePath,StringComparison.OrdinalIgnoreCase)?transcode:transcode.TrimStart('/'));
        if(url.UserInfo.Length>0||url.GetLeftPart(UriPartial.Authority)!=root.GetLeftPart(UriPartial.Authority))throw new IOException("服务器返回了不同地址的转码路径。");
        return new(item with{Path=url.AbsoluteUri},Headers(source,c),new Uri(Root(source),$"Videos/ActiveEncodings?deviceId=Winfuse-Windows&playSessionId={Uri.EscapeDataString(playId)}").AbsoluteUri,playId);
    }
    public async Task StopPlaybackAsync(MediaSource source,PreparedPlayback playback,SourceCredentials c,CancellationToken ct)
    {
        if(playback.StopUrl==null)return;
        using var request=Request(source,c,source.Kind==SourceKind.Plex?HttpMethod.Get:HttpMethod.Delete,playback.StopUrl);
        using var response=await http.SendAsync(request,ct);response.EnsureSuccessStatusCode();
    }
}
