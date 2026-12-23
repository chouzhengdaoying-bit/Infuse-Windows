using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;
internal static class AmdEnhancementCheck
{
    internal static async Task RunAsync(string path,string report,bool nativeHdr=false)
    {
        using var host=new PlaybackTestWindow.MessageWindow();host.Resize(1280,720);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>MotionInterpolationPolicy.IsAmd(x.Name)).Name;
        var display=host.MoveToGpu(adapter);
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        var media=new MediaItem{Id="amf-enhancement",Title="AMF enhancement",Path=Path.GetFullPath(path),OriginalLanguage="en"};
        var rows=new List<object>();
        foreach(var hdr in new[]{false,true})
        {
            await player.OpenAsync(media,new(RenderBackend.D3D11,GpuAdapter:adapter,GpuLuid:display.Luid,Volume:0,StartSeconds:120,UseGpuNext:true,HdrOutput:"srgb",DisplayHdrEnabled:hdr,
                AmdSuperResolutionMode:VideoEnhancementMode.Enabled,AmdHdrMode:hdr?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled));
            await player.PlayAsync();await Task.Delay(1800);
            if(!player.GpuAdapterVerified||player.GpuAdapter!=adapter||!player.AmdSuperResolutionActive||player.AmdHdrActive!=(hdr&&!nativeHdr)||nativeHdr&&player.AmdHdrFrames!=0||player.AmdSdkFailure!=null||player.NvidiaSdkRequested||player.NvidiaVfgRequested||player.Decoder=="nvdec")
                throw new Exception($"AMF path did not run on AMD: adapter={player.GpuAdapter}, sr={player.AmdSuperResolutionActive}/{player.AmdSuperResolutionFrames}, hdr={player.AmdHdrActive}/{player.AmdHdrFrames}, error={player.AmdSdkFailure}, decoder={player.Decoder}");
            await player.PauseAsync();var frame=player.CaptureFrame(480,reducedReadback:false);
            if(frame.Bgra.Length==0||frame.Bgra.Where((_,i)=>i%4!=3).Max()<20)throw new Exception("AMF capture is empty");
            var srFrames=player.AmdSuperResolutionFrames;var hdrFrames=player.AmdHdrFrames;
            await player.ConfigureAmdEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Disabled,hdr);
            await player.PlayAsync();await Task.Delay(700);
            if(player.AmdSuperResolutionActive||player.AmdHdrActive)throw new Exception("AMF off state remained active");
            await player.SeekAsync(TimeSpan.FromSeconds(150));await Task.Delay(350);
            await player.ConfigureAmdEnhancementsAsync(VideoEnhancementMode.Automatic,VideoEnhancementMode.Automatic,false);await Task.Delay(700);
            var source=player.ObservedDiagnostics;
            if(source.SourceWidth<=0||source.SourceHeight<=0)throw new Exception("Missing decoder dimensions for AMF auto check");
            var below4k=Math.Max(source.SourceWidth,source.SourceHeight)<3840&&Math.Min(source.SourceWidth,source.SourceHeight)<2160;
            if(player.AmdSuperResolutionActive!=below4k||player.AmdHdrActive||player.AmdSdkFailure!=null)
                throw new Exception($"AMF auto on SDR display: {source.SourceWidth}x{source.SourceHeight}, expected sr={below4k}, actual sr={player.AmdSuperResolutionActive}, hdr={player.AmdHdrActive}, error={player.AmdSdkFailure}");
            rows.Add(new{hdr,adapter,display,verified=player.GpuAdapterVerified,srFrames,hdrFrames,decoder=player.Decoder,vo=player.VideoOutput,frame.Width,frame.Height,frameBytes=frame.Bgra.Length,
                source.SourceWidth,source.SourceHeight,expectedAutoSr=below4k,autoSr=player.AmdSuperResolutionActive,autoHdr=player.AmdHdrActive,position=player.Snapshot.Position.TotalSeconds});
            await player.CloseAsync();
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{rows,nativeHdrBypass=nativeHdr,scope="Actual AMD D3D11 device on the physical display attached to AMD; AMF VideoSR and SDR-to-PQ mapping or native-HDR bypass, SDR readback, on/off/auto and seek. Physical HDR display luminance is separate."},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS AMD AMF VideoSR/HDR mapping, hardware decoder, on/off/auto, seek and nonempty frame");
    }
}
