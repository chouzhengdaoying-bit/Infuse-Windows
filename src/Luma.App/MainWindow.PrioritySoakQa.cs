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
        async Task Save(bool passed,bool inProgress,string? error=null)=>await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed,inProgress,elapsed=watch.Elapsed.TotalSeconds,seconds,mode,report,error},new JsonSerializerOptions{WriteIndented=true}));
        try
        {
            preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧倍数"]="3×";preferences.Choices["插帧质量"]="高";
            preferences.Choices["RTX Video Super Resolution"]="自动";preferences.Choices["RTX Video HDR"]="自动";
            var source=Environment.GetCommandLineArgs().Skip(1).First(File.Exists);await OpenLocalFileAsync(source);
            if(Environment.GetEnvironmentVariable("WINFUSE_QA_RESOURCE_AUDIO_DEVICE") is {Length:>0} device)await Engine.SetAsync("audio-device",device);
            await Task.Delay(3000,lifetime.Token);watch.Restart();
            var minute=-1;
            while(watch.Elapsed.TotalSeconds<seconds)
            {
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
                using var process=Process.GetCurrentProcess();process.Refresh();
                var native=await Task.Run(()=>new{metadata=Engine.Read("vf-metadata/winfuse_vfg"),error=Engine.ActiveError,drops=Engine.Read("frame-drop-count"),clockRate=Engine.PlaybackClockRate,clockAbnormal=Engine.PlaybackClockAbnormal},lifetime.Token);
                if(native.error!=null||!Engine.MotionInterpolationActive||Engine.MotionInterpolationFailure!=null)throw new InvalidOperationException("Enhanced playback lost its active path: "+native.error+Engine.MotionInterpolationFailure);
                report.Add(new{elapsed=watch.Elapsed.TotalSeconds,position=player.Snapshot.Position.TotalSeconds,privateMiB=process.PrivateMemorySize64/1048576d,workingMiB=process.WorkingSet64/1048576d,handles=process.HandleCount,previewDecoder=thumbnailSession!=null,native,scene=HdrSceneState(),caches=hdrSceneRenderer?.CacheState});
                await Save(false,true);await Task.Delay(5000,lifetime.Token);
            }
            var samples=JsonSerializer.SerializeToElement(report).EnumerateArray().Where(x=>!x.GetProperty("previewDecoder").GetBoolean()).ToArray();
            if(samples.Length>=12)
            {
                var early=samples.Skip(3).Take(6).ToArray();var late=samples.TakeLast(6).ToArray();
                if(late.Average(x=>x.GetProperty("privateMiB").GetDouble())-early.Average(x=>x.GetProperty("privateMiB").GetDouble())>256||late.Average(x=>x.GetProperty("handles").GetInt32())-early.Average(x=>x.GetProperty("handles").GetInt32())>128)
                    throw new InvalidOperationException("Sustained playback exceeded memory/handle growth bounds");
            }
            await ClosePlayerAsync();await Save(true,false);
        }
        catch(Exception ex){await Save(false,false,ex.ToString());}
    }
}
