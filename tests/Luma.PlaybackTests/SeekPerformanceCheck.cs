using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
internal static class SeekPerformanceCheck
{
    private static double N(MpvPlayerController p,string name)=>double.TryParse(p.Read(name),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:0;
    public static async Task RunAsync(string path,string report)
    {
        using var host=new NativeVideoHost(0);host.Resize(0,0,1280,720);host.Show(false);
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        var item=new MediaItem{Id="seek-performance",Title="Seek",Path=Path.GetFullPath(path),OriginalLanguage="en"};var modes=new List<object>();
        foreach(var mode in new[]{VideoEnhancementMode.Disabled,VideoEnhancementMode.Automatic})
        {
            await player.OpenAsync(item,new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120,GpuAdapter:"AMD Radeon(TM) 890M Graphics",OutputWidth:1280,OutputHeight:720,MotionInterpolationMode:mode));
            await player.PlayAsync();await Task.Delay(1800);var initialDrops=N(player,"frame-drop-count");await Task.Delay(3000);var stableDrops=N(player,"frame-drop-count")-initialDrops;
            await player.PauseAsync();await Task.Delay(200);var samples=new List<object>();
            foreach(var target in new[]{300,600,900})
            {
                var revision=player.PlaybackRestarts;var watch=Stopwatch.StartNew();await player.SeekAsync(TimeSpan.FromSeconds(target));var commandMs=watch.Elapsed.TotalMilliseconds;
                for(var i=0;i<800&&(player.PlaybackRestarts<=revision||player.IsSeeking||Math.Abs(N(player,"time-pos")-target)>.15);i++)await Task.Delay(5);
                var firstReadyMs=watch.Elapsed.TotalMilliseconds;var firstTime=N(player,"time-pos");
                if(player.PlaybackRestarts<=revision||Math.Abs(firstTime-target)>.15)throw new Exception("Exact seek did not reach its target");
                await player.WaitForSeekFiltersAsync();await Task.Delay(100);
                if(player.MotionInterpolationFailure!=null||Math.Abs(N(player,"time-pos")-target)>.15)throw new Exception("Filter restoration lost the seek target");
                var image=player.CaptureFrame(200);if(image.Bgra.All(x=>x==0))throw new Exception("Seek produced a blank picture");
                samples.Add(new{target,commandMilliseconds=commandMs,firstReadyMilliseconds=firstReadyMs,filterRestoredMilliseconds=watch.Elapsed.TotalMilliseconds,position=N(player,"time-pos")});
            }
            var burstRevision=player.PlaybackRestarts;var burst=Stopwatch.StartNew();await player.SeekAsync(TimeSpan.FromSeconds(610));await player.SeekAsync(TimeSpan.FromSeconds(620));await player.SeekAsync(TimeSpan.FromSeconds(630));await player.WaitForSeekFiltersAsync();
            for(var i=0;i<800&&(player.PlaybackRestarts<=burstRevision||player.IsSeeking||Math.Abs(N(player,"time-pos")-630)>.15);i++)await Task.Delay(5);
            if(player.PlaybackRestarts<=burstRevision||Math.Abs(N(player,"time-pos")-630)>.15||player.MotionInterpolationFailure!=null)throw new Exception("Burst seek lost its final target");
            var burstMs=burst.Elapsed.TotalMilliseconds;var burstPosition=N(player,"time-pos");
            if(mode==VideoEnhancementMode.Automatic&&player.Read("vf")?.Contains("amf_frc")==true)throw new Exception("Paused seeks rebuilt interpolation unnecessarily");
            var resume=Stopwatch.StartNew();await player.PlayAsync();await Task.Delay(1800);
            for(int i=0;i<60&&mode==VideoEnhancementMode.Automatic&&!player.MotionInterpolationActive&&player.MotionInterpolationFailure==null;i++)await Task.Delay(100);
            if(mode==VideoEnhancementMode.Automatic&&!player.MotionInterpolationActive)throw new Exception($"Interpolation did not return on playback resume: {player.MotionInterpolationStatus}; vf={player.Read("vf")}; fps={player.Read("estimated-vf-fps")}; source={player.SourceFrameRate}; seeking={player.IsSeeking}; pause={player.Read("pause")}; error={player.MotionInterpolationFailure}");
            var interpolationResumed=mode!=VideoEnhancementMode.Automatic||player.MotionInterpolationActive;await player.PauseAsync();await Task.Delay(150);
            modes.Add(new{mode=mode.ToString(),adapter=player.GpuAdapter,decoder=player.Decoder,initialDrops,stableDrops,samples,burstMilliseconds=burstMs,burstPosition,interpolationResumed,resumeCheckMilliseconds=resume.Elapsed.TotalMilliseconds,privateMiB=Process.GetCurrentProcess().PrivateMemorySize64/1048576.0});
            await player.CloseAsync();
        }
        var text=JsonSerializer.Serialize(new{version="0.6.8",modes},new JsonSerializerOptions{WriteIndented=true});await File.WriteAllTextAsync(report,text);Console.WriteLine(text);
    }
}
