using Luma.Core;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunSettingsResumeQaAsync()
    {
        var report=new List<object>();var reportPath=Path.Combine(AppContext.BaseDirectory,"settings-resume-qa.json");var failures=new List<string>();object? transport=null;var retention=new List<object>();
        try
        {
            var path=Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(File.Exists)??throw new InvalidOperationException("A media fixture is required");
            if(Environment.GetEnvironmentVariable("WINFUSE_QA_OTHER_DISPLAY")=="1")
            {
                var areas=Microsoft.UI.Windowing.DisplayArea.FindAll();var current=Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
                for(var i=0;i<areas.Count;i++)if(!areas[i].OuterBounds.Equals(current.OuterBounds)){var bounds=areas[i].WorkArea;AppWindow.Move(new(bounds.X+30,bounds.Y+30));break;}
                await Task.Delay(750,lifetime.Token);ConnectedPlaybackAdapter(true);
            }
            preferences.Choices["播放速度"]="正常";preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧倍数"]="3×";preferences.Choices["插帧质量"]="高";
            preferences.Choices["连续播放"]="关闭";preferences.Toggles["循环播放"]=false;
            await OpenLocalFileAsync(path);await Task.Delay(3000,lifetime.Token);
            for(var cycle=0;cycle<12;cycle++)
            {
                await player.SetSpeedAsync(1);await player.PlayAsync();await Task.Delay(700,lifetime.Token);
                var scene=(cycle%4) switch{0=>"quick-menu",1=>"advanced-page",2=>"nested-enhancement",_=>"detail-return"};
                var before=await Engine.CaptureResumeStateAsync();var generation=Engine.PlaybackRestarts;
                if(scene=="quick-menu")ShowPlayerQuickMenu();
                else if(scene=="advanced-page")ShowPlayerAdvanced("视频");
                else if(scene=="nested-enhancement")
                {
                    ShowPlayerAdvanced("画面增强");ShowPlayerAdvanced("NVIDIA");
                    ShowPlayerChoice("插帧质量",["低","中","高"],v=>SetVfgPreferenceAsync("插帧质量",v),"高");
                }
                var dwell=(cycle/4) switch{0=>0,1=>250,_=>2500};
                if(dwell>0)await Task.Delay(dwell,lifetime.Token);
                var actionClock=Stopwatch.StartNew();
                if(scene=="detail-return")
                {
                    await ClosePlayerAsync();await OpenPlayerAsync(selected!);
                }
                else
                {
                    if(playerAdvanced!=null)ClosePlayerAdvanced();else ClosePlayerMenu();
                    await playerSettingsPause;
                }
                var actionMilliseconds=actionClock.Elapsed.TotalMilliseconds;
                var start=Stopwatch.StartNew();var samples=new List<object>();double first=0,last=0,firstAt=0,lastAt=0;var wrongSpeed=false;var paused=false;var wrongVolume=false;
                var expectedVolume=double.TryParse(preferences.GetChoice("volume","0.7"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var volume)?volume:.7;
                for(var i=0;i<30;i++)
                {
                    var s=await Task.Run(()=>
                    {
                        var state=Engine.CaptureResumeStateAsync().GetAwaiter().GetResult();var audio=ReadPlayerNumber("audio-pts");
                        return new{milliseconds=start.Elapsed.TotalMilliseconds,position=state.Position.TotalSeconds,speed=state.Speed,volume=state.Volume,paused=state.State==PlaybackState.Paused,audio,cached=player.Snapshot.Position.TotalSeconds,generated=Engine.VfgGeneratedFrames,skipped=Engine.VfgSkippedFrames,metadata=Engine.LastVfgMetadata};
                    });
                    samples.Add(s);wrongSpeed|=Math.Abs(s.speed-1)>.001;wrongVolume|=Math.Abs(s.volume-expectedVolume)>.001;paused|=s.paused;
                    if(i==0){first=s.position;firstAt=s.milliseconds;}last=s.position;lastAt=s.milliseconds;
                    await Task.Delay(100,lifetime.Token);
                }
                var ratio=(last-first)/((lastAt-firstAt)/1000);var okay=!wrongSpeed&&!wrongVolume&&!paused&&ratio>.85&&ratio<1.15;
                if(!okay)failures.Add($"{cycle}/{scene}: clock {ratio:F3}, speed {wrongSpeed}, paused {paused}");
                report.Add(new{cycle,scene,dwell,okay,ratio,wrongSpeed,wrongVolume,paused,actionMilliseconds,reusedMedia=Engine.LastOpenReusedMedia,preparationMiss=Engine.LastPreparationMiss,openTimings=Engine.OpenTimings,samples,adapter=Engine.GpuAdapter,restarts=Engine.PlaybackRestarts-generation,vf=Engine.Read("vf"),metadata=Engine.Read("vf-metadata/winfuse_vfg"),error=Engine.MotionInterpolationFailure});
                await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=false,inProgress=true,report,failures},new JsonSerializerOptions{WriteIndented=true}));
            }
            await player.PauseAsync();await Task.WhenAll(TogglePauseAsync(),TogglePauseAsync());
            var doubleToggle=await Engine.CaptureResumeStateAsync();
            if(doubleToggle.State!=PlaybackState.Paused)failures.Add("Two queued play/pause clicks did not return to paused");
            await player.SeekAsync(TimeSpan.FromSeconds(Math.Max(0,player.Snapshot.Duration.TotalSeconds-.3)));await player.PlayAsync();
            var eof=Stopwatch.StartNew();while(player.Snapshot.State!=PlaybackState.Ended&&eof.Elapsed.TotalSeconds<10)await Task.Delay(100,lifetime.Token);
            var ended=await Engine.CaptureResumeStateAsync();await TogglePauseAsync();await Task.Delay(1000,lifetime.Token);var replay=await Engine.CaptureResumeStateAsync();
            if(ended.State!=PlaybackState.Ended||replay.State!=PlaybackState.Playing||replay.Position.TotalSeconds>5)failures.Add("End-of-file play did not restart from the beginning");
            transport=new{doubleToggle=doubleToggle.State.ToString(),ended=ended.State.ToString(),replay=replay.State.ToString(),replayPosition=replay.Position.TotalSeconds};
            if(Engine.IsNvidiaGpu&&Environment.GetEnvironmentVariable("WINFUSE_QA_RETAIN_CHECKS")=="1")
            {
                var retired=new WeakReference(playerOverlay!);
                await ClosePlayerAsync();await OpenPlayerAsync(selected!);
                retention.Add(new{scene="same-media",reused=Engine.LastOpenReusedMedia,misses=Engine.LastPreparationMiss});
                if(!Engine.LastOpenReusedMedia)failures.Add("Same local media did not reuse its retained candidate");
                await ClosePlayerAsync();preferences.Choices["插帧倍数"]="2×";await OpenPlayerAsync(selected!);await Task.Delay(1000,lifetime.Token);
                retention.Add(new{scene="changed-multiplier",reused=Engine.LastOpenReusedMedia,misses=Engine.LastPreparationMiss,metadata=Engine.LastVfgMetadata});
                if(Engine.LastOpenReusedMedia||!Engine.Read("vf")!.Contains("multiplier=2"))failures.Add("Changed multiplier reused an incompatible candidate");
                await ClosePlayerAsync();await OpenPlayerAsync(selected!,resume:0);await Task.Delay(1000,lifetime.Token);
                retention.Add(new{scene="explicit-restart",reused=Engine.LastOpenReusedMedia,misses=Engine.LastPreparationMiss,position=player.Snapshot.Position.TotalSeconds});
                if(Engine.LastOpenReusedMedia||player.Snapshot.Position.TotalSeconds>4)failures.Add("Explicit restart reused the old resume position");
                await ClosePlayerAsync();Navigate("Home");await FinishPlayerPreparationAsync();await Task.Delay(750,lifetime.Token);
                await Task.Run(()=>{GC.Collect();GC.WaitForPendingFinalizers();});
                retention.Add(new{scene="leave-detail",state=player.Snapshot.State.ToString(),hostReleased=preparedVideoHost==null,retiredStageAlive=retired.IsAlive});
                if(player.Snapshot.State!=PlaybackState.Closed||preparedVideoHost!=null||retired.IsAlive)failures.Add("Leaving detail retained the player or its detached UI");
                preferences.Choices["插帧倍数"]="3×";
                var stages=new List<WeakReference>();await OpenLocalFileAsync(path);await Task.Delay(1000,lifetime.Token);
                var retainedCycles=int.TryParse(Environment.GetEnvironmentVariable("WINFUSE_QA_RETAIN_CYCLES"),out var requestedCycles)?Math.Clamp(requestedCycles,20,120):20;
                for(var i=0;i<retainedCycles;i++)
                {
                    stages.Add(new WeakReference(playerOverlay!));var clock=Stopwatch.StartNew();await ClosePlayerAsync();await OpenPlayerAsync(selected!);var milliseconds=clock.Elapsed.TotalMilliseconds;
                    await Task.Delay(500,lifetime.Token);await Task.Run(()=>{GC.Collect();GC.WaitForPendingFinalizers();});
                    using var process=Process.GetCurrentProcess();process.Refresh();var alive=stages.Count(x=>x.IsAlive);
                    retention.Add(new{scene="repeat-detail",cycle=i,reused=Engine.LastOpenReusedMedia,milliseconds,retiredStagesAlive=alive,privateMiB=process.PrivateMemorySize64/1048576d,handles=process.HandleCount,speed=ReadPlayerNumber("speed"),metadata=Engine.LastVfgMetadata});
                    if(!Engine.LastOpenReusedMedia||alive>1||Math.Abs(ReadPlayerNumber("speed")-1)>.001)failures.Add($"Retained detail cycle {i} failed");
                }
                await ClosePlayerAsync();
                var local=selected!;
                if(HdrSceneRequested)
                {
                    var held=mediaPreparationId==local.Id && player.Snapshot.State==PlaybackState.Paused;
                    await Task.Delay(5500,lifetime.Token);
                    await FinishPlayerPreparationAsync();
                    var expired=player.Snapshot.State==PlaybackState.Closed && preparedVideoHost==null && mediaPreparationId==null;
                    retention.Add(new{scene="detail-idle-expiration",held,expired});
                    if(!held || !expired)failures.Add("Expired HDR detail failed to retire its paused player");
                }
                foreach(var kind in new[]{SourceKind.Cloud,SourceKind.Plex,SourceKind.Emby,SourceKind.Jellyfin,SourceKind.Nfs,SourceKind.Smb})
                {
                    if(player.Snapshot.State==PlaybackState.Closed){selected=local;await OpenPlayerAsync(local);await ClosePlayerAsync();}
                    var source=new MediaSource("qa-excluded-preparation","QA temporary source",kind,"https://invalid.example/");
                    var originalSources=sources;sources=[..sources,source];
                    try
                    {
                        selected=local with{Id="qa-excluded-"+kind,SourceId=source.Id,Path=kind==SourceKind.Smb?@"\\invalid.example\qa\unavailable.mkv":local.Path};
                        QueueMediaPreparation(selected);await FinishPlayerPreparationAsync();
                        var released=player.Snapshot.State==PlaybackState.Closed&&preparedVideoHost==null;
                        retention.Add(new{scene="excluded-source-release",sourceKind=kind.ToString(),released});
                        if(!released)failures.Add($"{kind} detail retained an old native player");
                    }
                    finally{sources=originalSources;selected=local;}
                }
                Navigate("Home");await FinishPlayerPreparationAsync();
            }
            await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=failures.Count==0,report,transport,retention,failures,scope="Actual WinUI settings, nested pages, ordinary detail resume, queued double toggle and EOF replay. Optional retained-media invalidation checks cover changed multiplier, explicit restart, leaving detail and the HDR idle timeout. First three seconds include native speed, pause and audio/media clock readings. Quality is never downgraded."},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=false,report,failures,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
    }
}
