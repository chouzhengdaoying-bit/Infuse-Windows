using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class TrueHdrCheck
{
    public static async Task RunAsync(string path,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow();window.Resize(1280,720);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var media=new MediaItem{Id="truehdr-check",Title="TrueHDR check",Path=Path.GetFullPath(path)};
        var records=new List<object>();
        for(int cycle=0;cycle<3;cycle++)
        {
            var clock=Stopwatch.StartNew();
            await player.OpenAsync(media,new(RenderBackend.D3D11,NvidiaSdk:true,UseGpuNext:true,GpuAdapter:adapter,Volume:0,StartSeconds:120,
                SuperResolutionMode:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Automatic,DisplayHdrEnabled:false));
            await player.PlayAsync();await Task.Delay(600);
            Assert(player.GpuAdapterVerified&&player.GpuNextRenderingRequested&&player.Read("gpu-api")=="d3d11","D3D11 without interpolation was not selected");
            Assert(player.RtxSdkFailure==null,"Native initialization: "+player.RtxSdkFailure);
            Assert(player.RtxSdkHdrFrames==0&&!player.Enhancements.RtxHdr,"Auto TrueHDR enabled with display HDR off");
            var sourceHdr=VideoEnhancementPolicy.IsHdr(player.Read("video-dec-params/gamma"))==true;
            await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Automatic,true,true);
            await WaitAsync(()=>sourceHdr||player.DriverHdrAccepted,player);
            Assert(player.DriverHdrAccepted==!sourceHdr,"Auto TrueHDR SDR/display HDR policy mismatch");
            if(!sourceHdr)Assert(player.RtxSdkHdrFrames>0,"No TrueHDR frame was processed");
            if(cycle==0)
            {
                await player.PauseAsync();await Task.Delay(120);
                await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Disabled,true);
                await Task.Delay(120);var original=player.CaptureFrame(320,reducedReadback:false).Bgra;
                await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Enabled,true);
                await Task.Delay(200);var converted=player.CaptureFrame(320,reducedReadback:false).Bgra;
                var difference=original.Zip(converted).Where((_,i)=>i%4!=3).Average(x=>Math.Abs(x.First-x.Second));
                Console.WriteLine($"Rendered pixel difference: {difference:F4}, TrueHDR frames {player.RtxSdkHdrFrames}, error {player.RtxSdkFailure??"none"}");
                File.WriteAllBytes(report+".off.bgra",original);File.WriteAllBytes(report+".on.bgra",converted);
                Assert(converted.Where((_,i)=>i%4!=3).Any(x=>x>8),"TrueHDR presented a black frame");
                if(!sourceHdr)Assert(difference>1,"TrueHDR shader did not change displayed pixels");
                records.Add(new{pixelDifference=difference});await player.PlayAsync();
                await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Enabled,VideoEnhancementMode.Enabled,true);
                await WaitAsync(()=>player.DriverSuperResolutionAccepted&&(sourceHdr||player.DriverHdrAccepted),player);
                Assert(player.DriverSuperResolutionAccepted,"VSR/TrueHDR coexistence failed");
                await player.PauseAsync();
                foreach(var time in new[]{300,600,900}.Select(x=>Math.Min(x,(int)player.Snapshot.Duration.TotalSeconds-1)).Distinct())
                {
                    var revision=player.PlaybackRestarts;await player.SeekAsync(TimeSpan.FromSeconds(time));
                    for(int i=0;i<300&&(player.IsSeeking||player.PlaybackRestarts<=revision);i++)await Task.Delay(10);
                    Assert(!player.IsSeeking&&player.PlaybackRestarts>revision,"TrueHDR seek did not complete");
                }
                window.Resize(960,540);await player.PlayAsync();await Task.Delay(400);window.Resize(1280,720);await Task.Delay(400);
                Assert(player.RtxSdkFailure==null,"TrueHDR resize failed: "+player.RtxSdkFailure);
                await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Disabled,true);
                await Task.Delay(250);var stopped=player.RtxSdkHdrFrames;await Task.Delay(250);
                Assert(stopped==player.RtxSdkHdrFrames&&!player.DriverHdrAccepted,"Disabled TrueHDR still runs");
            }
            var dependencies=Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Where(x=>x.FileName.Contains("mpv\\vfx\\",StringComparison.OrdinalIgnoreCase)).Select(x=>x.ModuleName).ToArray();
            var frames=player.RtxSdkHdrFrames;var vsr=player.RtxSdkVsrFrames;var open=player.OpenTimings;
            var close=Stopwatch.StartNew();await player.CloseAsync().WaitAsync(TimeSpan.FromSeconds(10));
            records.Add(new{cycle,sourceHdr,frames,vsr,open,closeMs=close.Elapsed.TotalMilliseconds,dependencies,privateMiB=Process.GetCurrentProcess().PrivateMemorySize64/1048576.0});
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(records,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS VFX TrueHDR: D3D11 without Smooth Motion, display HDR policy, VSR coexistence, seek, resize, disable and three reopen cycles");
    }
    private static async Task WaitAsync(Func<bool> ready,MpvPlayerController player)
    {
        for(int i=0;i<80&&!ready()&&player.RtxSdkFailure==null;i++)await Task.Delay(100);
        Assert(player.RtxSdkFailure==null,"SDK error: "+player.RtxSdkFailure);Assert(ready(),"SDK stage did not activate");
    }
    private static void Assert(bool pass,string message){if(!pass)throw new Exception(message);}
}
