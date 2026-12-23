using Luma.Core;
using Microsoft.UI.Xaml;
using System.Text.Json;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Luma.App;
public sealed partial class MainWindow
{
    // Opt-in actual-window diagnostics. Preferences are in-memory in local QA.
    private async Task RunPlainPlaybackQaAsync()
    {
        var folder=AppContext.BaseDirectory;var report=Path.Combine(folder,"plain-playback-qa.json");
        DispatcherTimer? forceDamage=null;
        try
        {
            var fixture=Environment.GetCommandLineArgs().Skip(1).First(File.Exists);
            foreach(var key in new[]{"插帧","AMD 插帧","RTX Video Super Resolution","RTX Video HDR","AMD VideoSR","AMD HDR 映射"})preferences.Choices[key]="关闭";
            preferences.Choices["播放速度"]="正常";preferences.Choices["连续播放"]="关闭";
            foreach(var key in new[]{"循环播放"})preferences.Toggles[key]=false;
            if(Environment.GetEnvironmentVariable("WINFUSE_QA_FULL_ENHANCEMENT")=="1")
            {
                preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧质量"]="高";
                preferences.Choices["插帧倍数"]=Environment.GetEnvironmentVariable("WINFUSE_QA_FACTOR")=="2"?"2×":"3×";
                var enhancementMode=Environment.GetEnvironmentVariable("WINFUSE_QA_AUTO_SOURCE")=="1"?"自动":"开启";
                preferences.Choices["RTX Video Super Resolution"]=enhancementMode;preferences.Choices["RTX Video HDR"]=enhancementMode;
            }
            await OpenLocalFileAsync(fixture);await player.SeekAsync(TimeSpan.FromSeconds(120));
            await Task.Delay(5000,lifetime.Token);EnterFullscreen();
            if(playerChrome!=null)playerChrome.Visibility=Visibility.Collapsed;
            await Save("ready");
            var commandPath=Path.Combine(folder,"plain-playback-command.txt");
            while(!shutdownRunning&&playerOverlay!=null)
            {
                await Task.Delay(200,lifetime.Token);
                if(!File.Exists(commandPath))continue;
                var command=(await File.ReadAllTextAsync(commandPath,lifetime.Token)).Trim();File.Delete(commandPath);
                switch(command)
                {
                    case "info":await ShowPlaybackInfoAsync();break;
                    case "hdr-state":break;
                    case "menu-layout":
                        TouchPlayer();ShowPlayerQuickMenu();await Task.Delay(400,lifetime.Token);PaintHdrScene();
                        var labels=GlassDescendants(playerMenu!).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Where(x=>x.Name=="QuickMenuLabel").Select(x=>new{x.Text,x.ActualWidth,x.ActualHeight,x.LineHeight,x.BaselineOffset,x.MaxLines,trimming=x.TextTrimming.ToString(),font=x.FontFamily.Source}).ToArray();
                        await File.WriteAllTextAsync(Path.Combine(folder,"menu-layout-qa.json"),JsonSerializer.Serialize(new{labels,layouts=hdrSceneRenderer?.TextLayoutState}));break;
                    case "display-peak":
                        var displayPeakChecks=new List<object>();
                        foreach(var raw in new double?[]{999.9999389648438,270.5,10,10000,null,double.NaN})
                        {
                            var option=Luma.Infrastructure.MpvDisplayLuminance.TargetPeak(raw);await Engine.SetAsync("target-peak",option);
                            var actualPeak=Engine.Read("target-peak");if(actualPeak!=option)throw new InvalidOperationException("Display peak round trip differs: "+actualPeak+"/"+option);
                            displayPeakChecks.Add(new{input=raw is {} value&&double.IsFinite(value)?raw:null,option,actualPeak});
                        }
                        await Engine.SetAsync("target-peak",Luma.Infrastructure.MpvDisplayLuminance.TargetPeak(OutputColorSpace()=="pq"?displayColor.PeakNits:null));
                        await File.WriteAllTextAsync(Path.Combine(folder,"display-peak-qa.json"),JsonSerializer.Serialize(new{passed=true,displayPeakChecks}));break;
                    case "chrome-performance":await RunChromePerformanceQaAsync();break;
                    case "quick-menus":
                        var menuChecks=new List<object>();await CheckQuickMenuQaAsync(menuChecks);await CheckCompactQuickMenuQaAsync(menuChecks);
                        await File.WriteAllTextAsync(Path.Combine(folder,"quick-menus-qa.json"),JsonSerializer.Serialize(new{passed=true,menuChecks}));break;
                    case "icons":
                        TouchPlayer();await Task.Delay(200,lifetime.Token);
                        var icons=await CheckHdrIconsQaAsync(playerOverlay!);
                        await File.WriteAllTextAsync(Path.Combine(folder,"hdr-icons-qa.json"),JsonSerializer.Serialize(new{passed=true,icons}));break;
                    case "overlay-color":
                        var checks=new List<object>();await CheckPlaybackOverlayReadabilityQaAsync(checks);
                        await File.WriteAllTextAsync(Path.Combine(folder,"hdr-overlay-color-qa.json"),JsonSerializer.Serialize(new{passed=true,checks}));break;
                    case "hide":ClosePlaybackInfo();break;
                    case "pause":await player.PauseAsync();break;
                    case "play":await player.PlayAsync();break;
                    case "seek":await player.SeekAsync(TimeSpan.FromSeconds(120));break;
                    case "2x":await SetVfgPreferenceAsync("插帧倍数","2×");await SetPlayerMotionModeAsync("NVIDIA VFG");break;
                    case "3x":await SetVfgPreferenceAsync("插帧倍数","3×");await SetPlayerMotionModeAsync("NVIDIA VFG");break;
                    case "off":await SetPlayerMotionModeAsync("关闭");break;
                    case "gc":GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();break;
                    case "half":await player.SetSpeedAsync(.5);break;
                    case "fast":await player.SetSpeedAsync(2);break;
                    case "normal":await player.SetSpeedAsync(1);break;
                    case "sync-display":await Engine.SetAsync("video-sync","display-resample");break;
                    case "sync-audio":await Engine.SetAsync("video-sync","audio");break;
                    case "vsroff":await SetPlayerEnhancementModeAsync("RTX Video Super Resolution","关闭");break;
                    case "vsron":await SetPlayerEnhancementModeAsync("RTX Video Super Resolution","开启");break;
                    case "hdroff":await SetPlayerEnhancementModeAsync("RTX Video HDR","关闭");break;
                    case "hdron":await SetPlayerEnhancementModeAsync("RTX Video HDR","开启");break;
                    case "glass-frame":
                        await UpdateGlassFrameAsync();
                        if(glassPixels is {} pixels)
                        {
                            using var stream=File.OpenWrite(Path.Combine(folder,"overlay-source-qa.png"));
                            using var bitmap=Microsoft.Graphics.Canvas.CanvasBitmap.CreateFromBytes(UiCanvasDevice.Current,pixels.Bgra,pixels.Width,pixels.Height,Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
                            await bitmap.SaveAsync(stream.AsRandomAccessStream(),Microsoft.Graphics.Canvas.CanvasBitmapFileFormat.Png);
                        }
                        break;
                    case "native-only":
                        if(smoothPopup is {} popup)
                        {popup.IsOpen=false;try{await Task.Delay(6000,lifetime.Token);}finally{if(!closingPlayer&&!shutdownRunning)popup.IsOpen=true;}}
                        break;
                    case "chrome":TouchPlayer();break;
                    case "menu":TouchPlayer();ShowPlayerQuickMenu();break;
                    case "nomenu":ClosePlayerMenu();break;
                    case "reopen":
                        await ClosePlayerAsync();await OpenLocalFileAsync(fixture);await player.SeekAsync(TimeSpan.FromSeconds(120));EnterFullscreen();TouchPlayer();break;
                    case "cold-reopen":
                        openingPlayer=true;
                        try{await ClosePlayerAsync();}finally{openingPlayer=false;}
                        await OpenLocalFileAsync(fixture);await player.SeekAsync(TimeSpan.FromSeconds(120));EnterFullscreen();TouchPlayer();break;
                    case "noglass":StopPlayerGlassRendering();Engine.SetGpuGlassRegions([]);break;
                    case "transparent":playerOverlay!.Background=null;break;
                    case "new-popup":
                        if(smoothPopup is {} old)
                        {
                            old.IsOpen=false;old.Child=null;shell.Children.Remove(old);
                            smoothPopup=cachedSmoothPopup=new(){ShouldConstrainToRootBounds=false,IsLightDismissEnabled=false,XamlRoot=shell.XamlRoot,Child=playerOverlay};
                            shell.Children.Add(smoothPopup);smoothPopup.IsOpen=true;
                        }
                        break;
                    case "damage":
                        if(forceDamage==null)
                        {
                            var brush=new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(1,0,0,0));
                            playerOverlay!.Background=brush;var tick=0;
                            forceDamage=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(33)};
                            forceDamage.Tick+=(_,_)=>brush.Color=Windows.UI.Color.FromArgb(1,0,0,(byte)(++tick&1));
                        }
                        forceDamage.Start();break;
                    case "damageoff":forceDamage?.Stop();if(playerOverlay!=null)playerOverlay.Background=UiTheme.Raw("#01000000");break;
                    case "close":
                        await ClosePlayerAsync();await Save(command);
                        if(Environment.GetEnvironmentVariable("WINFUSE_QA_FRAMEWORK_CLOSE")=="1")base.Close();else Close();
                        return;
                }
                await Task.Delay(300,lifetime.Token);await Save(command);
            }
            async Task Save(string command)
            {
                var properties=await Task.Run(()=>new{vf=Engine.Read("vf"),shaders=Engine.Read("glsl-shaders"),hwdec=Engine.Read("hwdec-current"),api=Engine.Read("gpu-api"),csp=Engine.Read("d3d11-output-csp"),targetPeak=Engine.Read("target-peak"),vsr=Engine.Read("winfuse-vsr"),scaler=Engine.Read("scale"),videoSync=Engine.Read("video-sync"),queueDepth=Engine.Read("swapchain-depth"),shaderCache=Engine.Read("gpu-shader-cache-dir")});
                var focused=Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(shell.XamlRoot);
                StartupTrace.Mark("player-gpu-glass-stats",new{stats=Engine.GpuGlassDiagnostics,cpuCaptures=glassFrameSamples});
                await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=true,command,pid=Environment.ProcessId,fixture,adapter=Engine.GpuAdapter,properties,hdrScene=HdrSceneState(),enhancements=Engine.Enhancements,interpolation=Engine.MotionInterpolationStatus,snapshot=player.Snapshot,observed=Engine.ObservedDiagnostics,vsrFrames=Engine.RtxSdkVsrFrames,hdrFrames=Engine.SourceTrueHdrFrames,vfg=Engine.LastVfgMetadata,info=playbackInfoText?.Text,fps=CachedDisplayFps(),input=new{focused=focused?.GetType().Name,anchorFocused=ReferenceEquals(focused,playerKeyboardAnchor),popupOpen=smoothPopup?.IsOpen,chrome=playerChrome?.Visibility.ToString()},at=DateTimeOffset.UtcNow},new JsonSerializerOptions{WriteIndented=true}),lifetime.Token);
            }
        }
        catch(Exception ex){await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,error=ex.ToString()}));}
        finally{forceDamage?.Stop();}
    }
}
