using Microsoft.UI.Windowing;
namespace Luma.App;
public sealed partial class MainWindow
{
    private bool shutdownRunning,allowWindowClose;
    // Window.Close does not raise AppWindow.Closing. Keep programmatic and
    // caption-button closes on the same resource-draining path.
    public new void Close()=>_ = ShutdownAsync();
    private void OnAppWindowClosing(AppWindow sender,AppWindowClosingEventArgs args)
    {
        if(allowWindowClose)return;args.Cancel=true;_ =ShutdownAsync();
    }
    private async Task ShutdownAsync()
    {
        if(shutdownRunning)return;
        TraceThread("begin");
        var hideStarted=System.Diagnostics.Stopwatch.StartNew();
        shutdownRunning=true;var glassDrain=GlassRenderWork.StopAsync();StopAnimationEnvironment();CancelSceneSlide();playerIdleTimer?.Stop();dismissPlayerNotice?.Invoke();var fpsCleanup=StopDisplayFpsAsync();playerWindowRevision++;playbackOpenCancellation?.Cancel();shell.IsHitTestVisible=false;
        displayHdrUpdateTimer?.Stop();var hdrSceneDrain=StopHdrSceneAsync();ReleaseDisplayColor();
        // Accepted close hides the window immediately; saving progress and
        // releasing native resources can finish without a frozen visible shell.
        AppWindow.Hide();
        StartupTrace.RecordDuration("application-close-hidden",hideStarted.Elapsed.TotalMilliseconds);
        if(videoSurface!=null)videoSurface.LayoutUpdated-=OnVideoLayoutUpdated;
        try
        {
            CancelScan();await Step("seek",CancelSeekKeyAsync);await Step("fps",()=>fpsCleanup);await Step("player-return",async()=>{if(playerCloseRequest is {} close)await close;await playerCleanup;});
            await Step("enhancement-cancel",()=>{resizeEnhancementCancellation?.Cancel();resizeEnhancementCancellation?.Dispose();return Task.CompletedTask;});
            await Step("scrobble",FlushTraktPlaybackAsync);await Step("progress",SaveProgressAsync);lifetime.Cancel();
            await Step("share",()=>{ReleaseShareManager();return Task.CompletedTask;});
            await Step("preferences",preferenceWriter.FlushAsync);
            await Step("display-probe",()=>displayHardwareProbe.WaitAsync(TimeSpan.FromSeconds(2)));
            await Step("hdr-scene",()=>hdrSceneDrain);
            await Step("glass-render",()=>glassDrain);
            await Step("ui",()=>
            {
                TraceThread("ui");GlassRimBrush.ReleaseAll();
                finishPlayerPageTransition?.Invoke();CancelSubtitleSearch();ReleaseSeekPreview();ReleasePlayerGlass();InvalidateNavigationPages();
                UiTheme.GlassHostCreated-=RegisterLibraryGlass;libraryGlass?.Dispose();libraryGlass=null;
                detailGlass?.Dispose();detailGlass=null;
                if(smoothPopup!=null){smoothPopup.IsOpen=false;smoothPopup.Child=null;shell.Children.Remove(smoothPopup);smoothPopup=null;}
                cachedSmoothPopup=null;
                if(hdrSceneRequested)
                {
                    // Retire the HDR migration's XAML-root references while
                    // the owning dispatcher and compositor are still alive.
                    // A late XamlRoot final release on the CLR finalizer can
                    // otherwise close the interop compositor off its thread.
                    FinishPlayerOriginMotions();invokedMotionOrigin=null;popupMotionOrigins.Clear();pageOriginStates.Clear();
                    HdrCompositionState.ReleaseAll();
                    hdrSceneRoot=null;hdrSceneHover=null;Content=null;
                }
                // Window.Close owns XAML/UIA tree teardown. Clearing Content
                // first retires providers while their window is still alive.
                return Task.CompletedTask;
            });
            await Step("ui-unloaded",async()=>
            {
                var unloaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if(DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>unloaded.TrySetResult()))await unloaded.Task;
            });
            await Step("preview-decoders",DrainThumbnailWorkAsync);
            await Step("preparation",async()=>{CancelMediaPreparation();await FinishPlayerPreparationAsync();});
            // A failed XAML release must not skip decoder, model or device
            // shutdown. Native teardown runs before the HWNDs are released.
            await Step("local-video-artwork",()=>Luma.Infrastructure.LocalVideoArtworkCache.Shared.DisposeAsync().AsTask());
            await Step("playback-core",()=>player.DisposeAsync().AsTask());
            await Step("native-hosts",()=>
            {
                videoHost?.Dispose();videoHost=null;ReleaseSourcePlayback();
                preparedVideoHost?.Dispose();preparedVideoHost=null;
                smoothHost?.Dispose();smoothHost=null;
                return Task.CompletedTask;
            });
            await Step("nfs",()=>nfsGateway.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
            await Step("source-session",()=>sourceStopTask.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException or OperationCanceledException){}
        finally
        {
            TraceThread("finish");
            lifetime.Cancel();subtitleApi.Dispose();subtitleFiles.Dispose();traktPlaybackHttp.Dispose();allowWindowClose=true;
            StartupTrace.Mark("application-cleanup-complete");
            // Deferred unload callbacks were drained while the XAML window
            // was still alive; now let the framework close it normally.
            base.Close();
        }
        void TraceThread(string stage)=>StartupTrace.Mark("shutdown-thread",new{stage,ui=DispatcherQueue.HasThreadAccess,thread=Environment.CurrentManagedThreadId,context=SynchronizationContext.Current?.GetType().Name});
        static async Task Step(string name,Func<Task> action)
        {
            try{await action();}
            catch(Exception ex) when(ex is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException or OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception)
            {StartupTrace.Mark("application-cleanup-step-failed",new{step=name,error=ex.GetType().Name,hresult=ex.HResult,detail=ex.ToString()});}
        }
    }
}
