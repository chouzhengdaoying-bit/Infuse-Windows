using Luma.Core;
using Microsoft.UI.Windowing;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunLocalQaAndExitAsync(Func<Task> run)
    {
        await run();
        if(Environment.GetEnvironmentVariable("WINFUSE_QA_AUTO_CLOSE")=="1")Close();
    }
    private async Task RunOpenCancellationQaAsync()
    {
        var checks=new List<object>();var path=Path.Combine(AppContext.BaseDirectory,"open-cancellation-qa.json");
        try
        {
            if(Environment.GetEnvironmentVariable("WINFUSE_QA_OTHER_DISPLAY")=="1")
            {
                var current=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest);
                var areas=DisplayArea.FindAll();
                for(var i=0;i<areas.Count;i++){var area=areas[i];if(area.DisplayId!=current.DisplayId){AppWindow.Move(new(area.WorkArea.X+30,area.WorkArea.Y+30));break;}}
                await Task.Delay(600,lifetime.Token);ConnectedPlaybackAdapter(true);
            }
            preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧倍数"]="3×";preferences.Choices["插帧质量"]="高";
            preferences.Choices["连续播放"]="关闭";preferences.Toggles["循环播放"]=false;
            var episodes=items.Where(x=>x.Kind==MediaKind.Episode&&File.Exists(x.Path)).Take(2).ToArray();
            if(episodes.Length!=2)throw new InvalidOperationException("Two local episodes are required");
            foreach(var iteration in Enumerable.Range(0,2))foreach(var replacing in new[]{false,true})foreach(var phase in new[]{"stage-built","decoded"})
            {
                await ClosePlayerAsync();
                if(replacing)await OpenPlayerAsync(episodes[0],0);
                var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                playbackOpenQaBarrier=async(at,token)=>{if(at!=phase)return;reached.TrySetResult();await release.Task.WaitAsync(token);};
                var failures=playerOpenFailures;
                var pending=OpenPlayerAsync(episodes[replacing?1:0],0);
                await reached.Task.WaitAsync(TimeSpan.FromSeconds(40),lifetime.Token);
                var stage=playerOverlay??throw new InvalidOperationException("Opening stage missing");
                var ownsStage=ReferenceEquals(openingPlayerOverlay,stage);
                var token=playbackOpenCancellation!.Token;
                var close=ClosePlayerAsync();release.TrySetResult();
                await Task.WhenAll(close,pending).WaitAsync(TimeSpan.FromSeconds(30),lifetime.Token);
                playbackOpenQaBarrier=null;
                if(!ownsStage||!token.IsCancellationRequested||openingPlayer||closingPlayer||playerOverlay!=null||playerOpenFailures!=failures||activeGlassDialogHost!=null)
                    throw new InvalidOperationException($"Cancelled open resumed into retired UI: replacement={replacing}, phase={phase}, owns={ownsStage}, cancelled={token.IsCancellationRequested}, errors={playerOpenFailures-failures}");
                await OpenPlayerAsync(episodes[0],0);
                var recovered=await Engine.CaptureResumeStateAsync();
                if(playerOverlay==null||recovered.State!=PlaybackState.Playing||playerOpenFailures!=failures)
                    throw new InvalidOperationException("Playback failed after cancelling an open");
                var adapter=Engine.GpuAdapter;var sdk=Engine.NvidiaSdkRequested;var vfg=Engine.NvidiaVfgRequested;
                await ClosePlayerAsync();
                checks.Add(new{iteration,replacing,phase,ownsStage,cancelled=true,unexpectedErrors=0,recoveryPlaying=true,adapter,sdk,vfg});
                await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,inProgress=true,checks}));
            }
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=true,checks,scope="Actual decoder and UI stage lifetime; gates hold before native startup and after decoding to deterministically cancel cold opens and media replacements, then verify normal playback recovers"},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,checks,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
        finally{playbackOpenQaBarrier=null;}
    }
}
