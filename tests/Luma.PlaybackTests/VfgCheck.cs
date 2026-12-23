using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;
internal static class VfgCheck
{
    public static async Task RunAsync(string path,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow();window.Resize(1280,720);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        var media=new MediaItem{Id="vfg-check",Title="VFG check",Path=Path.GetFullPath(path)};
        var records=new List<object>();
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        for(int cycle=0;cycle<3;cycle++)
        {
            await player.OpenAsync(media,new(RenderBackend.D3D11,NvidiaSdk:true,UseGpuNext:true,GpuAdapter:adapter,Volume:0,StartSeconds:120,NvidiaVfg:true,
                SuperResolutionMode:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Disabled));
            await player.PlayAsync();await WaitAsync(player);
            Console.WriteLine($"VFG cycle {cycle}: {player.MotionInterpolationStatus}, generated {player.VfgGeneratedFrames}, output {player.Read("estimated-vf-fps")}, decoder {player.Decoder}");
            Assert(player.GpuAdapterVerified&&player.Decoder=="nvdec"&&player.Read("gpu-api")=="d3d11","Wrong GPU decode/interpolation path");
            Assert(player.VfgGeneratedFrames>10&&player.MotionInterpolationActive,"No real generated frames: "+player.MotionInterpolationFailure);
            var sourceTransfer=player.Read("video-dec-params/gamma");
            if(Path.GetFileNameWithoutExtension(report).Contains("hdr",StringComparison.OrdinalIgnoreCase))
                Assert(VideoEnhancementPolicy.IsHdr(sourceTransfer)==true,"HDR regression used a non-HDR source: "+sourceTransfer);
            if(cycle==0)
            {
                await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Enabled,VideoEnhancementMode.Enabled,true);
                var nativeHdr=VideoEnhancementPolicy.IsHdr(player.Read("video-dec-params/gamma"))==true;
                // A new GPU/driver may compile the VSR model on its first use.
                // Wait for actual processed frames, rather than a fixed sleep.
                var enhancementStart=Stopwatch.StartNew();
                for(int i=0;i<100&&player.RtxSdkFailure==null&&(!player.DriverSuperResolutionAccepted||!nativeHdr&&!player.DriverHdrAccepted);i++)await Task.Delay(100);
                Console.WriteLine($"Enhancement activation {enhancementStart.Elapsed.TotalMilliseconds:F2} ms: VSR={player.DriverSuperResolutionAccepted}/{player.RtxSdkVsrFrames}, TrueHDR={player.DriverHdrAccepted}/{player.RtxSdkHdrFrames}, sourceHDR={nativeHdr}");
                Assert(player.DriverSuperResolutionAccepted&&player.RtxSdkFailure==null&&(nativeHdr?!player.DriverHdrAccepted:player.DriverHdrAccepted),"VFG/VSR/TrueHDR policy failed: "+player.RtxSdkFailure);
                var image=player.CaptureFrame(320,reducedReadback:false);
                Assert(image.Bgra.Where((_,i)=>i%4!=3).Any(x=>x>32),"VFG output is empty");
                await player.PauseAsync();var before=player.Snapshot.Position.TotalSeconds;await Task.Delay(250);
                Assert(Math.Abs(player.Snapshot.Position.TotalSeconds-before)<.15,$"Pause moved the playback position: {before:F6} -> {player.Snapshot.Position.TotalSeconds:F6}; native={player.Read("time-pos")}");
                await player.SeekAsync(TimeSpan.FromSeconds(150));await player.WaitForSeekFiltersAsync();await Task.Delay(300);
                Assert(!player.IsSeeking&&Math.Abs(player.Snapshot.Position.TotalSeconds-150)<1,$"Paused seek failed: position={player.Snapshot.Position.TotalSeconds:F6}, seeking={player.IsSeeking}, native={player.Read("time-pos")}, error={player.MotionInterpolationFailure}");
                await player.PlayAsync();await WaitAsync(player);
                await player.SetSpeedAsync(2);await Task.Delay(250);Assert(!player.MotionInterpolationActive,"VFG not suspended for 2x playback");
                await player.SetSpeedAsync(1);await WaitAsync(player);
                await player.ConfigureVfgAsync(true,3);await WaitAsync(player);
                for(int i=0;i<40&&double.Parse(player.Read("estimated-vf-fps")!,System.Globalization.CultureInfo.InvariantCulture)<=player.SourceFrameRate*2.8;i++)await Task.Delay(100);
                Assert(double.Parse(player.Read("estimated-vf-fps")!,System.Globalization.CultureInfo.InvariantCulture)>player.SourceFrameRate*2.8,"3x output frame rate not reached");
                await player.ConfigureVfgAsync(true,2,"high");await WaitAsync(player);
                var highImage=player.CaptureFrame(320,reducedReadback:false);
                Assert(highImage.Bgra.Where((_,i)=>i%4!=3).Any(x=>x>32),"High quality output is empty");
                await player.PauseAsync();
                await player.SeekAsync(TimeSpan.FromSeconds(170));await player.WaitForSeekFiltersAsync();
                await player.PlayAsync();
                for(int i=0;i<100&&player.IsSeeking;i++)await Task.Delay(100);
                Assert(!player.IsSeeking&&Math.Abs(player.Snapshot.Position.TotalSeconds-170)<3,"High quality seek did not finish");
                await WaitAsync(player);
                await player.ConfigureVfgAsync(false);await Task.Delay(300);Assert(!player.MotionInterpolationActive,"VFG disable failed");
                await player.ConfigureVfgAsync(true);await WaitAsync(player);
            }
            var generated=player.VfgGeneratedFrames;var fps=player.Read("estimated-vf-fps");var open=player.OpenTimings;
            var close=Stopwatch.StartNew();await player.CloseAsync().WaitAsync(TimeSpan.FromSeconds(10));
            records.Add(new{cycle,generated,fps,sourceTransfer,open,closeMs=close.Elapsed.TotalMilliseconds,privateMiB=Process.GetCurrentProcess().PrivateMemorySize64/1048576.0});
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(records,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS VFG: GPU generation, timestamp cadence, VSR/TrueHDR coexistence, pause, seek, speed, 3x, High quality seek, disable and reopen");
    }
    private static async Task WaitAsync(MpvPlayerController p)
    {
        for(int i=0;i<100&&p.VfgGeneratedFrames<12&&p.MotionInterpolationFailure==null;i++)await Task.Delay(100);
        Assert(p.MotionInterpolationFailure==null,"VFG runtime failure: "+p.MotionInterpolationFailure);
        Assert(p.VfgGeneratedFrames>=12,"VFG did not generate frames; metadata="+p.Read("vf-metadata/winfuse_vfg"));
    }
    private static void Assert(bool ok,string message){if(!ok)throw new Exception(message);}
}
