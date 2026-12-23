using System.Diagnostics;
using System.Text.Json;
using Luma.App;
using Luma.Core;
using Luma.Infrastructure;

internal static class PlaybackBenchmark
{
    public static async Task RunAsync(string path,string report)
    {
        using var host=new NativeVideoHost(0);host.Resize(0,0,1280,720);host.Show(false);
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        using var process=Process.GetCurrentProcess();
        var item=new MediaItem{Id="playback-benchmark",Title="playback-benchmark",Path=Path.GetFullPath(path),OriginalLanguage="en"};
        await player.OpenAsync(item,new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120,AudioLanguage:"en,eng",SubtitleLanguage:"en,eng"));
        await player.PlayAsync();await Task.Delay(1000);process.Refresh();
        var cpu=process.TotalProcessorTime;var before=player.Snapshot.Position.TotalSeconds;long peak=0;
        var watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<5000){process.Refresh();peak=Math.Max(peak,process.PrivateMemorySize64);await Task.Delay(20);}
        var playingCpu=(process.TotalProcessorTime-cpu).TotalMilliseconds;var playing=player.Snapshot.Position.TotalSeconds;
        await player.PauseAsync();await Task.Delay(300);process.Refresh();cpu=process.TotalProcessorTime;
        await Task.Delay(1500);process.Refresh();
        var result=new{decoder=player.Decoder,elapsedMilliseconds=watch.ElapsedMilliseconds-1800,advancedSeconds=playing-before,playingCpuMilliseconds=playingCpu,pausedCpuMilliseconds=(process.TotalProcessorTime-cpu).TotalMilliseconds,peakPrivateMegabytes=peak/1048576.0,pausedPrivateMegabytes=process.PrivateMemorySize64/1048576.0,frameDrops=player.Read("frame-drop-count"),decoderDrops=player.Read("decoder-frame-drop-count"),cacheBytes=player.Read("demuxer-cache-state/raw-input-rate"),error=player.LastError};
        if(playing-before<4||result.frameDrops!="0"||result.decoderDrops!="0")throw new Exception("Playback did not remain smooth: "+JsonSerializer.Serialize(result));
        await player.CloseAsync();await Task.Delay(150);process.Refresh();
        var json=JsonSerializer.Serialize(new{playback=result,closedPrivateMegabytes=process.PrivateMemorySize64/1048576.0},new JsonSerializerOptions{WriteIndented=true});
        await File.WriteAllTextAsync(report,json);Console.WriteLine(json);
    }
}
