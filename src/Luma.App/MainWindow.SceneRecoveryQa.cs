using Luma.Core;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    // Inject at the recovery boundary. The GPU and desktop remain untouched.
    private async Task RunSceneRecoveryQaAsync()
    {
        var report=new List<object>();
        var path=Path.Combine(AppContext.BaseDirectory,"scene-recovery-qa.json");
        var stage=Environment.GetEnvironmentVariable("WINFUSE_QA_SCENE_STAGE")??"playing";
        try
        {
            var file=Environment.GetCommandLineArgs().Skip(1).First(File.Exists);
            await SelectQaDisplayAsync();
            preferences.Choices["播放速度"]="正常";
            preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧倍数"]="3×";preferences.Choices["插帧质量"]="高";
            await Task.Delay(700,lifetime.Token);
            async Task Recover()
            {
                var initial=hdrScene;var count=hdrSceneFrames;
                var initialDevice=hdrSceneDevice;var initialAdapter=UiCanvasDevice.AdapterLuid;
                // Exercise the same error code as DXGI_ERROR_DEVICE_REMOVED.
                // Only the Win2D device used by this QA process is retired.
                var replaceDevice=stage is "paused" or "playing";
                HandleSceneFailure(replaceDevice
                    ?new System.Runtime.InteropServices.COMException("QA UI device removed",unchecked((int)0x887A0005))
                    :new InvalidOperationException("QA transient scene loss"));
                for(var n=0;n<100&&(hdrSceneFrames<=count||ReferenceEquals(initial,hdrScene));n++)await Task.Delay(40,lifetime.Token);
                if(hdrScene==null||ReferenceEquals(hdrScene,initial)||hdrSceneFrames<=count||hdrXamlVisual?.IsVisible!=false)
                    throw new InvalidOperationException("The FP16 scene did not recover");
                var deviceChanged=!ReferenceEquals(initialDevice,hdrSceneDevice);
                if(initialDevice==null||hdrSceneDevice==null||deviceChanged!=replaceDevice||
                    !ReferenceEquals(UiCanvasDevice.Current,hdrSceneDevice)||UiCanvasDevice.AdapterLuid!=initialAdapter||
                    UiCanvasDevice.RetireIfLost(initialDevice,unchecked((int)0x80004005)))
                    throw new InvalidOperationException("Scene retry lost its adapter or reused a failed device");
                if(replaceDevice&&UiCanvasDevice.RetireIfLost(initialDevice,unchecked((int)0x887A0005)))
                    throw new InvalidOperationException("Stale failure retired the replacement device");
                report.Add(new{retry=true,deviceChanged,frames=hdrSceneFrames-count,adapter=UiCanvasDevice.AdapterLuid});
                HandleSceneFailure(new InvalidOperationException("QA repeated scene loss"));
                for(var n=0;n<100&&hdrScene!=null;n++)await Task.Delay(40,lifetime.Token);
                if(hdrScene!=null||hdrXamlVisual!=null||HdrSceneRequested)throw new InvalidOperationException("Failed presenter still active");
            }
            if(stage=="decoded"||stage=="stage-built")playbackOpenQaBarrier=async(at,token)=>{if(at==stage)await Recover();};
            await OpenLocalFileAsync(file);playbackOpenQaBarrier=null;
            await Task.Delay(800,lifetime.Token);
            if(stage=="paused")await player.PauseAsync();
            var before=await Engine.CaptureResumeStateAsync();
            var source=selected??throw new InvalidOperationException("Source missing");
            var chain=Engine.SwapChain;var audio=Engine.AudioId;var sub=Engine.SubtitleId;
            if(stage is "playing" or "paused")await Recover();
            await Task.Delay(1000,lifetime.Token);
            var after=await Engine.CaptureResumeStateAsync();
            var advance=(after.Position-before.Position).TotalSeconds;
            var verified=Engine.UsesAdapter(ConnectedPlaybackAdapter(true));
            var visible=videoHost?.Attached==true&&videoPanel is SwapChainPanel{IsLoaded:true,ActualWidth:>1,ActualHeight:>1};
            var same=chain!=0&&chain==Engine.SwapChain&&audio==Engine.AudioId&&sub==Engine.SubtitleId;
            report.Add(new{visible,same,verified,advance,state=after.State.ToString(),adapter=Engine.GpuAdapter});
            if(!same||!visible||!verified||after.State!=before.State||playerOpenFailures!=0||
                (stage=="paused"?Math.Abs(advance)>.1||after.State!=PlaybackState.Paused:advance<.5||after.State!=PlaybackState.Playing))
                throw new InvalidOperationException("Fallback lost output, tracks or playback state");
            await OpenPlayerAsync(source,15);
            await Task.Delay(600,lifetime.Token);
            var next=await Engine.CaptureResumeStateAsync();
            report.Add(new{replacement=next.Position.TotalSeconds,state=next.State.ToString()});
            if(videoHost?.Attached!=true||next.State!=PlaybackState.Playing||next.Position.TotalSeconds<14||playerOpenFailures!=0)
                throw new InvalidOperationException("Subsequent playback failed");
            await ClosePlayerAsync();
            if(videoHost!=null||playerOverlay!=null||videoPanel!=null)throw new InvalidOperationException("Fallback stage leaked");
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=true,stage,report}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,stage,report,error=ex.ToString()}));}
        finally{playbackOpenQaBarrier=null;}
    }
}
