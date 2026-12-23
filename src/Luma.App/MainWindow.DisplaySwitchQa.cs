using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Windowing;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    // Opt-in real-window regression. The ordinary device buttons use this
    // same move path, so the test also exercises automatic GPU/core rebinding.
    private async Task RunDisplaySwitchQaAsync()
    {
        var report=new List<object>();var failures=new List<string>();var reportPath=Path.Combine(AppContext.BaseDirectory,"display-switch-qa.json");
        try
        {
            var path=Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(File.Exists)??throw new InvalidOperationException("A media fixture is required");
            var areas=DisplayArea.FindAll();if(areas.Count!=2)throw new InvalidOperationException("This regression requires two displays");
            var original=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest);
            var other=areas[0].OuterBounds.Equals(original.OuterBounds)?areas[1]:areas[0];
            preferences.Choices["播放速度"]="正常";preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧倍数"]="3×";preferences.Choices["插帧质量"]="高";
            await OpenLocalFileAsync(path);
            async Task Measure(string step,double expected)
            {
                await Task.Delay(3000,lifetime.Token);
                var before=await Task.Run(()=>new{position=ReadPlayerNumber("time-pos"),speed=ReadPlayerNumber("speed"),audio=ReadPlayerNumber("audio-pts")});
                var clock=Stopwatch.StartNew();await Task.Delay(8000,lifetime.Token);
                var after=await Task.Run(()=>new{position=ReadPlayerNumber("time-pos"),speed=ReadPlayerNumber("speed"),audio=ReadPlayerNumber("audio-pts")});
                var elapsed=clock.Elapsed.TotalSeconds;var ratio=(after.position-before.position)/elapsed;
                var output=ConnectedPlaybackAdapter(true);
                report.Add(new{step,expected,before,after,elapsed,ratio,adapter=Engine.GpuAdapter,connected=output?.Name,verified=Engine.GpuAdapterVerified,state=player.Snapshot.State.ToString(),failure=Engine.MotionInterpolationFailure,sdkFailure=Engine.RtxSdkFailure??Engine.AmdSdkFailure,metadata=Engine.LastVfgMetadata});
                await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=false,inProgress=true,report},new JsonSerializerOptions{WriteIndented=true}));
                if(Math.Abs(before.speed-expected)>.001||Math.Abs(after.speed-expected)>.001||Math.Abs(ratio-expected)>.08||player.Snapshot.State!=PlaybackState.Playing)
                    failures.Add($"Playback clock changed during {step}: requested {expected}, actual {before.speed}/{after.speed}, clock {ratio}");
                if(output?.Name!=Engine.GpuAdapter||!Engine.GpuAdapterVerified)throw new InvalidOperationException("Rendering GPU does not match the display");
            }
            async Task Switch(DisplayArea area)
            {
                MovePlayerToDisplay(area);
                await Task.Delay(500,lifetime.Token);
                var timeout=Stopwatch.StartNew();
                while(openingPlayer||closingPlayer||switchingPlayerGpu||ConnectedPlaybackAdapter(true)?.Name!=Engine.GpuAdapter||!Engine.GpuAdapterVerified)
                {
                    if(timeout.Elapsed.TotalSeconds>45)throw new TimeoutException("Display GPU switch did not finish");
                    await Task.Delay(100,lifetime.Token);
                }
            }
            await Measure("initial",1);
            for(var i=0;i<2;i++){await Switch(other);await Measure($"outbound-{i}",1);await Switch(original);await Measure($"return-{i}",1);}
            await player.SetSpeedAsync(.5);await Switch(other);await Measure("intentional-half-outbound",.5);
            await Switch(original);await Measure("intentional-half-return",.5);
            await player.SetSpeedAsync(1);await Switch(other);await Measure("normal-command-immediately-before-switch",1);
            await Switch(original);await Measure("normal-restored",1);
            await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=failures.Count==0,report,failures,scope="Two real connected displays; eight-second media-clock samples after each move. Preserves intentional half speed; does not certify physical scanout."},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
    }
}
