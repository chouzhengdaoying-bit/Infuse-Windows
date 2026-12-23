using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

internal static class VfgMultiplierBenchmark
{
    private static double Number(MpvPlayerController player,string property)=>double.TryParse(player.Read(property),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:0;
    private static async Task<double[]?> BoardAsync()
    {
        try
        {
            var start=new ProcessStartInfo("nvidia-smi.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add("--query-gpu=utilization.gpu,power.draw,memory.used");start.ArgumentList.Add("--format=csv,noheader,nounits");
            using var process=Process.Start(start);if(process==null)return null;
            var text=await process.StandardOutput.ReadToEndAsync();await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            return text.Split('\n',StringSplitOptions.RemoveEmptyEntries)[0].Split(',').Select(value=>double.Parse(value.Trim(),CultureInfo.InvariantCulture)).ToArray();
        }
        catch{return null;}
    }
    internal static async Task RunAsync(string path,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow(true);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var item=new MediaItem{Id="multiplier-fixture",Title="Multiplier fixture",Path=Path.GetFullPath(path)};
        var results=new List<object>();
        var cases=new (string Quality,int Multiplier)[]{("low",2),("low",3),("medium",3),("high",2),("high",3)};
        foreach(var test in cases)
        {
            var options=new PlaybackOptions(RenderBackend.D3D11,Volume:0,StartSeconds:120,GpuAdapter:adapter,
                NvidiaSdk:true,UseGpuNext:true,NvidiaVfg:true,FrameMultiplier:test.Multiplier,VfgQuality:test.Quality,HdrOutput:"srgb",DisplayHdrEnabled:false,
                SuperResolutionMode:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Disabled,Presentation:new("audio",1));
            var opening=Stopwatch.StartNew();await player.OpenAsync(item,options).WaitAsync(TimeSpan.FromSeconds(35));opening.Stop();
            await player.PlayAsync();await Task.Delay(3000);
            var drops=Number(player,"frame-drop-count");var decoder=Number(player,"decoder-frame-drop-count");var mistimed=Number(player,"mistimed-frame-count");
            var generated=player.VfgGeneratedFrames;var begin=player.Snapshot.Position.TotalSeconds;var samples=new List<double[]>();
            var clock=Stopwatch.StartNew();for(int i=0;i<6;i++){await Task.Delay(1000);if(await BoardAsync() is {} board)samples.Add(board);}
            var seconds=clock.Elapsed.TotalSeconds;
            var row=new{test.Quality,test.Multiplier,openingMs=opening.Elapsed.TotalMilliseconds,sourceFps=Number(player,"container-fps"),
                width=Number(player,"video-params/w"),height=Number(player,"video-params/h"),wallSeconds=seconds,mediaSeconds=player.Snapshot.Position.TotalSeconds-begin,
                generatedPerSecond=(player.VfgGeneratedFrames-generated)/seconds,steadyDrops=Number(player,"frame-drop-count")-drops,
                decoderDrops=Number(player,"decoder-frame-drop-count")-decoder,mistimedFrames=Number(player,"mistimed-frame-count")-mistimed,
                filterFps=Number(player,"estimated-vf-fps"),error=player.MotionInterpolationFailure,
                boardGpuPercent=samples.Count>0?samples.Average(x=>x[0]):(double?)null,boardWatts=samples.Count>0?samples.Average(x=>x[1]):(double?)null,
                boardMemoryMiB=samples.Count>0?samples.Average(x=>x[2]):(double?)null};
            results.Add(row);Console.WriteLine(JsonSerializer.Serialize(row));
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.41",adapter,results,scope="Native fullscreen 1080p fixture, VFG isolated from VSR/TrueHDR. Whole-board GPU/power includes background applications. Drops and mistiming are measured, not required to be zero; no quality or multiplier substitution."},new JsonSerializerOptions{WriteIndented=true}));
            await player.CloseAsync();
        }
    }
}
