using Luma.Core;
using Microsoft.UI.Xaml;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunPrioritySoakQaAsync()
    {
        var report=new List<object>();var path=Path.Combine(AppContext.BaseDirectory,"priority-soak-qa.json");
        var seconds=int.TryParse(Environment.GetEnvironmentVariable("WINFUSE_QA_SOAK_SECONDS"),out var requested)?Math.Clamp(requested,60,3600):1200;
        var mode=Environment.GetEnvironmentVariable("WINFUSE_QA_SOAK_MODE")??"all";
        var interval=int.TryParse(Environment.GetEnvironmentVariable("WINFUSE_QA_SOAK_INTERVAL"),out var intervalValue)?Math.Clamp(intervalValue,5,60):60;
        var watch=Stopwatch.StartNew();
        var audit=new EnhancedPlaybackAudit();
        async Task Save(bool passed,bool inProgress,string? error=null)=>await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed,inProgress,elapsed=watch.Elapsed.TotalSeconds,seconds,mode,performance=audit.Evaluate(),report,error},new JsonSerializerOptions{WriteIndented=true}));
        try
        {
            preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧倍数"]="3×";preferences.Choices["插帧质量"]="高";
            preferences.Choices["RTX Video Super Resolution"]="自动";preferences.Choices["RTX Video HDR"]="自动";
            preferences.Choices["播放速度"]="正常";preferences.Choices["连续播放"]="关闭";preferences.Toggles["循环播放"]=false;
            var source=Environment.GetCommandLineArgs().Skip(1).First(File.Exists);await OpenLocalFileAsync(source);
            if(Environment.GetEnvironmentVariable("WINFUSE_QA_RESOURCE_AUDIO_DEVICE") is {Length:>0} device)await Engine.SetAsync("audio-device",device);
            await Task.Delay(3000,lifetime.Token);watch.Restart();
            // Capture both boundaries. In particular, drops from opening the
            // first device menu used to disappear into the baseline.
            var minute=-1;
            await CaptureAsync();
            while(true)
            {
                if(watch.Elapsed.TotalSeconds>=seconds)break;
                var current=(int)(watch.Elapsed.TotalSeconds/interval);
                if(current!=minute)
                {
                    minute=current;
                    if(mode=="pause")
                    {await Engine.SetAsync("pause","yes");await Task.Delay(300,lifetime.Token);await Engine.SetAsync("pause","no");}
                    if(mode is "all" or "menus" or "quick" or "devices" or "advanced")
                    {
                    if(mode is "all" or "menus" or "quick")
                    {
                    TouchPlayer();ShowPlayerQuickMenu();await Task.Delay(350,lifetime.Token);
                    if(player.Snapshot.State!=PlaybackState.Playing)throw new InvalidOperationException("Quick menu paused playback");
                    ClosePlayerMenu();
                    }
                    if(mode is "all" or "menus" or "devices")
                    {await ShowPlayerDevicesAsync();await Task.Delay(250,lifetime.Token);ClosePlayerMenu();}
                    if(mode is "all" or "menus" or "advanced")
                    {
                    ShowPlayerAdvanced("视频");await Task.Delay(300,lifetime.Token);
                    if(Engine.Read("pause")!="yes")throw new InvalidOperationException("Advanced settings did not pause playback");
                    ClosePlayerAdvanced();await Task.Delay(350,lifetime.Token);
                    if(Engine.Read("pause")!="no")throw new InvalidOperationException("Advanced settings did not restore playback");
                    }
                    }
                    if((mode is "all" or "preview")&&selected!=null&&timeline!=null)
                    {
                        foreach(var fraction in new[]{.24,.25,.26,.27}){ShowSeekPreview(selected,timeline.Maximum*fraction,timeline.ActualWidth*fraction);await Task.Delay(25,lifetime.Token);}
                        await DrainThumbnailWorkAsync();HideSeekPreview();
                    }
                    playerChrome!.Visibility=Visibility.Collapsed;
                    if(Environment.GetEnvironmentVariable("WINFUSE_QA_SOAK_GC")=="1")await Task.Run(()=>{GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();},lifetime.Token);
                    if(Environment.GetEnvironmentVariable("WINFUSE_QA_SOAK_TRIM")=="1")UiCanvasDevice.Current.Trim();
                }
                var remaining=seconds-watch.Elapsed.TotalSeconds;
                // Avoid a sub-second tail sample reading the same UI snapshot.
                var final=remaining<=6;
                if(remaining>0)await Task.Delay(TimeSpan.FromSeconds(final?remaining:5),lifetime.Token);
                await CaptureAsync();
                if(final)break;
            }
            async Task CaptureAsync()
            {
                using var process=Process.GetCurrentProcess();process.Refresh();
                var native=await Task.Run(()=>new{metadata=Engine.Read("vf-metadata/winfuse_vfg"),error=Engine.ActiveError,drops=Engine.Read("frame-drop-count"),clockRate=Engine.PlaybackClockRate,clockAbnormal=Engine.PlaybackClockAbnormal},lifetime.Token);
                if(native.error!=null||!Engine.MotionInterpolationActive||Engine.MotionInterpolationFailure!=null)throw new InvalidOperationException("Enhanced playback lost its active path: "+native.error+Engine.MotionInterpolationFailure);
                var elapsed=watch.Elapsed.TotalSeconds;var position=player.Snapshot.Position.TotalSeconds;var sourceFps=Engine.ObservedDiagnostics.SourceFps;
                report.Add(new{elapsed,position,sourceFps,privateMiB=process.PrivateMemorySize64/1048576d,workingMiB=process.WorkingSet64/1048576d,handles=process.HandleCount,previewDecoder=thumbnailSession!=null,native,scene=HdrSceneState(),caches=hdrSceneRenderer?.CacheState});
                audit.Observe(elapsed,position,sourceFps,native.drops,native.metadata,native.clockAbnormal);
                await Save(false,true);
            }
            var samples=JsonSerializer.SerializeToElement(report).EnumerateArray().Where(x=>!x.GetProperty("previewDecoder").GetBoolean()).ToArray();
            if(samples.Length>=12)
            {
                var early=samples.Skip(3).Take(6).ToArray();var late=samples.TakeLast(6).ToArray();
                if(late.Average(x=>x.GetProperty("privateMiB").GetDouble())-early.Average(x=>x.GetProperty("privateMiB").GetDouble())>256||late.Average(x=>x.GetProperty("handles").GetInt32())-early.Average(x=>x.GetProperty("handles").GetInt32())>128)
                    throw new InvalidOperationException("Sustained playback exceeded memory/handle growth bounds");
            }
            var result=audit.Evaluate();
            await ClosePlayerAsync();await Save(result.Passed,false,result.Error);
        }
        catch(Exception ex){await Save(false,false,ex.ToString());}
    }
}
