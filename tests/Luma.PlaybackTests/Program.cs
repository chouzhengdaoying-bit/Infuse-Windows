using Luma.Core;
using Luma.Infrastructure;
using Luma.App;
using System.Runtime.InteropServices;
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]
if(args.Length==3&&args[0]=="--bluray-check"){await BluRayCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--preview-refinement-check"){await PreviewRefinementCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==5&&args[0]=="--audio-clock-interpolation-check")
{
 try{await AudioClockInterpolationCheck.RunAsync(args[1],args[2],args[3],args[4]);return 0;}
 catch(Exception error){Console.Error.WriteLine("FAIL audio clock/interpolation: "+error.Message);return 1;}
}
if(args.Length==3&&args[0]=="--black-level-check"){await BlackLevelCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--audio-device-fallback-check"){await AudioDeviceFallbackCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==2&&args[0]=="--profile-preparation-check")
{
 var clock=System.Diagnostics.Stopwatch.StartNew();NvidiaPlaybackProfile.PrepareVfg(Environment.ProcessPath!);
 var firstMilliseconds=clock.Elapsed.TotalMilliseconds;var preparation=NvidiaPlaybackProfile.LastPreparation;
 clock.Restart();NvidiaPlaybackProfile.PrepareVfg(Environment.ProcessPath!);var repeatedMilliseconds=clock.Elapsed.TotalMilliseconds;
 await File.WriteAllTextAsync(args[1],System.Text.Json.JsonSerializer.Serialize(new{firstMilliseconds,repeatedMilliseconds,settingsWritten=preparation.SettingsWritten,saved=preparation.Saved},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
 Console.WriteLine($"PASS driver profile verified; wrote {preparation.SettingsWritten}, saved {preparation.Saved}");return 0;
}
if(args.Length==3&&args[0]=="--amd-enhancement-check"){await AmdEnhancementCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--amd-hdr-bypass-check"){await AmdEnhancementCheck.RunAsync(args[1],args[2],true);return 0;}
if(args.Length==2&&args[0]=="--display-adapter-check")
{
 var displays=WindowsDisplayAdapter.FindAll();
 using var host=new PlaybackTestWindow.MessageWindow(true);
 var first=WindowsDisplayAdapter.ForWindow(host.Handle)??throw new Exception("Primary display adapter unresolved");
 host.MoveToSecondary();
 var second=WindowsDisplayAdapter.ForWindow(host.Handle)??throw new Exception("Secondary display adapter unresolved");
 if(first.Display==second.Display||first.Name==second.Name)throw new Exception("Distinct display/GPU topology was not resolved");
 await File.WriteAllTextAsync(args[1],System.Text.Json.JsonSerializer.Serialize(new{displays,primary=first,secondary=second},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
 Console.WriteLine("PASS physical display target LUID resolves primary and secondary GPUs");return 0;
}
if(args.Length==4&&args[0]=="--renderer-benchmark")
{
 try{await RendererBenchmark.RunAsync(args[1],args[2],args[3]);return 0;}
 catch(Exception error){Console.Error.WriteLine("FAIL renderer benchmark: "+error.Message);return 1;}
}
if(args.Length==3&&args[0]=="--order-source-capture"){await OrderSourceCapture.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--vfg-multiplier-benchmark"){await VfgMultiplierBenchmark.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--playback-cancellation-check"){await PlaybackCancellationCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--dovi-check"){await DoviCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--dovi-default-check"){await DoviCheck.RunAsync(args[1],args[2],true);return 0;}
if(args.Length==3&&args[0]=="--dovi-color-check"){await DoviColorCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--vfg-check"){await VfgCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--vfg-startup-check"){await VfgStartupCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==4&&args[0]=="--vfg-stability-check"){await VfgStabilityCheck.RunAsync(args[1],args[2],args[3]);return 0;}
if(args.Length==4&&args[0]=="--vfg-high3-stability-check"){await VfgStabilityCheck.RunAsync(args[1],args[2],args[3],forceHigh3:true);return 0;}
if(args.Length==3&&args[0]=="--vfg-recovery-check"){await VfgRecoveryCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--presentation-clock-check"){await PresentationClockCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--vfg-sdr-stability-check"){await VfgStabilityCheck.RunAsync(args[1],args[1],args[2],true);return 0;}
if(args.Length==3&&args[0]=="--vfg-hdr-high3-recovery-check"){await VfgStabilityCheck.RunAsync(args[1],args[1],args[2],false,5,1,forceHigh3:true);return 0;}
if(args.Length==3&&args[0]=="--truehdr-check"){await TrueHdrCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==4&&(args[0]=="--source-hdr-check"||args[0]=="--source-hdr-full-check"))
{
 try{await SourceHdrCheck.RunAsync(args[1],args[2],args[3],args[0]=="--source-hdr-full-check");return 0;}
 catch(Exception error){Console.Error.WriteLine("FAIL source HDR: "+error.ToString());return 1;}
}
if(args.Length==3&&args[0]=="--core-preparation-check"){await CorePreparationCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--container-recovery-check"){await ContainerRecoveryCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==4&&args[0]=="--presentation-benchmark")
{
 try{await PresentationBenchmark.RunAsync(args[1],args[2],args[3]);return 0;}
 catch(Exception error){Console.Error.WriteLine("FAIL presentation benchmark: "+error.Message);return 1;}
}
if(args.Length==4&&args[0]=="--d3d11-enhancement-check"){await D3D11EnhancementCheck.RunAsync(args[1],args[2],args[3]);return 0;}
if(args.Length==3&&args[0]=="--full-api-color-check"){await FullApiColorCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--audio-recovery-check"){await AudioRecoveryCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--audio-output-recovery-check"){await AudioOutputRecoveryCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--eof-close-check"){await EofCloseCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--rtx-sdk-check"){await RtxSdkCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--preview-recovery-check"){await PreviewRecoveryCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==4&&args[0]=="--stability-check"){await StabilityCheck.RunAsync(args[1],args[2],args[3]);return 0;}
if(args.Length==2&&args[0]=="--repository-benchmark"){await RepositoryBenchmark.RunAsync(args[1]);return 0;}
if(args.Length==3&&args[0]=="--motion-check"){await MotionInterpolationCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--seek-performance-check"){await SeekPerformanceCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--gpu-recreation-check"){await GpuRecreationCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--preview-interaction-check"){await PreviewInteractionCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--interaction-benchmark"){await InteractionBenchmark.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--playback-benchmark"){await PlaybackBenchmark.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--runtime-overhead-benchmark"){await RuntimeOverheadBenchmark.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--background-frame-benchmark"){await BackgroundFrameBenchmark.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--readback-benchmark"){await ReadbackBenchmark.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--nvidia-readback-benchmark"){await ReadbackBenchmark.RunAsync(args[1],args[2],true);return 0;}
if(args.Length==3&&args[0]=="--preview-benchmark"){await PreviewBenchmark.RunAsync(args[1],args[2]);return 0;}
if(args.Length==3&&args[0]=="--best-preview-benchmark"){await PreviewBenchmark.RunAsync(args[1],args[2],bestAvailable:true);return 0;}
if(args.Length==3&&args[0]=="--fast-preview-benchmark"){await PreviewBenchmark.RunAsync(args[1],args[2],true);return 0;}
if(args.Length==3&&args[0]=="--warm-preview-benchmark"){await PreviewBenchmark.RunAsync(args[1],args[2],true,true);return 0;}
if(args.Length==3&&args[0]=="--enhancement-check"){await EnhancementCheck.RunAsync(args[1],args[2]);return 0;}
if(args.Length==0){Console.Error.WriteLine("Usage: Luma.PlaybackTests <local media file with duration > 2 minutes>");return 2;}
foreach(var path in args)
{
 var fullPath=Path.GetFullPath(path);if(!File.Exists(fullPath))throw new FileNotFoundException("Media file not found",fullPath);
 var title=Path.GetFileName(fullPath);var item=new MediaItem{Id=fullPath,Title=title,Path=fullPath,OriginalLanguage="en"};
 using var host=new NativeVideoHost(0);host.Resize(0,0,640,360);host.Show(false);
 await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
 var originalLanguage=PlaybackLanguages.Resolve("自动",item.OriginalLanguage);
 await player.OpenAsync(item,new(RenderBackend.D3D11,RtxSuperResolution:false,Volume:0,StartSeconds:30,Composition:true,HdrOutput:"srgb",AudioLanguage:originalLanguage,SubtitleLanguage:originalLanguage));
 var englishAudio=PlaybackLanguages.Preferred(player.AudioTracks,originalLanguage,player.AudioId);var englishSubs=PlaybackLanguages.Preferred(player.SubtitleTracks,originalLanguage,player.SubtitleId);
 if(englishAudio!=null&&player.AudioId!=englishAudio.Id)throw new Exception("Original audio language not selected");
 if(player.SubtitleId!=(englishSubs?.Id??"no"))throw new Exception("Original subtitle language not selected");
 Console.WriteLine($"PASS original-language audio={englishAudio?.Language??"unavailable"}; subtitles={englishSubs?.Language??"off: preferred language unavailable"}");
 await player.PlayAsync();await Task.Delay(1800);
 Console.WriteLine($"{title}: {player.Snapshot.State}, {player.Snapshot.Position.TotalSeconds:F2}/{player.Snapshot.Duration.TotalSeconds:F2}; {player.Decoder}; {player.Version}; swapchain={player.SwapChain}; audio={player.AudioTracks.Count}; sub={player.SubtitleTracks.Count}; chapters={player.Chapters.Count}; error={player.LastError}");
 if(player.Snapshot.State!=PlaybackState.Playing||player.Snapshot.Position.TotalSeconds<31)throw new Exception("Playback did not advance");
 await player.PauseAsync();await Task.Delay(300);var before=player.Snapshot.Position;await Task.Delay(400);if(Math.Abs((player.Snapshot.Position-before).TotalSeconds)>.1)throw new Exception("Pause failed");
 await player.SeekAsync(TimeSpan.FromSeconds(120));await Task.Delay(500);if(Math.Abs(player.Snapshot.Position.TotalSeconds-120)>2)throw new Exception("Seek failed");
 var frameTime=player.Snapshot.Position.TotalSeconds;await player.FrameStepAsync();await Task.Delay(300);
 if(player.Snapshot.State!=PlaybackState.Paused||player.Snapshot.Position.TotalSeconds<=frameTime)throw new Exception("Frame step did not advance one paused frame");
 await player.FrameStepAsync(true);await Task.Delay(300);
 if(Math.Abs(player.Snapshot.Position.TotalSeconds-frameTime)>.1)throw new Exception("Frame back step did not restore the previous frame");
 await player.SeekRelativeAsync(30);await Task.Delay(300);await player.UndoSeekAsync();
 for(int wait=0;wait<30&&(player.IsSeeking||Math.Abs(player.Snapshot.Position.TotalSeconds-frameTime)>.15);wait++)await Task.Delay(100);
 if(Math.Abs(player.Snapshot.Position.TotalSeconds-frameTime)>2)throw new Exception("Undo seek did not restore position");
 Console.WriteLine("PASS frame forward/back, fast relative seek and undo seek");
 var preview30=Path.Combine(AppContext.BaseDirectory,"preview30.jpg");var preview120=Path.Combine(AppContext.BaseDirectory,"preview120.jpg");
 var previewPosition=player.Snapshot.Position;
 await using(var previewSession=MpvPlayerController.CreateThumbnailSession(item))
 {
  await previewSession.CreateAsync(30,preview30);await previewSession.CreateAsync(120,preview120);
  using var superseded=new CancellationTokenSource();var stale=previewSession.CreateAsync(600,preview30,superseded.Token);superseded.Cancel();try{await stale;}catch(OperationCanceledException){}
  await previewSession.CreateAsync(30,preview30);if(previewSession.DecoderCreations!=1)throw new Exception("Canceled hover discarded the warmed decoder");
  var fastTime=await previewSession.CreateFastAsync(121.5,preview120);if(Math.Abs(fastTime-121.5)>10)throw new Exception("Fast preview is too far from requested time");
  var decoded=previewSession.DecodedFrames;var sameFrame=await File.ReadAllBytesAsync(preview120);
  await previewSession.CreateFastAsync(121.5,preview120);
  if(previewSession.DecodedFrames!=decoded)throw new Exception("Repeating a fast preview decoded again");
  await previewSession.CreateAsync(fastTime,preview30);
  if(previewSession.DecodedFrames!=decoded||!(await File.ReadAllBytesAsync(preview30)).SequenceEqual(sameFrame))throw new Exception("Same-frame refinement decoded again or changed the image");
  await previewSession.CreateAsync(121.5,preview120);
  await previewSession.CreateFastAsync(30,preview30);await previewSession.CreateAsync(30,preview30);
  if(previewSession.DecoderCreations!=1)throw new Exception("Fast/exact refinement recreated the decoder");
 }
 var bytes30=await File.ReadAllBytesAsync(preview30);var bytes120=await File.ReadAllBytesAsync(preview120);
 if(bytes30.Length<1000||bytes120.Length<1000||bytes30[0]!=0xFF||bytes30[1]!=0xD8||bytes30.SequenceEqual(bytes120))throw new Exception("Independent preview did not produce distinct JPEG frames");
 if(Math.Abs((player.Snapshot.Position-previewPosition).TotalSeconds)>.1||player.Snapshot.State!=PlaybackState.Paused)throw new Exception("Preview changed the active player");
 File.Delete(preview30);File.Delete(preview120);Console.WriteLine("PASS independent seek previews at 30s and 120s; playback position and pause state unchanged");
 using(var canceledPreview=new CancellationTokenSource()){canceledPreview.Cancel();try{await MpvPlayerController.CreateThumbnailAsync(item,30,preview30,ct:canceledPreview.Token);throw new Exception("Preview ignored cancellation");}catch(OperationCanceledException){}}
 if(player.AudioTracks.Count>1){await player.SelectAudioAsync(player.AudioTracks[1].Id);await Task.Delay(200);if(player.AudioId!=player.AudioTracks[1].Id)throw new Exception("Audio selection failed");}
 if(player.SubtitleTracks.Count>0){await player.SelectSubtitleAsync(player.SubtitleTracks[0].Id);await Task.Delay(200);if(player.SubtitleId!=player.SubtitleTracks[0].Id)throw new Exception("Subtitle selection failed");}
 await player.SelectSubtitleAsync(null);await Task.Delay(100);if(player.SubtitleId!="no")throw new Exception("Disable subtitle failed");
 var sub=Path.Combine(AppContext.BaseDirectory,"check.srt");await File.WriteAllTextAsync(sub,"1\n00:01:59,000 --> 00:02:10,000\nWinfuse 字幕测试\n");await player.AddSubtitleAsync(sub,"English SRT test","en");await Task.Delay(300);Console.WriteLine("External subtitle selected: "+player.SubtitleId);if(player.Read("sub-text")?.Contains("Winfuse")!=true)throw new Exception("External subtitle text did not reach the renderer");var added=player.SubtitleTracks.Single(t=>t.Id==player.SubtitleId);if(added.Language!="en"||added.Title!="English SRT test")throw new Exception("External subtitle language/title lost");File.Delete(sub);
 await player.SetAsync("video-aspect-override","16:9");await player.SetAsync("panscan","1");await player.SetAsync("video-crop","");await player.SetAsync("audio-delay","0.125");
 foreach(var mode in new[]{"拉伸","标准","适应","裁切"})
 {
  await player.SetAsync("keepaspect",mode=="拉伸"?"no":"yes");await player.SetAsync("panscan",mode=="裁切"?"1":"0");await player.SetAsync("video-unscaled",mode=="标准"?"downscale-big":"no");
  if(player.Read("keepaspect")!=(mode=="拉伸"?"no":"yes")||player.Read("video-unscaled")!=(mode=="标准"?"downscale-big":"no")||double.Parse(player.Read("panscan")!,System.Globalization.CultureInfo.InvariantCulture)!=(mode=="裁切"?1:0))throw new Exception("Zoom mode not applied: "+mode);
 }
 Console.WriteLine("PASS stretch, standard, fit and crop reach renderer properties");
 await player.SetAsync("sub-ass-override","force");await player.SetAsync("sub-font","Microsoft YaHei UI");await player.SetAsync("sub-scale","1.25");await player.SetAsync("sub-bold","yes");await player.SetAsync("sub-color","#BFFFFFFF");await player.SetAsync("sub-back-color","#80000000");await player.SetAsync("sub-border-style","background-box");await player.SetAsync("sub-shadow-offset","2");await player.SetAsync("sub-pos","95");
 await player.SetAsync("audio-channels","2.1");await player.SetAsync("af","lavfi=[pan=2.1|FL=FL|FR=FR|LFE=0.5*FL+0.5*FR,lowpass=f=120:c=LFE]");await player.ReloadAudioAsync();
 var shot=Path.Combine(AppContext.BaseDirectory,"ambient.jpg");await player.ScreenshotAsync(shot);if(!File.Exists(shot)||new FileInfo(shot).Length<1000)throw new Exception("Ambient frame failed");File.Delete(shot);
 Console.WriteLine("PASS video aspect/crop, audio delay/LFE/reload, subtitle styling and ambient capture");
 await player.SetSpeedAsync(1.5);await player.PlayAsync();await Task.Delay(800);if(player.Snapshot.Speed!=1.5)throw new Exception("Speed failed");
 await player.SetSpeedAsync(2);await Task.Delay(180);if(player.Snapshot.Speed!=2)throw new Exception("Temporary speed failed");await player.SetSpeedAsync(1.5);await Task.Delay(180);if(player.Snapshot.Speed!=1.5)throw new Exception("Restore speed failed");
 await player.SetVolumeAsync(.05);await Task.Delay(180);if(Math.Abs(player.Snapshot.Volume-.05)>.001)throw new Exception("Player volume failed");await player.SetVolumeAsync(0);
 Console.WriteLine("PASS temporary 2x speed restores 1.5x and application volume reaches WASAPI player");
 await player.CloseAsync();Console.WriteLine("PASS pause, exact seek, audio/subtitle selection, external SRT, speed, shutdown");
 if(path==args[0])
 {
  await player.OpenAsync(item,new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120,AudioLanguage:originalLanguage,Passthrough:true));
  await Task.Delay(200);if(player.Read("current-ao")!="wasapi")throw new Exception("Passthrough request left the available default audio device silent");
  Console.WriteLine("PASS WASAPI output with passthrough request; PCM fallback="+player.PassthroughFallback);await player.CloseAsync();
 }
}

return 0;
