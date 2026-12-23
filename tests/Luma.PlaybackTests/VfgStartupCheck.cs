using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class VfgStartupCheck
{
    internal static async Task RunAsync(string path,string report)
    {
        using var window=new PlaybackTestWindow.MessageWindow();window.Resize(1280,720);
        var adapter=(await new WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var item=new MediaItem{Id="vfg-startup",Title="VFG startup",Path=Path.GetFullPath(path)};
        var options=new PlaybackOptions(RenderBackend.D3D11,NvidiaSdk:true,UseGpuNext:true,GpuAdapter:adapter,Volume:0,StartSeconds:0,
            NvidiaVfg:true,SuperResolutionMode:VideoEnhancementMode.Automatic,RtxHdrMode:VideoEnhancementMode.Automatic,
            DisplayHdrEnabled:true,HdrOutput:"pq",OutputWidth:3840,OutputHeight:2160,Presentation:new("audio",1));
        var records=new List<object>();
        for(int cycle=0;cycle<3;cycle++)
        {
            if(cycle!=1)await player.PreloadAsync(item,options);
            await player.OpenAsync(item,options);
            await player.SetAsync("video-unscaled","downscale-big");
            await player.SetAsync("video-aspect-override","-1");
            await player.PlayAsync();var clock=Stopwatch.StartNew();var samples=new List<object>();
            for(int i=0;i<12;i++)
            {
                await Task.Delay(1000);
                // Reproduce the playback glass readback while frames are running.
                _=player.CaptureFrame(480);
                samples.Add(new{elapsedMs=clock.Elapsed.TotalMilliseconds,generated=player.VfgGeneratedFrames,
                    estimatedFps=player.Read("estimated-vf-fps"),failure=player.MotionInterpolationFailure,
                    vsr=player.DriverSuperResolutionAccepted,trueHdr=player.DriverHdrAccepted});
            }
            var result=new{cycle,reused=player.LastOpenReusedMedia,samples,position=player.Snapshot.Position.TotalSeconds,
                generated=player.VfgGeneratedFrames,active=player.MotionInterpolationActive,failure=player.MotionInterpolationFailure,
                vsrFrames=player.RtxSdkVsrFrames,trueHdrFrames=player.RtxSdkHdrFrames};
            records.Add(result);
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(records,new JsonSerializerOptions{WriteIndented=true}));
            if(!result.active||result.failure!=null||result.generated<20||result.vsrFrames<20||result.trueHdrFrames<20||result.position<10)
                throw new Exception("VFG startup/readback failed; inspect report");
            await player.CloseAsync();Console.WriteLine($"PASS VFG startup {cycle+1}/3: source start, preload, glass readback, VSR/TrueHDR coexistence");
        }
    }
}
