using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Luma.App;
using Luma.Core;
using Luma.Infrastructure;

internal static class InteractionBenchmark
{
    public static async Task RunAsync(string path,string report)
    {
        using var host=new NativeVideoHost(0);host.Resize(0,0,2560,1440);host.Show(false);
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        var item=new MediaItem{Id="interaction",Title="interaction",Path=Path.GetFullPath(path),OriginalLanguage="en"};
        await player.OpenAsync(item,new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120,GpuAdapter:"NVIDIA GeForce RTX 4060 Laptop GPU",OutputWidth:2560,OutputHeight:1440,SuperResolutionMode:VideoEnhancementMode.Automatic,RtxHdrMode:VideoEnhancementMode.Automatic));
        if(!player.GpuAdapterVerified||!player.IsNvidiaGpu)throw new Exception("Interaction benchmark did not use the actual NVIDIA device.");
        await player.SetAsync("d3d11-composition-size","2560x1440");
        await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Automatic,VideoEnhancementMode.Automatic,true);
        await player.PlayAsync();await Task.Delay(1000);
        await File.WriteAllTextAsync(report+".pid",Environment.ProcessId.ToString());
        await File.WriteAllTextAsync(report+".phase.json",JsonSerializer.Serialize(new{pid=Environment.ProcessId,profile="NVIDIA",search="automatic",status="measuring"}));
        using var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;
        var initialDrops=long.Parse(player.Read("frame-drop-count")??"0",CultureInfo.InvariantCulture);
        await Task.Delay(10000);process.Refresh();
        var playing=new{cpuMilliseconds=(process.TotalProcessorTime-cpu).TotalMilliseconds,privateMegabytes=process.PrivateMemorySize64/1048576.0,filter=player.Read("vf"),outputWidth=player.Read("video-out-params/w"),initialDrops,stableDrops=long.Parse(player.Read("frame-drop-count")??"0",CultureInfo.InvariantCulture)-initialDrops,drops=player.Read("frame-drop-count")};
        await File.WriteAllTextAsync(report+".phase.json",JsonSerializer.Serialize(new{pid=Environment.ProcessId,status="complete"}));
        await File.WriteAllTextAsync(report+".playing.json",JsonSerializer.Serialize(playing,new JsonSerializerOptions{WriteIndented=true}));
        if(playing.stableDrops>0)throw new Exception("NVIDIA interaction playback dropped frames: "+JsonSerializer.Serialize(playing));
        await player.PauseAsync();await Task.Delay(200);
        var seeks=new List<object>();var fastSeeks=new List<object>();
        foreach(var seconds in new[]{150,170,600,610,590,605})
        {
            var watch=Stopwatch.StartNew();await player.SeekAsync(TimeSpan.FromSeconds(seconds));var commandMilliseconds=watch.Elapsed.TotalMilliseconds;
            while(watch.ElapsedMilliseconds<4000)
            {
                if(player.Read("seeking")=="no"&&double.TryParse(player.Read("time-pos"),NumberStyles.Float,CultureInfo.InvariantCulture,out var actual)&&Math.Abs(actual-seconds)<.15)break;
                await Task.Delay(5);
            }
            if(watch.ElapsedMilliseconds>=4000)throw new Exception("Seek timed out");
            seeks.Add(new{seconds,commandMilliseconds,readyMilliseconds=watch.Elapsed.TotalMilliseconds});
        }
        foreach(var seconds in new[]{150,170,600,610,590,605})
        {
            var start=double.Parse(player.Read("time-pos")!,CultureInfo.InvariantCulture);
            var watch=Stopwatch.StartNew();await player.SeekRelativeAsync(seconds-start);var commandMilliseconds=watch.Elapsed.TotalMilliseconds;
            double actual=start;
            while(watch.ElapsedMilliseconds<4000)
            {
                if(player.Read("seeking")=="no"&&double.TryParse(player.Read("time-pos"),NumberStyles.Float,CultureInfo.InvariantCulture,out actual)&&Math.Abs(actual-start)>5&&Math.Abs(actual-seconds)<10)break;
                await Task.Delay(5);
            }
            if(watch.ElapsedMilliseconds>=4000)throw new Exception("Fast seek timed out");
            fastSeeks.Add(new{seconds,actual,commandMilliseconds,readyMilliseconds=watch.Elapsed.TotalMilliseconds});
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.7",adapter=player.GpuAdapter,verified=player.GpuAdapterVerified,sourceWidth=player.Read("video-dec-params/w"),sourceHeight=player.Read("video-dec-params/h"),driverVsrAccepted=player.DriverSuperResolutionAccepted,driverHdrAccepted=player.DriverHdrAccepted,playing,seeks,fastSeeks},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(await File.ReadAllTextAsync(report));
    }
}
