using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.Storage.Pickers;
using System.Runtime.InteropServices;
namespace Luma.App;
public sealed partial class MainWindow
{
    private Grid? playerOverlay,videoSurface;
    private Grid? openingPlayerOverlay;
    private SwapChainVideoHost? videoHost;
    private FrameworkElement? videoPanel;
    private NativeVideoHost? smoothHost;
    private Microsoft.UI.Xaml.Controls.Primitives.Popup? smoothPopup,cachedSmoothPopup;
    private string lastVideoSize="";
    private CancellationTokenSource? resizeEnhancementCancellation,playbackOpenCancellation;
    private AppWindowPresenter? libraryPresenter;
    private (double Width,double Height)? libraryWindowSize;
    private Microsoft.Graphics.Display.DisplayInformation? displayInfo;
    private string displayInfoDevice = "", appliedPlaybackDisplay = "";
    private bool? appliedPlaybackHdr;
    private HdrDisplayProfile? appliedPlaybackColor;
    [StructLayout(LayoutKind.Sequential)]private struct PlaybackClientRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]private static extern bool GetClientRect(nint window,out PlaybackClientRect rect);
    private (int Width,int Height) NativePlaybackSize()
    {
        if(GetClientRect(WinRT.Interop.WindowNative.GetWindowHandle(this),out var rect)&&rect.Right>rect.Left&&rect.Bottom>rect.Top)
            return (rect.Right-rect.Left,rect.Bottom-rect.Top);
        var scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
        return (Math.Max(1,(int)Math.Round(shell.ActualWidth*scale)),Math.Max(1,(int)Math.Round(shell.ActualHeight*scale)));
    }
    private bool displayHdrUpdateBusy, displayHdrUpdateAgain;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? displayHdrUpdateTimer;
    private bool IsDisplayHdrEnabled()
        => ReadDisplayColor().HdrEnabled;
    private void OnDisplayAdvancedColorChanged(Microsoft.Graphics.Display.DisplayInformation sender,object args) =>
        DispatcherQueue.TryEnqueue(()=>QueueDisplayHdrStateUpdate(true));
    private void QueueDisplayHdrStateUpdate(bool force=false)
    {
        if(shutdownRunning)return;
        var enabled=IsDisplayHdrEnabled();
        if(playerOverlay==null&&!openingPlayer&&!closingPlayer&&selected is {} current&&mediaPreparationId==current.Id&&
            (mediaPreparationDisplay!=displayInfoDevice||mediaPreparationHdr!=enabled||mediaPreparationLuid!=ConnectedPlaybackAdapter()?.Luid))
            QueueMediaPreparation(current,true);
        if(playerOverlay==null||openingPlayer||closingPlayer)return;
        var connected=ConnectedPlaybackAdapter(force);
        if(!force&&appliedPlaybackDisplay==displayInfoDevice&&appliedPlaybackHdr==enabled&&appliedPlaybackColor==displayColor&&Engine.UsesAdapter(connected))return;
        displayHdrUpdateTimer??=CreateDisplayHdrUpdateTimer();
        displayHdrUpdateTimer.Stop();displayHdrUpdateTimer.Start();
    }
    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateDisplayHdrUpdateTimer()
    {
        var timer=DispatcherQueue.CreateTimer();timer.IsRepeating=false;timer.Interval=TimeSpan.FromMilliseconds(90);
        timer.Tick+=(_,_)=>_ = ControlAsync(UpdateDisplayHdrStateAsync);
        return timer;
    }
    private async Task UpdateDisplayHdrStateAsync()
    {
        if(playerOverlay==null||openingPlayer||closingPlayer||shutdownRunning)return;
        if(displayHdrUpdateBusy){displayHdrUpdateAgain=true;return;}
        displayHdrUpdateBusy=true;
        try
        {
            do
            {
                displayHdrUpdateAgain=false;
                var stage=playerOverlay;var enabled=IsDisplayHdrEnabled();var device=displayInfoDevice;
                var connected=ConnectedPlaybackAdapter();
                if(connected!=null&&!Engine.UsesAdapter(connected)&&selected is {} current)
                {
                    await ReopenForDisplayAdapterAsync(current);
                    if(playerOverlay!=null&&Engine.UsesAdapter(connected)&&displayInfoDevice==device)
                    {appliedPlaybackDisplay=device;appliedPlaybackHdr=enabled;appliedPlaybackColor=displayColor;}
                    continue;
                }
                if(appliedPlaybackDisplay==device&&appliedPlaybackHdr==enabled&&appliedPlaybackColor?.SameVideoOutput(displayColor)==true)
                {
                    // SDR desktop brightness does not change the video's color mode.
                    appliedPlaybackColor=displayColor;continue;
                }
                var color=displayColor;
                var vsr=VideoEnhancementPolicy.Mode(preferences.GetChoice("RTX Video Super Resolution","自动"));
                var hdr=VideoEnhancementPolicy.Mode(preferences.GetChoice("RTX Video HDR","自动"));
                var nvidia=Engine.IsNvidiaGpu;
                var output=(Engine.GpuNextRenderingRequested||Engine.NvidiaSdkRequested)&&preferences.GetChoice("HDR 输出","自动")=="自动";
                var peak=OutputColorSpace()=="pq"&&color.HdrEnabled?color.PeakNits:null;
                await ConfigureEnhancementInBackgroundAsync(async()=>
                {
                    await Engine.ConfigureEnhancementsAsync(vsr,hdr,nvidia,enabled);
                    if(Engine.AmdSdkRequested)await Engine.ConfigureAmdEnhancementsAsync(VideoEnhancementPolicy.Mode(preferences.GetChoice("AMD VideoSR","自动")),VideoEnhancementPolicy.Mode(preferences.GetChoice("AMD HDR 映射","自动")),enabled);
                    if(output)
                    {
                        await Engine.SetAsync("d3d11-output-csp",enabled?"pq":"srgb");
                        await Engine.SetAsync("target-trc",enabled?"pq":"srgb");
                        await Engine.SetAsync("target-prim",enabled?"bt.2020":"bt.709");
                    }
                    await Engine.SetAsync("target-peak",MpvDisplayLuminance.TargetPeak(peak));
                });
                if(!ReferenceEquals(stage,playerOverlay)||closingPlayer||shutdownRunning)return;
                appliedPlaybackDisplay=device;appliedPlaybackHdr=enabled;appliedPlaybackColor=color;playbackInfoDetails=null;
                StartupTrace.Mark("player-display-applied",new{device,hdrEnabled=enabled});
            }
            while(displayHdrUpdateAgain&&playerOverlay!=null&&!openingPlayer&&!closingPlayer&&!shutdownRunning);
        }
        finally{displayHdrUpdateBusy=false;}
    }
    private string OutputColorSpace()
    {
        var choice=preferences.GetChoice("HDR 输出","自动");if(choice=="SDR")return "srgb";if(choice=="HDR10")return "pq";
        return IsDisplayHdrEnabled()?"pq":"srgb";
    }
    private PlayerSeekBar? timeline;
    private TextBlock? timeLabel;
    private Button? pauseButton;
    private bool updatingTimeline,closingPlayer,repeatingPlayer,openingPlayer,playerDialog;
    private Task playerCleanup=Task.CompletedTask,progressSaveTask=Task.CompletedTask;
    private Task? playerCloseRequest;
    private int playerOpenFailures;
    private Func<string,CancellationToken,Task>? playbackOpenQaBarrier;
    private readonly SemaphoreSlim progressSaveGate=new(1,1);
    private DateTimeOffset lastProgressSave;
    private double SeekStep(bool forward)=>double.TryParse(preferences.GetChoice(forward?"快进":"后退","10 秒").Split(' ')[0],out var seconds)?seconds:10;
    private void AttachComposedVideo(nint chain)
    {
        if(HdrSceneRequested){SetHdrSceneVideo(chain);return;}
        if(videoHost==null)
        {
            // A scene failure may occur between creating the stage and
            // presenting its first frame. Keep the same composition output.
            if(videoSurface==null||videoPanel==null)throw new InvalidOperationException("Video stage missing");
            var slot=videoSurface.Children.IndexOf(videoPanel);
            if(slot<0)throw new InvalidOperationException("Video stage detached");
            var panel=new SwapChainPanel();
            videoSurface.Children.RemoveAt(slot);
            videoPanel=panel;
            videoSurface.Children.Insert(slot,panel);
            videoHost=new(panel);lastVideoSize="";
            videoSurface.UpdateLayout();
            StartupTrace.Mark("player-composition-fallback");
        }
        videoHost.Attach(chain);
        ResizeVideo();
    }
    private void ResizeVideo()
    {
        if(closingPlayer||shutdownRunning||(videoHost==null&&smoothHost==null&&!HdrSceneRequested)||videoSurface==null||videoSurface.ActualWidth<=0)return;
        if(videoPanel==null)return;
        videoPanel.Width=double.NaN;videoPanel.Height=double.NaN;videoPanel.HorizontalAlignment=HorizontalAlignment.Stretch;videoPanel.VerticalAlignment=VerticalAlignment.Stretch;
        if(videoPanel.ActualWidth<=0||videoPanel.ActualHeight<=0)return;
        var scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
        if(smoothHost!=null)
        {
            var nativeSize=NativePlaybackSize();smoothHost.Resize(0,0,nativeSize.Width,nativeSize.Height);
            if(playerOverlay!=null){playerOverlay.Width=shell.ActualWidth;playerOverlay.Height=shell.ActualHeight;}
            return;
        }
        var composition=videoHost;if(composition==null&&!HdrSceneRequested)return;
        var size=$"{Math.Max(1,(int)Math.Round(videoPanel.ActualWidth*scale))}x{Math.Max(1,(int)Math.Round(videoPanel.ActualHeight*scale))}";
        if(size!=lastVideoSize)
        {
            lastVideoSize=size;composition?.UpdateScale();_ = Engine.SetAsync("d3d11-composition-size",size);
            resizeEnhancementCancellation?.Cancel();resizeEnhancementCancellation?.Dispose();resizeEnhancementCancellation=new();
            _ = ResizeEnhancementsAsync((int)Math.Round(videoPanel.ActualWidth*scale),(int)Math.Round(videoPanel.ActualHeight*scale),resizeEnhancementCancellation.Token);
        }
    }
    private async Task ResizeEnhancementsAsync(int width,int height,CancellationToken ct)
    {
        try{await Task.Delay(250,ct);ct.ThrowIfCancellationRequested();if(playerOverlay!=null&&!openingPlayer&&!closingPlayer)await Engine.ResizeOutputAsync(Math.Max(1,width),Math.Max(1,height));}
        catch(OperationCanceledException){}catch(Exception ex) when(ex is InvalidOperationException or ObjectDisposedException){}
    }
    private async Task OpenPlayerAsync(MediaItem item,double? resume=null,double? resumeSpeed=null,bool pause=false,string? audioTrack=null,string? subtitleTrack=null,string? externalSubtitle=null,string? externalTitle=null,string? externalLanguage=null,DisplayArea? displayTarget=null,double? resumeVolume=null,string? resumeDevice=null)
    {
        if(openingPlayer||shutdownRunning)return;openingPlayer=true;
        var replacing=false;Grid? openingStage=null;
        StartupTrace.Mark("player-open-start");
        using var openingCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);playbackOpenCancellation=openingCancellation;var openToken=openingCancellation.Token;
        try
        {
            if(playerCloseRequest is {} closing)await closing.WaitAsync(openToken);
            await playerCleanup.WaitAsync(openToken);
            openToken.ThrowIfCancellationRequested();
            // On a live FP16 stage only the video swap chain is bound to the
            // decoder. Keep the input tree, current window mode and geometry
            // in place while replacing the decoder and presentation device.
            var movingStage=switchingPlayerGpu&&displayTarget!=null&&HdrSceneRequested&&hdrSceneVideo!=0&&
                playerOverlay!=null&&videoPanel is Grid&&smoothHost==null&&selected?.Id==item.Id;
            replacing=movingStage||playerOverlay!=null&&!switchingPlayerGpu&&displayTarget==null&&Engine.UsesAdapter(ConnectedPlaybackAdapter(true));
            // A media replacement opens into the existing stage. Closing that
            // stage must cancel this open just as it cancels a newly built one.
            openingPlayerOverlay=replacing?playerOverlay:null;
            if(replacing)openingStage=playerOverlay;
            if(replacing)
            {
                advancedPlaybackSession=null;ClosePlayerAdvanced();ClosePlaybackInfo();ClosePlayerMenu();
                await playerSettingsPause;await CancelSeekKeyAsync();
                if(!movingStage){UpdateTraktPlayback(player.Snapshot,true);await SaveProgressAsync();}
                await player.PauseAsync();EnsureOpeningStage();
                if(HdrSceneRequested)SetHdrSceneVideo(0);
                else videoHost?.Detach();
                directGlassRegions=[];lastVideoSize="";
                resizeEnhancementCancellation?.Cancel();
                if(!movingStage){ReleaseSourcePlayback();ReleaseSeekPreview(keepSurface:true);}
                else HideSeekPreview();
                StartupTrace.Mark(movingStage?"player-adapter-switch-in-place":"player-media-switch-in-place");
            }
            else if(playerOverlay!=null)await ClosePlayerAsync();
            if(!replacing&&(!switchingPlayerGpu||libraryWindowSize==null))
            {
                var scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96d;
                libraryWindowSize=(AppWindow.Size.Width/scale,AppWindow.Size.Height/scale);
                StartupTrace.Mark("library-window-size-saved",new{width=libraryWindowSize.Value.Width,height=libraryWindowSize.Value.Height,scale});
            }
            if(displayTarget!=null&&!movingStage)
            {
                AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
                var area=displayTarget.WorkArea;var inset=Math.Min(30,Math.Min(area.Width,area.Height)/20);
                // Move first so GetDpiForWindow reports the destination scale.
                // A fixed 1280x900 physical-pixel rectangle used to shrink the
                // library on every switch between differently scaled screens.
                AppWindow.Move(new(area.X+inset,area.Y+inset));
                var scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96d;
                var size=libraryWindowSize??throw new InvalidOperationException("Library geometry is unavailable");
                AppWindow.Resize(new(Math.Min((int)Math.Round(size.Width*scale),area.Width-2*inset),Math.Min((int)Math.Round(size.Height*scale),area.Height-2*inset)));
            }
            libraryGlass?.Dispose();libraryGlass=null;detailGlass?.Dispose();detailGlass=null;
            await PrepareSourcePlaybackAsync(item,openToken);
            if(thumbnailSession==null)thumbnailWarmCancellation?.Cancel();
            openToken.ThrowIfCancellationRequested();
            CancelSceneSlide();
            if(!replacing){libraryPresenter=AppWindow.Presenter;EnterPlayerFullscreen();}
            selected=item;floatingNav.Visibility=Visibility.Collapsed;pageHost.Visibility=Visibility.Collapsed;
            // A silent preload can publish volume=0 while the new UI is being
            // built. The requested volume comes from the user's preference,
            // never from a slider updated by that old paused snapshot.
            var initialVolume=double.TryParse(preferences.GetChoice("volume","0.7"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var preferredVolume)?preferredVolume:.7;
            if(resumeVolume.HasValue)initialVolume=resumeVolume.Value;
            var interpolation=PlaybackInterpolation(item.Technical?.FrameRate??0);
            SelectDisplayGraphics(connectedPlaybackAdapter);
            var motionMode=interpolation.AmdMode;var smooth=replacing?smoothHost!=null:UseNvidiaNative(interpolation);var adapter=PlaybackAdapter(interpolation);
            if(smooth&&!replacing)
            {
                // Establish the render-only window below the controls before
                // the latter enter their final XAML island. Never load controls
                // in the main root and then move their providers to a popup.
                smoothHost=preparedVideoHost??new(WinRT.Interop.WindowNative.GetWindowHandle(this),ownedPopup:true);preparedVideoHost=null;
                var initialSize=NativePlaybackSize();smoothHost.Resize(0,0,initialSize.Width,initialSize.Height);smoothHost.Show(true);
            }
            if(!replacing)await BuildPlayerStage(item,smooth);else SetPlayerTitles(item);
            openingStage=playerOverlay;EnsureOpeningStage();
            if(StartupTrace.LocalQa&&playbackOpenQaBarrier is {} builtBarrier)await builtBarrier("stage-built",openToken);
            EnsureOpeningStage();
            await FinishPlayerPreparationAsync(openToken);
            // OpenAsync consumes a completed paused candidate; do not cancel it.
            CancelDetailResumeExpiry();
            mediaPreparationCancellation?.Dispose();mediaPreparationCancellation=null;mediaPreparationId=null;
            EnsureOpeningStage();
            // Native HWND presentation needs layout geometry only. Creating an
            // unused SwapChainPanel also creates a composition video bridge;
            // keep that bridge exclusive to actual composition presentation.
            if(!replacing)
            {
                videoPanel=smooth||HdrSceneRequested?new Grid():new SwapChainPanel();
                videoPanel.HorizontalAlignment=HorizontalAlignment.Stretch;videoPanel.VerticalAlignment=VerticalAlignment.Stretch;
                while(videoSurface!.Children.Count>1)videoSurface.Children.RemoveAt(1);
                videoSurface.Children.Add(videoPanel);videoHost=videoPanel is SwapChainPanel compositionPanel?new(compositionPanel):null;videoSurface.LayoutUpdated+=OnVideoLayoutUpdated;
            }
            var start=resume??(preferences.GetChoice("继续播放","开启")=="开启"&&!item.Watched?item.PositionSeconds:0);
            var speedValue=preferences.GetChoice("播放速度","正常");var initialSpeed=double.TryParse(speedValue.TrimEnd('×'),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var speed)?speed:1;
            if(smooth)
            {
                if(adapter==null)throw new NotSupportedException("没有可用的 NVIDIA 显卡。");
                openToken.ThrowIfCancellationRequested();
                motionMode=VideoEnhancementMode.Disabled;
                var dpi=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
                var nativeSize=NativePlaybackSize();smoothHost!.Resize(0,0,nativeSize.Width,nativeSize.Height);
                Engine.AttachWindow(smoothHost.Handle);
            }
            else
            {
                if(preparedVideoHost is {} prepared)
                {preparedVideoHost=null;try{await Engine.CloseAsync();}finally{prepared.Dispose();}EnsureOpeningStage();}
                Engine.AttachWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            }
            ResetDisplayFps();
            // Creating a decoder can outlast a drag across displays. Never
            // attach the old monitor's chain to the new FP16 scene. Retarget
            // here while the original position, tracks and pause are intact.
            nint swapChain=0;
            bool RedirectOpening(string phase)
            {
                if(smooth||!HdrSceneRequested)return false;
                var latest=ConnectedPlaybackAdapter(true);
                if(latest==null||latest.Luid==interpolation.GpuLuid)return false;
                var from=interpolation.GpuLuid;
                interpolation=PlaybackInterpolation(item.Technical?.FrameRate??0);
                motionMode=interpolation.AmdMode;
                SelectDisplayGraphics(connectedPlaybackAdapter);
                StartupTrace.Mark("player-display-retarget",new{phase,from,to=interpolation.GpuLuid});
                return true;
            }
            RedirectOpening("before-open");
            while(true)
            {
                var outputScale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
                var options=PlaybackSettings(item,interpolation with{AmdMode=motionMode},start,initialVolume,resumeSpeed??initialSpeed,
                    Math.Max(1,(int)Math.Round(videoSurface!.ActualWidth*outputScale)),Math.Max(1,(int)Math.Round(videoSurface!.ActualHeight*outputScale)));
                // Use the actual stage selected above even if FP16 recovery
                // occurred while the decoder or UI was being prepared.
                options=options with{Composition=!smooth};
                if(!string.IsNullOrEmpty(resumeDevice))options=options with{AudioDevice=resumeDevice};
                await player.OpenAsync(ResolvePlayback(item),options,openToken);
                EnsureOpeningStage();
                if(StartupTrace.LocalQa&&playbackOpenQaBarrier is {} decodedBarrier)await decodedBarrier("decoded",openToken);
                EnsureOpeningStage();
                if(!smooth)
                {
                    swapChain=await Task.Run(async()=>
                    {
                        for(int i=0;i<40;i++){var value=Engine.SwapChain;if(value!=0)return value;await Task.Delay(50,openToken);}
                        throw new IOException("无法创建 DXGI 视频画面。");
                    },openToken);
                }
                // Decode runs concurrently with the page movement. Reveal the native
                // HWND only after the moving XAML stage has reached its destination.
                await Task.WhenAny(sceneSlide,Task.Delay(350,openToken));
                EnsureOpeningStage();CancelSceneSlide();
                if(!RedirectOpening("before-present"))break;
                EnsureOpeningStage();
            }
            if(StartupTrace.LocalQa&&playbackOpenQaBarrier is {} presentBarrier)await presentBarrier("present",openToken);
            EnsureOpeningStage();
            StartupTrace.Mark("player-first-frame");
            if(StartupTrace.Enabled)_ = Task.Run(()=>StartupTrace.RecordOpenTimings(Engine.OpenTimings));
            if(Engine.LastPreparationMiss.Count>0)StartupTrace.Mark("player-preparation-miss",new{keys=Engine.LastPreparationMiss});
            // Reassert the default after asynchronous decoder/window setup. A
            // presenter change during initialization must not expose a caption.
            if(!replacing)EnterPlayerFullscreen();SyncWindowChrome();
            if(smooth&&!replacing)
            {
                // A fully transparent native popup drops its pointer input
                // region when the chrome hides. Keep the minimum alpha on
                // its canvas so the entire video area can reveal controls.
                playerOverlay!.Background=UiTheme.Raw("#01000000");videoSurface!.Background=null;videoPanel!.Opacity=0;
                playerOverlay.Width=shell.ActualWidth;playerOverlay.Height=shell.ActualHeight;
                smoothHost!.Show(true);
            }
            else if(!smooth)AttachComposedVideo(swapChain);
            else smoothHost!.Show(true);
            UpdatePlayerWindowButtons();lastVideoSize="";ResizeVideo();
            await SetPlayerZoomAsync(preferences.GetChoice("缩放模式","适应"));
            await Engine.SetAsync("video-aspect-override",preferences.GetChoice("宽高比","自动") switch{"自动"=>"-1","2.35:1"=>"2.35",var v=>v});
            await Engine.SetAsync("audio-delay",Numeric(double.TryParse(preferences.GetChoice("音频延迟","0"),out var delay)?delay/1000:0));
            await ApplyPlayerSubtitlesAsync();
            if(preferences.GetToggle("立体声使用低频声道",false))await ApplyPlayerAudioAsync();
            await SetPlayerStereoAsync(preferences.GetChoice("3D 模式","自动"));
            if(audioTrack!=null&&player.AudioTracks.Any(x=>x.Id==audioTrack))await player.SelectAudioAsync(audioTrack);
            if(subtitleTrack!=null&&(subtitleTrack=="no"||player.SubtitleTracks.Any(x=>x.Id==subtitleTrack)))await player.SelectSubtitleAsync(subtitleTrack=="no"?null:subtitleTrack);
            if(externalSubtitle!=null&&File.Exists(externalSubtitle))await Engine.AddSubtitleAsync(externalSubtitle,externalTitle,externalLanguage);
            if(!pause)await player.PlayAsync();EnsureOpeningStage();
            if(movingStage){LayoutPlayerChrome();TouchPlayer();}
            if(smooth&&!replacing&&smoothPopup is {} inputPopup)
            {
                // Decoder startup can raise its owned HWND after the input
                // popup was laid out. Reopen that popup after native startup
                // so the visible controls also own the topmost input surface.
                // Window-mode transitions use the same supported popup cycle.
                inputPopup.IsOpen=false;inputPopup.IsOpen=true;
            }
            lastProgressSave=DateTimeOffset.UtcNow;UpdatePlayer(player.Snapshot);pauseButton!.Focus(FocusState.Programmatic);SavePreferences();WarmSeekPreview(item,2000);StartTraktPlayback(item);
            await WaitPlayerUiCommitAsync(openingStage!,openToken);EnsureOpeningStage();
        }
        catch(Exception) when(openToken.IsCancellationRequested)
        {
            StartupTrace.Mark("player-opening-canceled");
            if(!shutdownRunning&&closingPlayer)await (playerCloseRequest??playerCleanup);
            else if(!shutdownRunning&&playerOverlay!=null)await ClosePlayerAsync();
            else if(!shutdownRunning)ReleaseSourcePlayback();
        }
        catch(Exception ex)
        {
            playerOpenFailures++;
            var context=new{replacing,stagePresent=playerOverlay!=null};
            StartupTrace.Mark("player-open-failed",new{replacing,stagePresent=playerOverlay!=null,error=ex.ToString()});
            await PlaybackFailureLog.WriteAsync("open",ex,context);
            if(shutdownRunning)return;
            if(playerOverlay!=null)await ClosePlayerAsync();else ReleaseSourcePlayback();
            if(!shutdownRunning)await NoticeAsync("无法播放",ex.Message);
        }
        finally
        {
            playbackOpenCancellation=null;openingPlayerOverlay=null;openingPlayer=false;
            RestorePlaybackFocus();
            if(openToken.IsCancellationRequested&&!shutdownRunning&&!closingPlayer&&playerOverlay==null&&playerPreparation?.IsCompleted!=false)
            {
                playerPreparation=PrepareNativePlayerAsync();
                if(selected is {} current)QueueMediaPreparation(current);
            }
            QueueDisplayHdrStateUpdate();
        }
        void EnsureOpeningStage()
        {
            if(shutdownRunning||closingPlayer||openingStage==null||!ReferenceEquals(openingStage,playerOverlay))openingCancellation.Cancel();
            openToken.ThrowIfCancellationRequested();
        }
    }
    private void OnVideoLayoutUpdated(object? sender,object e){ResizeVideo();UpdateGlassGeometry();}
    private async Task WaitPlayerUiCommitAsync(Grid stage,CancellationToken token)
    {
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames=0;
        void Rendered(object? sender,object args){if(++frames>=2)ready.TrySetResult();}
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering+=Rendered;
        try
        {
            stage.UpdateLayout();
            // The native decoder's first frame precedes WinUI popup layout,
            // accessibility publication and focus. Return only after those
            // visual commits; an inactive window has a bounded fallback.
            await Task.WhenAny(ready.Task,Task.Delay(250,token));token.ThrowIfCancellationRequested();
            StartupTrace.Mark("player-ui-committed",new{frames,stage.IsLoaded});
        }
        finally{Microsoft.UI.Xaml.Media.CompositionTarget.Rendering-=Rendered;}
    }
    private async Task ControlAsync(Func<Task> action){try{await action();}catch(Exception ex){await PlayerNoticeAsync("播放操作失败",ex.Message);}}
    private Action? dismissPlayerNotice;
    private double? measuredDisplayFps;
    private DateTimeOffset measuredDisplayAt;
    private async Task PlayerNoticeAsync(string title,string message,Func<CancellationToken,Task<string>>? measure=null)
    {
        if(playerOverlay==null){await NoticeAsync(title,message);return;}
        if(playerDialog)return;
        HideSeekPreview();ClosePlayerMenu(animate:false);ClosePlaybackInfo();playerDialog=true;var stage=playerOverlay;
        if(playerChrome!=null)playerChrome.Visibility=Visibility.Collapsed;
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shade=new Grid{Background=UiTheme.Raw("#00000000"),Padding=new(18)};
        var rows=new Grid{Padding=new(24,20,24,16),RowSpacing=12};
        rows.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        rows.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var text=new StackPanel{Spacing=14};
        text.Children.Add(PlayerText(title,25));
        var body=PlayerText(message,16);text.Children.Add(body);
        rows.Children.Add(new ScrollViewer{Name="PlayerNoticeContent",Content=text,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var close=PlayerAction("知道了",()=>done.TrySetResult());close.Name="PlayerNoticeClose";
        close.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetRow(close,1);rows.Children.Add(close);
        var card=PlayerGlass(rows,24,panel:true);card.MaxWidth=660;
        card.HorizontalAlignment=HorizontalAlignment.Stretch;card.VerticalAlignment=VerticalAlignment.Center;
        shade.Children.Add(card);
        dismissPlayerNotice=()=>done.TrySetResult();AnimatePlayerPopup(card);stage.Children.Add(shade);close.Focus(FocusState.Programmatic);
        using var sampling=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        async Task Update()
        {
            try{var text=await measure!(sampling.Token);if(!sampling.IsCancellationRequested&&!done.Task.IsCompleted)body.Text=text;}
            catch(OperationCanceledException){}catch(Exception){if(!sampling.IsCancellationRequested&&!done.Task.IsCompleted)body.Text=message.Replace(UiStrings.Get("采样中"),UiStrings.Get("暂不可测"),StringComparison.Ordinal);}
        }
        if(measure!=null)_ = Update();
        using var cancellation=lifetime.Token.Register(()=>done.TrySetResult());
        try{await done.Task;}finally{sampling.Cancel();stage.Children.Remove(shade);dismissPlayerNotice=null;playerDialog=false;TouchPlayer();pauseButton?.Focus(FocusState.Programmatic);}
    }
    private void ShowVideoForDialog(bool visible)
    {
        if(closingPlayer||shutdownRunning)return;
        if(playerChrome!=null)playerChrome.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        videoHost?.Show(visible);smoothHost?.Show(visible);if(smoothPopup!=null)smoothPopup.IsOpen=visible;
        var stage=playerOverlay;var button=pauseButton;
        if(visible&&stage!=null)DispatcherQueue.TryEnqueue(()=>{if(!closingPlayer&&!shutdownRunning&&ReferenceEquals(stage,playerOverlay))button?.Focus(FocusState.Programmatic);});
    }
    private async Task ShowTrackDialogAsync(bool subtitles)
    {
        if(playerDialog)return;playerDialog=true;ShowVideoForDialog(false);
        try
        {
            var mpv=(MpvPlayerController)player;var tracks=subtitles?player.SubtitleTracks:player.AudioTracks;
            var choices=(subtitles?new[]{new PlaybackTrack("no","关闭字幕","","")}:Array.Empty<PlaybackTrack>()).Concat(tracks).ToArray();
            var content=new StackPanel{Spacing=12,Width=430};var list=new ListView{ItemsSource=choices.Select(x=>x.Label).ToArray(),SelectionMode=ListViewSelectionMode.Single,MaxHeight=300};
            var current=subtitles?mpv.SubtitleId:mpv.AudioId;list.SelectedIndex=Array.FindIndex(choices,x=>x.Id==current);content.Children.Add(list);
            var delay=new NumberBox{Header=UiStrings.Content("字幕延迟（秒）"),Value=double.TryParse(mpv.Read("sub-delay"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var d)?d:0,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Compact,SmallChange=.1,Minimum=-120,Maximum=120};
            var scale=new Slider{Header=UiStrings.Content("字幕大小"),Minimum=.5,Maximum=2,Value=double.TryParse(mpv.Read("sub-scale"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var s)?s:1};
            if(subtitles){content.Children.Add(delay);content.Children.Add(scale);}
            if(tracks.Count==0)content.Children.Add(Text(subtitles?"无内嵌字幕，可载入 SRT / ASS / PGS 等外部字幕。":"这个文件没有音轨。",14));
            var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=subtitles?UiStrings.Get("字幕"):UiStrings.Get("音轨"),Content=UiStrings.Content(content),PrimaryButtonText=UiStrings.Get("应用"),CloseButtonText=UiStrings.Get("取消"),SecondaryButtonText=subtitles?UiStrings.Get("载入字幕文件"):""};
            var result=await ShowGlassDialogAsync(dialog);
            if(result==ContentDialogResult.Primary)
            {
                if(list.SelectedIndex>=0){if(subtitles)await player.SelectSubtitleAsync(choices[list.SelectedIndex].Id=="no"?null:choices[list.SelectedIndex].Id);else await player.SelectAudioAsync(choices[list.SelectedIndex].Id);}
                if(subtitles){await mpv.SetAsync("sub-delay",delay.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));await mpv.SetAsync("sub-scale",scale.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));}
            }
            else if(result==ContentDialogResult.Secondary)
            {
                var picker=new FileOpenPicker();foreach(var ext in new[]{".srt",".ass",".ssa",".sub",".sup",".vtt"})picker.FileTypeFilter.Add(ext);
                WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var file=await picker.PickSingleFileAsync();if(file!=null)await mpv.AddSubtitleAsync(file.Path);
            }
        }
        catch(Exception ex){await NoticeAsync("音轨与字幕",ex.Message);}
        finally{playerDialog=false;ShowVideoForDialog(true);}
    }
    private async Task ShowChaptersAsync()
    {
        if(player.Chapters.Count==0){await PlayerNoticeAsync("章节","这个文件没有章节信息。");return;}
        if(playerDialog)return;playerDialog=true;ShowVideoForDialog(false);
        try{var list=new ListView{ItemsSource=player.Chapters.Select(x=>$"{x.Start:hh\\:mm\\:ss}  {x.Title}").ToArray(),SelectionMode=ListViewSelectionMode.Single,MaxHeight=360};
            var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("章节"),Content=UiStrings.Content(list),PrimaryButtonText=UiStrings.Get("跳转"),CloseButtonText=UiStrings.Get("取消")};
            if(await ShowGlassDialogAsync(dialog)==ContentDialogResult.Primary&&list.SelectedIndex>=0)await player.SeekAsync(player.Chapters[list.SelectedIndex].Start);
        }finally{playerDialog=false;ShowVideoForDialog(true);}
    }
    private MediaItem ResumeEpisode(MediaItem item){var series=items.Where(x=>x.Kind==MediaKind.Episode&&SameSeries(x,item)).OrderBy(x=>x.Season).ThenBy(x=>x.Episode).ToArray();return series.FirstOrDefault(x=>x.PositionSeconds>0&&!x.Watched)??series.FirstOrDefault(x=>!x.Watched)??series.FirstOrDefault()??item;}
    private IReadOnlyList<MediaItem> CurrentQueue()
    {
        if(selected?.HasMetadata==true&&selected.Kind==MediaKind.Episode)return items.Where(x=>x.HasMetadata&&x.Kind==MediaKind.Episode&&SameSeries(x,selected)).OrderBy(x=>x.Season).ThenBy(x=>x.Episode).ToArray();
        var ids=preferences.Playlists.Values.FirstOrDefault(x=>selected!=null&&x.Contains(selected.Id))??preferences.Watchlist;
        return ids.Select(id=>items.FirstOrDefault(x=>x.Id==id)).Where(x=>x!=null).Cast<MediaItem>().ToArray();
    }
    private async Task ShowQueueAsync()
    {
        if(playerDialog)return;playerDialog=true;ShowVideoForDialog(false);MediaItem? next=null;
        try{var queue=CurrentQueue();var list=new ListView{ItemsSource=queue.Select(x=>x.Kind==MediaKind.Episode?$"S{x.Season:00}E{x.Episode:00} · {x.EpisodeTitle??x.Title}":x.Title).ToArray(),MaxHeight=360,SelectedIndex=queue.ToList().FindIndex(x=>x.Id==selected?.Id)};
            var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("播放列表"),Content=UiStrings.Content(list),PrimaryButtonText=UiStrings.Get("播放"),CloseButtonText=UiStrings.Get("取消")};if(await ShowGlassDialogAsync(dialog)==ContentDialogResult.Primary&&list.SelectedIndex>=0)next=queue[list.SelectedIndex];
        }finally{playerDialog=false;ShowVideoForDialog(true);}if(next!=null)await OpenPlayerAsync(next);
    }
    private static bool SameSeries(MediaItem a,MediaItem b)=>a.TmdbId!=null&&b.TmdbId!=null?a.TmdbId==b.TmdbId:a.Title.Equals(b.Title,StringComparison.OrdinalIgnoreCase);
    private Task SeekTransportAsync(bool forward)=>ControlAsync(()=>preferences.GetChoice("跳过模式","时间")=="章节"?Engine.ChapterAsync(forward):Engine.SeekRelativeAsync(forward?SeekStep(true):-SeekStep(false),preferences.GetChoice("跳转精度","快速")=="精确"));
    private readonly SemaphoreSlim playerTransportGate=new(1,1);
    private async Task TogglePauseAsync()
    {
        var stage=playerOverlay;await playerTransportGate.WaitAsync();
        try
        {
            // Closing a settings surface can precede its asynchronous pause.
            // Finish that command before deciding what the next click means.
            Task pending;
            do{pending=playerSettingsPause;await pending;}while(!ReferenceEquals(pending,playerSettingsPause));
            if(stage==null||!ReferenceEquals(stage,playerOverlay)||closingPlayer||shutdownRunning)return;
            var current=await Engine.CaptureResumeStateAsync();
            if(!ReferenceEquals(stage,playerOverlay)||closingPlayer||shutdownRunning)return;
            if(current.State==PlaybackState.Playing)await player.PauseAsync();
            else
            {
                if(current.State==PlaybackState.Ended)await player.SeekAsync(TimeSpan.Zero);
                await player.PlayAsync();
            }
        }
        finally{playerTransportGate.Release();}
    }
    private int queuedPlayerUpdate;
    private void QueuePlayerUpdate()
    {
        if(Interlocked.Exchange(ref queuedPlayerUpdate,1)!=0)return;
        if(!DispatcherQueue.TryEnqueue(()=>{Interlocked.Exchange(ref queuedPlayerUpdate,0);UpdatePlayer(player.Snapshot);}))Interlocked.Exchange(ref queuedPlayerUpdate,0);
    }
    private void UpdatePlayer(PlaybackSnapshot snapshot)
    {
        if(shutdownRunning||closingPlayer||enhancementConfigurationPending||playerOverlay==null||timeline==null||timeLabel==null)return;
        if(openingPlayer&&snapshot.State is PlaybackState.Closed or PlaybackState.Ready)return;
        if(PlayerSettingsVisible&&snapshot.State==PlaybackState.Playing)PauseForPlayerSettings();
        if(!openingPlayer&&!closingPlayer)UpdateTraktPlayback(snapshot);
        if(playerChrome?.Visibility==Visibility.Visible)RefreshPlayerTimeline(snapshot);
        UpdatePlayerChrome(snapshot);
        StartupTrace.RecordVrr(Engine.VariableRefresh);
        StartupTrace.RecordInterpolation(Engine);

        if(!openingPlayer&&DateTimeOffset.UtcNow-lastProgressSave>TimeSpan.FromSeconds(15)){lastProgressSave=DateTimeOffset.UtcNow;_ = SaveProgressAsync();}
        if(snapshot.State==PlaybackState.Ended&&!repeatingPlayer&&!closingPlayer&&!openingPlayer)_ = OnPlaybackEndedAsync();
    }
    private void RefreshPlayerTimeline(PlaybackSnapshot snapshot)
    {
        if(timeline==null)return;
        updatingTimeline=true;
        try{timeline.Maximum=Math.Max(1,snapshot.Duration.TotalSeconds);timeline.Value=Math.Clamp(snapshot.Position.TotalSeconds,0,timeline.Maximum);}
        finally{updatingTimeline=false;}
    }
    private async Task OnPlaybackEndedAsync()
    {
        repeatingPlayer=true;
        try
        {
            await SaveProgressAsync();
            if(preferences.GetToggle("循环播放",false)){await player.SeekAsync(TimeSpan.Zero);await player.PlayAsync();}
            else if(preferences.GetChoice("连续播放","开启")=="开启")
            {var queue=CurrentQueue();var index=queue.ToList().FindIndex(x=>x.Id==selected?.Id);if(index>=0&&index+1<queue.Count)await OpenPlayerAsync(queue[index+1]);}
        }
        catch(Exception ex){ShowError(ex);}finally{repeatingPlayer=false;}
    }
    private Task SaveProgressAsync()
    {
        if(StartupTrace.LocalQa||playerOverlay==null||selected==null||player.Snapshot.State is PlaybackState.Closed or PlaybackState.Ready or PlaybackState.Failed)return progressSaveTask;
        // Capture before detaching the player. SQLite work must not block the UI,
        // and a queued periodic save must finish before the final close snapshot.
        var current=selected;var snapshot=player.Snapshot;
        return progressSaveTask=PersistProgressAsync(current,snapshot);
    }
    private static MediaItem WithProgress(MediaItem item,PlaybackSnapshot snapshot)=>item with{PositionSeconds=snapshot.Position.TotalSeconds,DurationSeconds=snapshot.Duration.TotalSeconds>0?snapshot.Duration.TotalSeconds:item.DurationSeconds,Watched=snapshot.State==PlaybackState.Ended||item.Watched||snapshot.Duration.TotalSeconds>0&&snapshot.Position.TotalSeconds/snapshot.Duration.TotalSeconds>=.95};
    private async Task PersistProgressAsync(MediaItem current,PlaybackSnapshot snapshot)
    {
        InvalidateNavigationPages();
        await progressSaveGate.WaitAsync();
        try
        {
            var value=await repository.UpdateExistingAsync(current.Id,latest=>WithProgress(latest,snapshot));
            if(value!=null&&ReferenceEquals(selected,current))selected=value;
        }
        finally{progressSaveGate.Release();}
    }
    private Task ClosePlayerAsync()
    {
        if(closingPlayer)return playerCloseRequest??playerCleanup;
        return playerCloseRequest=ClosePlayerCoreAsync();
    }
    private async Task ClosePlayerCoreAsync()
    {
        if(closingPlayer||playerOverlay==null||shutdownRunning)return;finishPlayerPageTransition?.Invoke();playerAdvancedBack=null;closingPlayer=true;dismissPlayerNotice?.Invoke();DismissToast();playerWindowRevision++;
        var retiringStage=playerOverlay;
        var unloaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void StageUnloaded(object sender,RoutedEventArgs args)=>unloaded.TrySetResult();
        retiringStage.Unloaded+=StageUnloaded;
        // Cancel only the stage being opened. Closing the previous stage while
        // switching files must not cancel the incoming session's token.
        if(ReferenceEquals(openingPlayerOverlay,playerOverlay))playbackOpenCancellation?.Cancel();
        displayHdrUpdateTimer?.Stop();appliedPlaybackDisplay="";appliedPlaybackHdr=null;appliedPlaybackColor=null;
        try
        {
            CancelSceneSlide();
            var exitFrame=PlayerExitFrame();
            var closeClock=System.Diagnostics.Stopwatch.StartNew();StartupTrace.Mark("player-close-start");
            seekHoldTimer?.Stop();var heldSpeed=seekGesture.Cancel();
            var retainItem=selected;var retainOptions=DetailReturnPlaybackOptions(retainItem);
            var pause=Task.Run(async()=>{if(heldSpeed is {} speed)await player.SetSpeedAsync(speed);await Engine.SetAsync("pause","yes");});
            if(!switchingPlayerGpu)UpdateTraktPlayback(player.Snapshot,true);
            resizeEnhancementCancellation?.Cancel();resizeEnhancementCancellation?.Dispose();resizeEnhancementCancellation=null;
            rememberedSubtitle=null;playerIdleTimer?.Stop();var fpsCleanup=StopDisplayFpsAsync();
            var progress=SaveProgressAsync();
            if(selected is {} current&&player.Snapshot.State is not (PlaybackState.Closed or PlaybackState.Ready or PlaybackState.Failed))
            {InvalidateNavigationPages();selected=WithProgress(current,player.Snapshot);items=items.Select(x=>x.Id==current.Id?selected:x).ToArray();}
            ReleaseSeekPreview();
            if(videoSurface!=null)videoSurface.LayoutUpdated-=OnVideoLayoutUpdated;
            ReleasePlayerGlass();
            // Restore the cached detail and cover it with the exit frame before
            // hiding native video, avoiding a blank shell during presenter resize.
            pageHost.Visibility=Visibility.Visible;
            if(selected!=null&&!RestoreDetail(selected))DrawDetail(selected);
            shell.Children.Insert(shell.Children.IndexOf(pageHost)+1,exitFrame);
            if(smoothPopup!=null){smoothPopup.IsOpen=false;smoothPopup.Child=null;shell.Children.Remove(smoothPopup);smoothPopup=null;}
            if(HdrSceneRequested)SetHdrSceneVideo(0);
            videoHost?.Dispose();var retiringHost=smoothHost;smoothHost=null;retiringHost?.Show(false);
            videoHost=null;videoPanel=null;videoSurface=null;shell.Children.Remove(playerOverlay);playerOverlay=null;
            if(!retiringStage.IsLoaded)unloaded.TrySetResult();
            CancelSubtitleSearch();ReleasePlayerGlass();playerZoom=null;
            playerActionsGlass=null;playerChrome=null;playerMenu=playerDevicePanel=null;refreshPlayerAudioDevices=null;playerDevicesButton=null;playerAdvanced=null;playerSettingsHost=null;playerSettingsTabs=null;advancedPlaybackSession=null;playerDialog=false;timeline=null;playerWindowButtons=null;playerMaximizeIcon=null;playerTitles=null;
            // A child retained by the window retains its detached parent tree,
            // including every glass effect and native XAML resource in it.
            playerTop=playerBottom=null;playerVolumeGlass=null;playerVolume=null;
            playerMute=playerKeyboardAnchor=null;playerLeading=playerViewing=playerTransport=null;
            remainingLabel=volumeLabel=timeLabel=null;pauseButton=null;
            var returningPresenter=libraryPresenter;libraryPresenter=null;
            SlideScene(pageHost,exitFrame,false,()=>shell.Children.Remove(exitFrame));
            StartupTrace.RecordDuration("player-close-ui-return",closeClock.Elapsed.TotalMilliseconds);
            // Pause without rebuilding VFG filters, then let composition finish
            // before destroying CUDA/D3D11 resources on the shared GPU. The
            // hidden HWND remains alive until its renderer has stopped.
            playerCleanup=CleanupClosedPlayerAsync(retiringHost,fpsCleanup,progress,RestoreLibraryWindowAsync(sceneSlide,returningPresenter),pause,retainItem,retainOptions);
            await playerCleanup;
            // Native popup/automation retirement can finish after decoder
            // teardown. Do not reuse its host or collect its projected tree
            // until Unloaded and the UI queue's deferred releases have run.
            await unloaded.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var drained=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if(DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>drained.TrySetResult()))await drained.Task;
            StartupTrace.Mark("player-ui-retired");
        }
        catch(Exception ex){ShowError(ex);}finally{retiringStage.Unloaded-=StageUnloaded;GC.KeepAlive(retiringStage);closingPlayer=false;refreshVisibleCastPortraits?.Invoke();}
        if(!openingPlayer&&!shutdownRunning&&preparedVideoHost==null&&mediaPreparationId==null)
        {
            playerPreparation=PrepareNativePlayerAsync();
            if(selected is {} current)QueueMediaPreparation(current);
        }
    }
    private async Task RestoreLibraryWindowAsync(Task transition,AppWindowPresenter? presenter)
    {
        // Presenter restoration can synchronously wait for DWM. Let the
        // full-screen reverse slide finish before resizing its moving canvas.
        await transition;if(shutdownRunning)return;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        if(presenter!=null)AppWindow.SetPresenter(presenter);else AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        SyncWindowChrome();StartupTrace.RecordDuration("player-window-restored",clock.Elapsed.TotalMilliseconds);
        if(StartupTrace.Enabled)
        {
            var scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96d;
            StartupTrace.Mark("library-window-size-restored",new{width=AppWindow.Size.Width/scale,height=AppWindow.Size.Height/scale,scale});
        }
    }
    private async Task CleanupClosedPlayerAsync(NativeVideoHost? retiringHost,Task fpsCleanup,Task progress,Task transition,Task pause,MediaItem? retainItem,PlaybackOptions? retainOptions)
    {
        var retained=false;
        try
        {
            await transition;
            try{await pause;}catch(Exception ex) when(ex is InvalidOperationException or ObjectDisposedException){StartupTrace.Mark("player-close-pause-failed");}
            await FinishPlayerPreparationAsync();
            if(retainItem!=null&&retainOptions!=null&&(retiringHost!=null||retainOptions.Composition&&HdrSceneRequested)&&
                selected?.Id==retainItem.Id&&!shutdownRunning&&
                ConnectedPlaybackAdapter(true)?.Luid==retainOptions.GpuLuid&&IsDisplayHdrEnabled()==retainOptions.DisplayHdrEnabled&&
                await Engine.RetainPausedLocalMediaAsync(ResolvePlayback(retainItem),retainOptions) is {} snapshot&&selected?.Id==retainItem.Id)
            {
                retained=true;preparedVideoHost=retiringHost;
                mediaPreparationId=retainItem.Id;mediaPreparationHdr=retainOptions.DisplayHdrEnabled;mediaPreparationDisplay=displayInfoDevice;
                if(retainOptions.Composition)_=ExpireDetailResumeAsync(retainItem.Id);
                selected=WithProgress(selected,snapshot);items=items.Select(x=>x.Id==selected.Id?selected:x).ToArray();
                if(cachedDetailId==selected.Id)refreshCachedDetail?.Invoke(selected);
                if(!StartupTrace.LocalQa)await PersistProgressAsync(selected,snapshot);
                StartupTrace.Mark("player-media-retained",new{position=snapshot.Position.TotalSeconds,adapter=Engine.GpuAdapter});
            }
            else await player.CloseAsync();
        }
        finally{if(!retained){retiringHost?.Dispose();preparedVideoHost?.Dispose();preparedVideoHost=null;}ReleaseSourcePlayback();}
        await Task.WhenAll(fpsCleanup,progress);
        StartupTrace.Mark("player-close-cleanup-complete");
    }
    private void EnterPlayerFullscreen(){EnterFullscreen();LayoutPlayerChrome();ResizeVideo();}
    private async void OnKeyDown(object sender,KeyRoutedEventArgs e)
    {
        // The native-video Popup and shell can both be on the key route.
        // A key handled by one must never toggle transport for a second time.
        if(e.Handled)return;
        if(shutdownRunning){e.Handled=true;return;}
        // Cancellation must work before a playback stage exists, including
        // HTTP authentication/source negotiation and an unfinished preload.
        if(openingPlayer&&e.Key==VirtualKey.Escape)
        {
            e.Handled=true;playbackOpenCancellation?.Cancel();
            if(playerOverlay!=null&&ReferenceEquals(openingPlayerOverlay,playerOverlay))await ClosePlayerAsync();
            return;
        }
        if(e.Key==VirtualKey.Enter&&ModifierDown(VirtualKey.Menu)){e.Handled=true;if(!e.KeyStatus.WasKeyDown&&!playerDialog&&!openingPlayer)ToggleFullscreen();return;}
        if(e.Key==VirtualKey.Escape&&overlay!=null){e.Handled=true;CloseOverlay();return;}
        if(e.Key==VirtualKey.F11){e.Handled=true;if(!e.KeyStatus.WasKeyDown)ToggleFullscreen();return;}
        if(ModifierDown(VirtualKey.Menu))return;
        if(playerOverlay==null)
        {
            if(e.Key==VirtualKey.Escape&&AppWindow.Presenter.Kind==AppWindowPresenterKind.FullScreen){e.Handled=true;ToggleFullscreen();}
            else if(e.Key==VirtualKey.Escape&&AppWindow.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Maximized}){e.Handled=true;RestoreMaximizedWindow();}
            else if(e.Key==VirtualKey.Escape&&selected!=null){e.Handled=true;GoBack();}
            return;
        }
        if(e.Key==VirtualKey.Escape&&dismissPlayerNotice!=null){dismissPlayerNotice();e.Handled=true;return;}
        if(e.Key==VirtualKey.Escape&&playbackInfo!=null){ClosePlaybackInfo();e.Handled=true;return;}
        if(e.Key==VirtualKey.Escape&&playerMenu!=null){BackPlayerMenu();e.Handled=true;return;}
        if(e.Key==VirtualKey.Escape&&playerAdvanced!=null){if(playerAdvancedBack is {} back)back();else ClosePlayerAdvanced();e.Handled=true;return;}
        if(playerDevicePanel!=null&&ReferenceEquals(playerMenu,playerDevicePanel))return;
        if(QuickMenuOwnsKeyboard(e))return;
        if(playerDialog)return;
        if(openingPlayer)return;
        var focused=FocusManager.GetFocusedElement(shell.XamlRoot);
        if(EditingTextValue(focused))return;
        var control=ModifierDown(VirtualKey.Control);var shift=ModifierDown(VirtualKey.Shift);
        if(e.Key==VirtualKey.Tab&&!control&&!shift&&!ModifierDown(VirtualKey.Menu)){e.Handled=true;if(!e.KeyStatus.WasKeyDown)await ShowPlaybackInfoAsync();return;}
        if(control&&e.Key is not (VirtualKey.Left or VirtualKey.Right))return;
        if(e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down && EditingPlayerValue(focused)&&focused is not PlayerSeekBar)return;
        if(e.KeyStatus.WasKeyDown&&e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down))return;
        if(e.Key!=VirtualKey.Escape)TouchPlayer();
        if(e.Key==VirtualKey.Escape){e.Handled=true;await ClosePlayerAsync();}
        else if(e.Key is VirtualKey.Space or VirtualKey.K){e.Handled=true;await ControlAsync(TogglePauseAsync);}
        else if(e.Key is VirtualKey.Left or VirtualKey.Right){e.Handled=true;if(control||shift)await ControlAsync(()=>Engine.SeekRelativeAsync((e.Key==VirtualKey.Right?1:-1)*(control?30:1),!control));else BeginSeekKey(e.Key==VirtualKey.Right);}
        else if(e.Key is VirtualKey.Up or VirtualKey.Down){e.Handled=true;await ChangeKeyboardVolumeAsync(e.Key==VirtualKey.Up);}
        else if(e.Key==VirtualKey.F){e.Handled=true;ToggleFullscreen();}
        else if(e.Key==VirtualKey.M){e.Handled=true;await ControlAsync(TogglePlayerMuteAsync);}
        else if(e.Key==VirtualKey.Home){e.Handled=true;await ControlAsync(()=>player.SeekAsync(TimeSpan.Zero));}
        else if(e.Key==VirtualKey.End){e.Handled=true;await ControlAsync(()=>player.SeekAsync(TimeSpan.FromSeconds(Math.Max(0,player.Snapshot.Duration.TotalSeconds-1))));}
        else if(e.Key is VirtualKey.PageUp or VirtualKey.PageDown){e.Handled=true;await ControlAsync(()=>Engine.ChapterAsync(e.Key==VirtualKey.PageDown));}
        else if((int)e.Key is 188 or 190){e.Handled=true;await ControlAsync(()=>Engine.FrameStepAsync((int)e.Key==188));}
        else if((int)e.Key is 219 or 221){e.Handled=true;await ControlAsync(()=>ChangeSpeedAsync((int)e.Key==219?-.25:.25));}
        else if(e.Key==VirtualKey.Back){e.Handled=true;await ControlAsync(()=>shift?Engine.UndoSeekAsync():ChangeSpeedAsync(0,true));}
        else if(e.Key==VirtualKey.A){e.Handled=true;await ControlAsync(CycleAudioAsync);}
        else if(e.Key==VirtualKey.S){e.Handled=true;await ControlAsync(ToggleSubtitleAsync);}
        else if(e.Key==VirtualKey.Z){e.Handled=true;await CyclePlayerZoomAsync();}
    }
}
