using System.Diagnostics;
using System.Text.Json;
using Luma.App;
using Luma.Core;
using Luma.Infrastructure;

internal static class ReadbackBenchmark
{
    public static async Task RunAsync(string path,string report,bool nvidia=false)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var host=new NativeVideoHost(0);host.Resize(0,0,1920,1080);host.Show(false);
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        var adapter=nvidia?(await new WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name:null;
        if(nvidia)NvidiaPlaybackProfile.PrepareVfg(Environment.ProcessPath!);
        await player.OpenAsync(new(){Id="readback",Title="Readback",Path=Path.GetFullPath(path)},new(RenderBackend.D3D11,Composition:!nvidia,NvidiaSdk:nvidia,GpuAdapter:adapter,Volume:0,StartSeconds:120,OutputWidth:1920,OutputHeight:1080,SuperResolutionMode:nvidia?VideoEnhancementMode.Automatic:VideoEnhancementMode.Disabled,RtxHdrMode:nvidia?VideoEnhancementMode.Automatic:VideoEnhancementMode.Disabled));
        await Task.Delay(300);var position=player.Snapshot.Position;var samples=new List<object>();
        using var process=Process.GetCurrentProcess();
        foreach(var dimension in new[]{480,24})
        {
            for(int i=0;i<10;i++)foreach(var reduced in i%2==0?new[]{false,true}:new[]{true,false})
            {
                var cpu=process.TotalProcessorTime;var clock=Stopwatch.StartNew();
                var frame=player.CaptureFrame(dimension,rendered:true,reducedReadback:reduced);clock.Stop();
                if(frame.Width>dimension||frame.Height>dimension||frame.Bgra.Length!=frame.Width*frame.Height*4||frame.Bgra.All(x=>x==0))throw new Exception("Readback produced invalid pixels");
                if(reduced&&(frame.SourceWidth>dimension||frame.SourceHeight>dimension))throw new Exception("Native GPU readback was not bounded before transfer");
                samples.Add(new{dimension,reduced,ms=clock.Elapsed.TotalMilliseconds,cpuMs=(process.TotalProcessorTime-cpu).TotalMilliseconds,frame.Width,frame.Height,readbackWidth=frame.SourceWidth,readbackHeight=frame.SourceHeight});
            }
        }
        if(player.Snapshot.State!=PlaybackState.Paused||Math.Abs((player.Snapshot.Position-position).TotalSeconds)>.02)throw new Exception("Readback changed playback");
        await player.PlayAsync();await Task.Delay(700);if(player.Snapshot.Position<=position)throw new Exception("Readback disrupted subsequent presentation");
        if(nvidia&&(!player.GpuAdapterVerified||!player.NvidiaSdkRequested||player.RtxSdkFailure!=null))throw new Exception("NVIDIA readback disrupted verified rendering / enhancement path");
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.11",adapter=player.GpuAdapter,nvidia,vsr=player.RtxSdkVsrFrames,hdr=player.RtxSdkHdrFrames,samples,pausedPositionUnchanged=true,resumedPlayback=true},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS GPU readback bounds, nonempty pixels, alternating full/reduced capture, pause preserved and playback resumed");
    }
}
