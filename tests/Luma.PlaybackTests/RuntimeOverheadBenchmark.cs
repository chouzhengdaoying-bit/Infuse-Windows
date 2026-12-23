using System.Diagnostics;
using System.Text.Json;
using Luma.App;
using Luma.Core;
using Luma.Infrastructure;

internal static class RuntimeOverheadBenchmark
{
    public static async Task RunAsync(string path,string report)
    {
        using var host=new NativeVideoHost(0);host.Resize(0,0,1280,720);host.Show(false);
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        var item=new MediaItem{Id="runtime-overhead",Title="Runtime",Path=Path.GetFullPath(path),OriginalLanguage="en"};
        await player.OpenAsync(item,new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120,OutputWidth:1280,OutputHeight:720,AudioLanguage:"en,eng",SubtitleLanguage:"en,eng"));
        using var process=Process.GetCurrentProcess();var notifications=0;
        player.Changed+=(_,_)=>Interlocked.Increment(ref notifications);
        async Task<object> Measure(int milliseconds)
        {
            await Task.Delay(400);GC.Collect();GC.WaitForPendingFinalizers();process.Refresh();
            var reads=player.SynchronousPropertyReads;var cpu=process.TotalProcessorTime;var allocated=GC.GetTotalAllocatedBytes(true);var updates=notifications;var before=player.Snapshot.Position.TotalSeconds;var watch=Stopwatch.StartNew();
            await Task.Delay(milliseconds);watch.Stop();process.Refresh();
            return new{wallMilliseconds=watch.Elapsed.TotalMilliseconds,cpuMilliseconds=(process.TotalProcessorTime-cpu).TotalMilliseconds,managedAllocatedBytes=GC.GetTotalAllocatedBytes(true)-allocated,synchronousPropertyReads=player.SynchronousPropertyReads-reads,notifications=notifications-updates,advancedSeconds=player.Snapshot.Position.TotalSeconds-before,privateMiB=process.PrivateMemorySize64/1048576.0};
        }
        await player.PlayAsync();await Task.Delay(1500);var drops=player.Read("frame-drop-count");var playing=await Measure(5000);
        var endDrops=player.Read("frame-drop-count");if(drops!=endDrops)throw new Exception("Frame drops increased during steady playback");
        await player.PauseAsync();var paused=await Measure(5000);
        var controls=new List<object>();
        foreach(var volume in new[]{.1,.2,.3,0})
        {
            var watch=Stopwatch.StartNew();await player.SetVolumeAsync(volume);
            while(Math.Abs(player.Snapshot.Volume-volume)>.001&&watch.ElapsedMilliseconds<2000)await Task.Delay(1);
            if(Math.Abs(player.Snapshot.Volume-volume)>.001)throw new Exception("Paused volume notification did not arrive");
            controls.Add(new{volume,notificationMilliseconds=watch.Elapsed.TotalMilliseconds});
        }
        var adapter=player.GpuAdapter;await player.CloseAsync();var updatesAfterClose=notifications;await Task.Delay(250);
        if(notifications!=updatesAfterClose||player.Snapshot.State!=PlaybackState.Closed)throw new Exception("Closed player kept publishing events");
        var json=JsonSerializer.Serialize(new{adapter,playing,paused,controls,frameDrops=endDrops,closedEventsStopped=true},new JsonSerializerOptions{WriteIndented=true});
        await File.WriteAllTextAsync(report,json);Console.WriteLine(json);
    }
}
