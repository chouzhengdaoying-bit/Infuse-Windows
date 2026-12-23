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
            await SelectQaDisplayAsync();
            var window=WinRT.Interop.WindowNative.GetWindowHandle(this);
            var areas=PhysicalDisplayAreas();if(areas.Length!=2)throw new InvalidOperationException("This regression requires two displays");
            var original=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest);
            var other=areas[0].OuterBounds.Equals(original.OuterBounds)?areas[1]:areas[0];
            preferences.Choices["播放速度"]="正常";preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧倍数"]="3×";preferences.Choices["插帧质量"]="高";
            await OpenLocalFileAsync(path);
            async Task Measure(string step,double expected)
            {
                await Task.Delay(3000,lifetime.Token);
                var start=DateTime.UtcNow;var before=await Task.Run(()=>new{position=ReadPlayerNumber("time-pos"),speed=ReadPlayerNumber("speed"),audio=ReadPlayerNumber("audio-pts")});
                var clock=Stopwatch.StartNew();await Task.Delay(8000,lifetime.Token);
                var after=await Task.Run(()=>new{position=ReadPlayerNumber("time-pos"),speed=ReadPlayerNumber("speed"),audio=ReadPlayerNumber("audio-pts")});
                var elapsed=clock.Elapsed.TotalSeconds;var ratio=(after.position-before.position)/elapsed;
                var output=WindowsDisplayAdapter.ForWindow(window);
                var uiLuid=UiCanvasDevice.AdapterLuid;
                var sceneMatches=ReferenceEquals(hdrSceneDevice,UiCanvasDevice.Current)&&hdrScene!=null&&hdrSceneVideo!=0;
                report.Add(new{step,expected,start,end=DateTime.UtcNow,output,uiLuid,sceneMatches,mode=AppWindow.Presenter.Kind.ToString(),sourceFps=Engine.SourceFrameRate,filteredFps=Engine.ObservedFilterFrameRate,motion=Engine.MotionInterpolationStatus,videoLuid=Engine.GpuLuid,nvidia=Engine.NvidiaSdkRequested,vfg=Engine.NvidiaVfgRequested,amd=Engine.AmdSdkRequested,hwdec=Engine.Read("hwdec-current"),hdrSceneFailed,before,after,elapsed,ratio,adapter=Engine.GpuAdapter,connected=output?.Name,verified=Engine.GpuAdapterVerified,state=player.Snapshot.State.ToString(),failure=Engine.MotionInterpolationFailure,sdkFailure=Engine.RtxSdkFailure??Engine.AmdSdkFailure,metadata=Engine.LastVfgMetadata});
                await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=false,inProgress=true,report},new JsonSerializerOptions{WriteIndented=true}));
                if(Math.Abs(before.speed-expected)>.001||Math.Abs(after.speed-expected)>.001||Math.Abs(ratio-expected)>.08||player.Snapshot.State!=PlaybackState.Playing)
                    failures.Add($"Playback clock changed during {step}: requested {expected}, actual {before.speed}/{after.speed}, clock {ratio}");
                if(hdrSceneFailed)failures.Add("HDR scene lost during "+step);
                if(output?.Luid!=uiLuid||!sceneMatches)failures.Add("UI device mismatch during "+step);
                if(output?.Vendor==0x1002&&(Engine.NvidiaVfgRequested||Engine.NvidiaSdkRequested))failures.Add("NVIDIA requested on AMD display");
                if(Engine.MotionInterpolationFailure!=null||Engine.RtxSdkFailure!=null||Engine.AmdSdkFailure!=null)
                    failures.Add($"Enhancement failed during {step}: {Engine.MotionInterpolationFailure??Engine.RtxSdkFailure??Engine.AmdSdkFailure}");
                if(output?.Vendor==0x10de&&(!Engine.NvidiaVfgRequested||Engine.AmdSdkRequested||Engine.Read("hwdec-current")!="nvdec"))
                    failures.Add("Unexpected NVIDIA decoding path during "+step);
                if(output?.Vendor==0x1002&&(!Engine.AmdSdkRequested||Engine.Read("hwdec-current")!="d3d11va"))
                    failures.Add("Unexpected AMD decoding path during "+step);
                if(output?.Vendor is 0x10de or 0x1002&&Engine.SourceFrameRate is >0 and <50&&
                   Math.Abs(Engine.ObservedFilterFrameRate/Engine.SourceFrameRate-(output.Vendor==0x1002?2:3))>.12)
                    failures.Add($"Unexpected filter cadence during {step}: {Engine.SourceFrameRate} -> {Engine.ObservedFilterFrameRate}");
                if(!Engine.UsesAdapter(output))throw new InvalidOperationException("Rendering GPU does not match the display");
            }
            var originalStage=playerOverlay;
            async Task Switch(DisplayArea area,bool windowed=false)
            {
                if(windowed)
                {
                    var work=area.WorkArea;
                    AppWindow.MoveAndResize(new(work.X+120,work.Y+110,1180,800));
                }
                else MovePlayerToDisplay(area);
                await Task.Delay(500,lifetime.Token);
                var timeout=Stopwatch.StartNew();
                while(DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).DisplayId.Value!=area.DisplayId.Value||openingPlayer||closingPlayer||switchingPlayerGpu||!Engine.UsesAdapter(WindowsDisplayAdapter.ForWindow(window)))
                {
                    if(timeout.Elapsed.TotalSeconds>45)throw new TimeoutException("Display GPU switch did not finish");
                    await Task.Delay(100,lifetime.Token);
                }
                if(!ReferenceEquals(originalStage,playerOverlay)||!ReferenceEquals(hdrSceneDevice,UiCanvasDevice.Current))
                    failures.Add("Live playback stage lost during GPU change");
                if(windowed&&AppWindow.Presenter.Kind!=AppWindowPresenterKind.Overlapped)failures.Add("Windowed player forced to fullscreen");
            }
            await Measure("initial",1);
            for(var i=0;i<2;i++){await Switch(other);await Measure($"outbound-{i}",1);await Switch(original);await Measure($"return-{i}",1);}
            await player.SetSpeedAsync(.5);await Switch(other);await Measure("intentional-half-outbound",.5);
            await Switch(original);await Measure("intentional-half-return",.5);
            await player.SetSpeedAsync(1);await Switch(other);await Measure("normal-command-immediately-before-switch",1);
            await Switch(original);await Measure("normal-restored",1);
            if(Environment.GetEnvironmentVariable("WINFUSE_QA_ROUTE_WINDOWED")=="1")
            {
                ToggleFullscreen();
                await Task.Delay(450,lifetime.Token);
                await player.PauseAsync();
                await Engine.SetVolumeAsync(0);
                var held=await Engine.CaptureResumeStateAsync();
                var audio=Engine.AudioId;var subtitle=Engine.SubtitleId;var device=Engine.AudioDevice;
                await Switch(other,true);
                await Task.Delay(750,lifetime.Token);
                var paused=await Engine.CaptureResumeStateAsync();
                if(paused.State!=PlaybackState.Paused||Math.Abs((paused.Position-held.Position).TotalSeconds)>.2||
                    Math.Abs(paused.Volume-held.Volume)>.005||Engine.AudioId!=audio||Engine.SubtitleId!=subtitle||Engine.AudioDevice!=device)
                    failures.Add($"Paused state, tracks, volume or device lost after move. Position: {held.Position} / {paused.Position}");
                await Engine.SetVolumeAsync(0);
                await player.PlayAsync();
                await Measure("windowed-resumed",1);
                await Switch(original,true);await Measure("windowed-return",1);
                if(Environment.GetEnvironmentVariable("WINFUSE_QA_ROUTE_REVERSE")=="1")
                {
                    // Move back while the first move is still opening the decoder.
                    // Use real window events and the same debounce as a mouse drag.
                    foreach(var point in new[]{"stage-built","decoded"})
                    {
                        var moved=false;var staleFrame=false;
                        playbackOpenQaBarrier=(phase,token)=>
                        {
                            if(phase=="present"&&moved&&!Engine.UsesAdapter(WindowsDisplayAdapter.ForWindow(window)))staleFrame=true;
                            if(phase!=point||moved)return Task.CompletedTask;
                            moved=true;
                            var work=original.WorkArea;
                            AppWindow.MoveAndResize(new(work.X+86,work.Y+76,1160,790));
                            return Task.Delay(160,token);
                        };
                        try
                        {
                            var work=other.WorkArea;
                            AppWindow.MoveAndResize(new(work.X+86,work.Y+76,1160,790));
                            var watch=Stopwatch.StartNew();
                            while(!moved||openingPlayer||closingPlayer||switchingPlayerGpu||displayHdrUpdateBusy||
                                DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).DisplayId.Value!=original.DisplayId.Value||
                                !Engine.UsesAdapter(WindowsDisplayAdapter.ForWindow(window)))
                            {
                                if(watch.Elapsed.TotalSeconds>48)throw new TimeoutException("Second move was lost at "+point);
                                await Task.Delay(100,lifetime.Token);
                            }
                        }
                        finally{playbackOpenQaBarrier=null;}
                        if(staleFrame)failures.Add("Presented the wrong decoder after reverse at "+point);
                        if(!ReferenceEquals(originalStage,playerOverlay)||AppWindow.Presenter.Kind!=AppWindowPresenterKind.Overlapped)
                            failures.Add("Window state changed during reverse move at "+point);
                        await Measure("reversed-"+point,1);
                    }
                }
            }
            await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=failures.Count==0,report,failures,scope="Two real connected displays; eight-second media-clock samples after each move. Verifies window, live DXGI device, filter, audio and speed. Physical scanout is measured separately."},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
    }
}
