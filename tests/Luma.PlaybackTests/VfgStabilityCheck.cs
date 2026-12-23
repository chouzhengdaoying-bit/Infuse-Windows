using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class VfgStabilityCheck
{
    internal static async Task RunAsync(string sdr,string hdr,string report,bool sdrOnly=false,int firstCycle=0,int cycles=10,bool forceHigh3=false)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        var runtimeSha256=PlaybackRuntimeIdentity.Read();
        using var window=new PlaybackTestWindow.MessageWindow(true);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var results=new List<object>();
        for(int cycle=firstCycle;cycle<firstCycle+cycles;cycle++)
        {
            var high=forceHigh3||cycle%3==2;
            var multiplier=forceHigh3?3:high?(cycle%2==0?3:2):2;
            var options=new PlaybackOptions(RenderBackend.D3D11,NvidiaSdk:true,UseGpuNext:true,GpuAdapter:adapter,NvidiaVfg:true,
                FrameMultiplier:multiplier,VfgQuality:high?"high":"low",Volume:0,StartSeconds:120,
                SuperResolutionMode:VideoEnhancementMode.Automatic,RtxHdrMode:VideoEnhancementMode.Automatic,DisplayHdrEnabled:true,
                HdrOutput:"pq",OutputWidth:2560,OutputHeight:1440,Presentation:new("audio",1),
                AudioDevice:Environment.GetEnvironmentVariable("WINFUSE_QA_RESOURCE_AUDIO_DEVICE")??"auto");
            var source=sdrOnly||cycle%2==0?"SDR":"HDR10";
            var item=new MediaItem{Id="stability",Title="Stability",Path=Path.GetFullPath(source=="SDR"?sdr:hdr)};
            var clock=Stopwatch.StartNew();
            await player.PrepareAsync(options).WaitAsync(TimeSpan.FromSeconds(20));
            await player.PreloadAsync(item,options).WaitAsync(TimeSpan.FromSeconds(30));
            var readyMilliseconds=clock.Elapsed.TotalMilliseconds;clock.Restart();
            await player.OpenAsync(item,options).WaitAsync(TimeSpan.FromSeconds(10));
            var reusedMilliseconds=clock.Elapsed.TotalMilliseconds;
            if(!player.LastOpenReusedMedia)throw new Exception("Paused candidate was not reused");
            await player.PlayAsync();await Task.Delay(high?1800:900);
            await Task.WhenAll(player.SeekRelativeAsync(8),player.SeekRelativeAsync(-3),player.SeekRelativeAsync(12)).WaitAsync(TimeSpan.FromSeconds(20));
            await player.WaitForSeekFiltersAsync().WaitAsync(TimeSpan.FromSeconds(20));
            // Generation is cumulative across a seek. A pre-seek total > 5
            // cannot prove that interpolation resumed at the new position.
            await Task.Delay(1200);
            using var seekMetadata=JsonDocument.Parse(player.Read("vf-metadata/winfuse_vfg")??"{}");
            var seekGenerated=seekMetadata.RootElement.TryGetProperty("generated",out var count)&&ulong.TryParse(count.ToString(),out var currentCount)?currentCount:player.VfgGeneratedFrames;
            for(int i=0;i<100&&(player.IsSeeking||player.VfgGeneratedFrames<seekGenerated+5)&&player.MotionInterpolationFailure==null;i++)await Task.Delay(100);
            if(player.IsSeeking||player.VfgGeneratedFrames<seekGenerated+5||player.MotionInterpolationFailure!=null)
            {
                await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.41",runtimeSha256,passed=false,results,
                    failed=new{cycle,source,high,multiplier,seeking=player.IsSeeking,seekGenerated,generated=player.VfgGeneratedFrames,error=player.MotionInterpolationFailure,
                        filters=player.Read("vf"),metadata=player.Read("vf-metadata/winfuse_vfg"),lastMetadata=player.LastVfgMetadata,sourceSize=player.Read("video-dec-params"),
                        finalDrops=player.Read("frame-drop-count"),avSync=player.Read("avsync")}},new JsonSerializerOptions{WriteIndented=true}));
                throw new Exception("Rapid seeks failed: "+player.MotionInterpolationFailure);
            }
            var generated=player.VfgGeneratedFrames;var vrr=player.VariableRefresh;var sourceSize=player.Read("video-dec-params");
            await player.PauseAsync();
            var image=player.CaptureFrame(320,reducedReadback:false);
            if(!image.Bgra.Where((_,i)=>i%4!=3).Any(x=>x>32))throw new Exception("Blank enhanced frame");
            using var readCancellation=new CancellationTokenSource();double maxReadMs=0;int reads=0;
            var reader=Task.Run(async()=>{while(!readCancellation.IsCancellationRequested){var t=Stopwatch.StartNew();_=player.Read("time-pos");maxReadMs=Math.Max(maxReadMs,t.Elapsed.TotalMilliseconds);reads++;await Task.Delay(5);}});
            await Task.Delay(20);clock.Restart();
            await Task.WhenAll(player.CloseAsync(),player.CloseAsync(),player.CloseAsync()).WaitAsync(TimeSpan.FromSeconds(15));
            var closeMilliseconds=clock.Elapsed.TotalMilliseconds;readCancellation.Cancel();await reader;
            if(player.Snapshot.State!=PlaybackState.Closed||player.Read("time-pos")!=null||reads==0||maxReadMs>1000)
                throw new Exception("Concurrent close left a stale or blocked reader");
            results.Add(new{cycle,high,multiplier,source,sourceSize,seekGenerated,readyMilliseconds,reusedMilliseconds,closeMilliseconds,generated,maxReadMs,reads,vrr,
                privateMiB=Process.GetCurrentProcess().PrivateMemorySize64/1048576d});
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.41",runtimeSha256,passed=false,inProgress=true,results},new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine($"PASS enhanced stress {cycle-firstCycle+1}/{cycles}: {source} {(high?"High":"Low")} {multiplier}x, preload reuse, rapid seeks, capture, concurrent close");
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.41",runtimeSha256,passed=true,results,scope="Native real playback; desktop click and rendering tests are separate. These cycles do not prove all-duration stability."},new JsonSerializerOptions{WriteIndented=true}));
    }
}
