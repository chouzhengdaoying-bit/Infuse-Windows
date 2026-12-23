using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Luma.Core;
namespace Luma.Infrastructure;
public sealed class MediaInfoProbe(string executable) : IMediaProbe
{
    public async Task<MediaTechnical?> ProbeAsync(string path,CancellationToken ct)
    {
        if(!Path.IsPathFullyQualified(path))return null;
        ct.ThrowIfCancellationRequested();
        var image=BluRayMedia.IsImage(path);
        var disc=image?path:BluRayMedia.Root(path);
        var file=new FileInfo(disc==null||image?path:Path.Combine(disc,"BDMV","index.bdmv"));
        if(!file.Exists)return null;
        using var title=disc==null?null:BluRayTitle.TryOpen(disc);
        if(image&&title==null)return null;
        var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,RedirectStandardInput=image,StandardOutputEncoding=Encoding.UTF8};
        start.ArgumentList.Add("--Output=JSON");start.ArgumentList.Add("--ParseSpeed=0.3");
        start.ArgumentList.Add(image?"-":path);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var process=Process.Start(start)??throw new IOException("无法启动媒体信息读取器");
        try
        {
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error=process.StandardError.ReadToEndAsync(timeout.Token);
            if(image)
            {
                using var input=process.StandardInput;
                try{await title!.WriteProbeAsync(input.BaseStream,timeout.Token).ConfigureAwait(false);}
                catch(IOException) when(process.HasExited&&process.ExitCode==0){} // Early format detection.
            }
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await error.ConfigureAwait(false);
            if(process.ExitCode!=0)throw new IOException("视频参数读取失败");
            var info=Parse(await output.ConfigureAwait(false),file.Length,file.LastWriteTimeUtc);
            if(info==null||title==null)return info;
            // A pipe has no declared length. Its guessed duration / bitrate
            // can be enormous. Use the actual playlist duration for playback.
            return info with{DurationSeconds=title.Duration,BitRate=image?0:info.BitRate};
        }
        catch
        {
            if(!process.HasExited)process.Kill(entireProcessTree:true);
            throw;
        }
    }
    public static MediaTechnical? Parse(string json,long fileSize,DateTimeOffset modified)
    {
        using var doc=JsonDocument.Parse(json);
        if(!doc.RootElement.TryGetProperty("media",out var media)||!media.TryGetProperty("track",out var array))return null;
        var tracks=array.EnumerateArray().ToArray();
        string S(JsonElement j,string key)=>j.ValueKind==JsonValueKind.Object&&j.TryGetProperty(key,out var v)?v.ToString():"";
        double N(JsonElement j,string key)=>double.TryParse(S(j,key),NumberStyles.Any,CultureInfo.InvariantCulture,out var d)?d:0;
        var general=tracks.FirstOrDefault(x=>S(x,"@type")=="General");var video=tracks.FirstOrDefault(x=>S(x,"@type")=="Video");
        if(video.ValueKind==JsonValueKind.Undefined)return null;
        string Codec(JsonElement j){var format=S(j,"Format_Commercial_IfAny");if(format.Length==0)format=S(j,"Format");return format switch{"AVC"=>"H.264","HEVC"=>"H.265","DTS-HD Master Audio"=>"DTS-HD MA","Dolby TrueHD with Dolby Atmos"=>"TrueHD / Atmos",_=>format};}
        var audio=tracks.Where(x=>S(x,"@type")=="Audio").Select(x=>{
            var count=(int)N(x,"Channels");var layout=S(x,"ChannelLayout");var channels=count>0?(layout.Contains("LFE")?$"{count-1}.1":$"{count}.0"):"";
            return new MediaTrack(Codec(x),S(x,"Language"),channels,S(x,"Title"),S(x,"Default")=="Yes");}).ToArray();
        var subtitles=tracks.Where(x=>S(x,"@type")=="Text").Select(x=>new MediaTrack(S(x,"Format"),S(x,"Language"),"",S(x,"Title"),S(x,"Default")=="Yes")).ToArray();
        var hdr=S(video,"HDR_Format");var profile=S(video,"HDR_Format_Profile");var compatibility=S(video,"HDR_Format_Compatibility");
        if(hdr.Contains("Dolby Vision")){var match=System.Text.RegularExpressions.Regex.Match(profile,@"dv(?:he|av)\.(\d+)");hdr="Dolby Vision"+(match.Success?$" P{int.Parse(match.Groups[1].Value)}":"")+(compatibility.Contains("HDR10")?" / HDR10":"");}
        else if(hdr.Contains("2094")||compatibility.Contains("HDR10+"))hdr="HDR10+";
        else if(hdr.Contains("2086")||compatibility.Contains("HDR10")||S(video,"transfer_characteristics")=="PQ")hdr="HDR10";
        else if(S(video,"transfer_characteristics").Contains("HLG"))hdr="HLG";
        else if(hdr.Length==0&&S(video,"transfer_characteristics").Length>0)hdr="SDR";
        return new(Codec(video),(int)N(video,"Width"),(int)N(video,"Height"),N(video,"FrameRate"),(int)N(video,"BitDepth"),(long)N(general,"OverallBitRate"),hdr,S(video,"colour_primaries"),audio,subtitles,N(general,"Duration"),fileSize,modified);
    }
}
