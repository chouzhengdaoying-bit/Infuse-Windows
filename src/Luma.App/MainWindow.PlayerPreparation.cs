using Luma.Core;
using Luma.Infrastructure;

namespace Luma.App;

public sealed partial class MainWindow
{
    private Task? playerPreparation;
    private NativeVideoHost? preparedVideoHost;
    private CancellationTokenSource? mediaPreparationCancellation;
    private CancellationTokenSource? detailResumeExpiry;
    private string? mediaPreparationId;
    private string mediaPreparationDisplay="";
    private string? mediaPreparationLuid;
    private bool mediaPreparationHdr;
    private DisplayAdapter? connectedPlaybackAdapter;
    private IReadOnlyList<DisplayAdapter> physicalDisplays=[];
    private static DisplayAdapter? MatchOutput(IReadOnlyList<DisplayAdapter> displays,string device)=>
        displays.FirstOrDefault(x=>string.Equals(x.Display,device,StringComparison.OrdinalIgnoreCase));
    private string connectedPlaybackDisplay="";
    private DateTimeOffset connectedPlaybackRead;
    private long connectedPlaybackRevision;
    private Task displayHardwareProbe=Task.CompletedTask;
    private DateTimeOffset hardwareProbeAt;
    private DisplayAdapter? ConnectedPlaybackAdapter(bool refresh=false)
    {
        var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);var display=AnimationHardwareState.DisplayDevice(hwnd);
        // A cached answer for another monitor is never usable, even for a
        // single frame. Only periodic checks of the same output run lazily.
        if(refresh||display!=connectedPlaybackDisplay)
        {
            connectedPlaybackRevision++;
            physicalDisplays=WindowsDisplayAdapter.FindAll();
            connectedPlaybackAdapter=MatchOutput(physicalDisplays,display);connectedPlaybackDisplay=display;connectedPlaybackRead=DateTimeOffset.UtcNow;
            StartupTrace.Mark("playback-display-adapter",new{display,adapter=connectedPlaybackAdapter?.Name,luid=connectedPlaybackAdapter?.Luid,vendor=connectedPlaybackAdapter?.Vendor});
        }
        else if(DateTimeOffset.UtcNow-connectedPlaybackRead>TimeSpan.FromSeconds(5))QueueDisplayHardwareProbe();
        return connectedPlaybackAdapter;
    }
    private void QueueDisplayHardwareProbe()
    {
        if(shutdownRunning||!displayHardwareProbe.IsCompleted)return;
        var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);var display=AnimationHardwareState.DisplayDevice(hwnd);
        if(display==connectedPlaybackDisplay&&DateTimeOffset.UtcNow-hardwareProbeAt<TimeSpan.FromSeconds(5))return;
        var revision=connectedPlaybackRevision;hardwareProbeAt=DateTimeOffset.UtcNow;
        displayHardwareProbe=Probe();
        async Task Probe()
        {
            try
            {
                var clock=System.Diagnostics.Stopwatch.StartNew();var uiThread=Environment.CurrentManagedThreadId;
                var result=await Task.Run(()=>(Displays:WindowsDisplayAdapter.FindAll(),Rate:AnimationHardwareState.RefreshRate(hwnd),Thread:Environment.CurrentManagedThreadId));
                if(shutdownRunning||revision!=connectedPlaybackRevision||display!=AnimationHardwareState.DisplayDevice(hwnd))return;
                var adapter=MatchOutput(result.Displays,display);
                if(result.Displays.Count==0&&connectedPlaybackAdapter?.Display==display)return;
                physicalDisplays=result.Displays;
                connectedPlaybackAdapter=adapter;connectedPlaybackDisplay=display;connectedPlaybackRead=DateTimeOffset.UtcNow;animationRefreshRate=result.Rate;
                StartupTrace.Mark("display-hardware-probed",new{display,adapter=adapter?.Name,worker=result.Thread!=uiThread,milliseconds=clock.Elapsed.TotalMilliseconds});
                DispatcherQueue.TryEnqueue(RefreshAnimationEnvironment);
            }
            catch(Exception ex)when(ex is System.Runtime.InteropServices.COMException or InvalidOperationException or System.ComponentModel.Win32Exception){StartupTrace.Mark("display-hardware-probe-failed",new{error=ex.GetType().Name});}
        }
    }
    private FrameInterpolationDecision PlaybackInterpolation(double fps,string? choice=null)
    {
        var output=ConnectedPlaybackAdapter(true);
        var connected=output?.Name;
        if(MotionInterpolationPolicy.IsAmd(connected))choice=preferences.GetChoice("AMD 插帧","自动") switch{"开启"=>"AMD 插帧","关闭"=>"关闭",_=>"自动"};
        // A dock can be attached after launch. Use this path's live DXGI
        // vendor and LUID, never a WMI inventory from a previous topology.
        return FrameInterpolationSelection.ResolveForOutput(choice??FrameInterpolationChoice,fps,output?.Adapter,output?.Luid);
    }
    private string? PlaybackAdapter(FrameInterpolationDecision interpolation)=>interpolation.Adapter;
    private bool UseNvidiaSdk(FrameInterpolationDecision interpolation)=>PlaybackAdapter(interpolation)?.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)==true;
    private bool UseNvidiaNative(FrameInterpolationDecision interpolation)=>PlaybackAdapter(interpolation)?.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)==true&&!HdrSceneRequested;
    private bool UseDolbyRenderer(MediaItem item)=>item.Technical?.Hdr.Contains("Dolby Vision",StringComparison.OrdinalIgnoreCase)==true;
    private VideoPresentationOptions? QaPlaybackPresentation()=>StartupTrace.LocalQa&&int.TryParse(Environment.GetEnvironmentVariable("WINFUSE_QA_QUEUE_DEPTH"),out var depth)&&depth is >=1 and <=4?new("audio",depth):null;

    private PlaybackOptions PlaybackSettings(MediaItem item,FrameInterpolationDecision interpolation,double start,double volume,double speed,int width,int height)=>new(
        RenderBackend.D3D11,StartSeconds:start,
        AudioLanguage:PlaybackLanguages.Resolve(preferences.GetChoice("音频语言","自动"),item.OriginalLanguage),SubtitleLanguage:PlaybackLanguages.Resolve(preferences.GetChoice("字幕语言","自动"),item.OriginalLanguage),Subtitles:preferences.GetChoice("字幕","开启")!="关闭",
        Passthrough:preferences.GetToggle("HDMI 音频直通",false),Stereo:preferences.GetChoice("降混声道","原始")=="立体声",Volume:volume,Speed:speed,CacheMegabytes:preferences.GetChoice("网络缓存","128 MB")=="512 MB"?512:128,HttpHeaders:PlaybackHeaders(item),GpuAdapter:PlaybackAdapter(interpolation),GpuLuid:interpolation.GpuLuid,Composition:!UseNvidiaNative(interpolation),
        HdrOutput:OutputColorSpace(),Presentation:QaPlaybackPresentation(),AudioExclusive:preferences.GetToggle("WASAPI 独占模式",false),AudioNormalize:preferences.GetChoice("声音增强","禁用")=="增强",
        SuperResolutionMode:VideoEnhancementPolicy.Mode(preferences.GetChoice("RTX Video Super Resolution","自动")),RtxHdrMode:VideoEnhancementPolicy.Mode(preferences.GetChoice("RTX Video HDR","自动")),
        OutputWidth:width,OutputHeight:height,MotionInterpolationMode:interpolation.AmdMode,UseGpuNext:UseDolbyRenderer(item)||MotionInterpolationPolicy.IsAmd(PlaybackAdapter(interpolation)),DisplayHdrEnabled:IsDisplayHdrEnabled(),NvidiaVfg:interpolation.NvidiaVfg,FrameMultiplier:VfgMultiplier,VfgQuality:VfgQuality,NvidiaSdk:UseNvidiaSdk(interpolation),
        AmdSuperResolutionMode:MotionInterpolationPolicy.IsAmd(PlaybackAdapter(interpolation))?VideoEnhancementPolicy.Mode(preferences.GetChoice("AMD VideoSR","自动")):null,
        AmdHdrMode:MotionInterpolationPolicy.IsAmd(PlaybackAdapter(interpolation))?VideoEnhancementPolicy.Mode(preferences.GetChoice("AMD HDR 映射","自动")):null,
        DisplayPeakNits:displayColor.HdrEnabled?displayColor.PeakNits:null,AudioDevice:StartupTrace.LocalQa&&Environment.GetEnvironmentVariable("WINFUSE_QA_RESOURCE_AUDIO_DEVICE") is {Length:>0} qaDevice?qaDevice:preferences.GetChoice("音频输出设备","auto"));

    private async Task PrepareNativePlayerAsync()
    {
        if(shutdownRunning||openingPlayer||closingPlayer||playerOverlay!=null||preparedVideoHost!=null)return;
        var interpolation=PlaybackInterpolation(24);
        // Most automatic movie selections use this same core. OpenAsync checks
        // every renderer option before reusing it for the actual source.
        var prepareCore=UseNvidiaNative(interpolation);
        try
        {
            await Task.Run(()=>{if(interpolation.NvidiaVfg)MpvPlayerController.PrepareVfgRuntime(Environment.ProcessPath!);else MpvPlayerController.PreparePlaybackRuntime();},lifetime.Token);
            if(!prepareCore||shutdownRunning||openingPlayer||playerOverlay!=null||interpolation.GpuLuid!=ConnectedPlaybackAdapter()?.Luid)return;
            lifetime.Token.ThrowIfCancellationRequested();
            preparedVideoHost=new(WinRT.Interop.WindowNative.GetWindowHandle(this),ownedPopup:true);
            var nativeSize=NativePlaybackSize();
            preparedVideoHost.Resize(0,0,nativeSize.Width,nativeSize.Height);
            Engine.AttachWindow(preparedVideoHost.Handle);
            await Engine.PrepareAsync(PlaybackSettings(new MediaItem{Id="",Title="",Path=""},interpolation,0,0,1,0,0),lifetime.Token);
            StartupTrace.Mark("player-core-prepared");
        }
        catch(Exception ex) when(ex is OperationCanceledException or IOException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException or DllNotFoundException or System.ComponentModel.Win32Exception)
        {
            await Engine.CloseAsync();preparedVideoHost?.Dispose();preparedVideoHost=null;
            StartupTrace.Mark("player-preparation-skipped");
        }
    }

    private async Task FinishPlayerPreparationAsync(CancellationToken ct=default)
    {
        var pending=playerPreparation;
        if(pending==null)return;
        await pending.WaitAsync(ct);
        if(ReferenceEquals(playerPreparation,pending))playerPreparation=null;
    }

    private PlaybackOptions? DetailReturnPlaybackOptions(MediaItem? item)
    {
        if(item==null||openingPlayer||switchingPlayerGpu||shutdownRunning||!Path.IsPathFullyQualified(item.Path)||item.Path.StartsWith(@"\\"))return null;
        var source=sources.FirstOrDefault(x=>x.Id==item.SourceId);
        if(source?.Kind is SourceKind.Plex or SourceKind.Emby or SourceKind.Jellyfin or SourceKind.Cloud or SourceKind.Nfs)return null;
        var interpolation=PlaybackInterpolation(item.Technical?.FrameRate??0);
        if(!UseNvidiaSdk(interpolation)||(!UseNvidiaNative(interpolation)&&!HdrSceneRequested))return null;
        var value=preferences.GetChoice("播放速度","正常");
        var speed=double.TryParse(value.TrimEnd('×'),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var parsed)?parsed:1;
        return PlaybackSettings(item,interpolation with{AmdMode=VideoEnhancementMode.Disabled},item.PositionSeconds,0,speed,0,0);
    }

    private void QueueMediaPreparation(MediaItem item,bool refreshDisplay=false)
    {
        if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".animation-qa")))return;
        if(openingPlayer||closingPlayer||shutdownRunning||item.IsDemo||!refreshDisplay&&mediaPreparationId==item.Id)return;
        var previous=playerPreparation;
        CancelMediaPreparation();
        var source=sources.FirstOrDefault(x=>x.Id==item.SourceId);
        // Direct file/range sources can be read silently. Server/cloud sessions
        // negotiate a playback session only when the user presses Play.
        if(item.Path.StartsWith(@"\\")||source?.Kind is SourceKind.Plex or SourceKind.Emby or SourceKind.Jellyfin or SourceKind.Cloud or SourceKind.Nfs)
        {playerPreparation=ReleasePreparedMediaAsync(previous);return;}
        mediaPreparationId=item.Id;
        mediaPreparationHdr=IsDisplayHdrEnabled();mediaPreparationDisplay=displayInfoDevice;mediaPreparationLuid=ConnectedPlaybackAdapter()?.Luid;
        var cancel=mediaPreparationCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        playerPreparation=PrepareSelectedMediaAsync(item,previous,cancel.Token);
    }
    private void CancelMediaPreparation()
    {
        CancelDetailResumeExpiry();
        mediaPreparationId=null;mediaPreparationCancellation?.Cancel();mediaPreparationCancellation?.Dispose();mediaPreparationCancellation=null;
    }
    private void CancelDetailResumeExpiry()
    {
        var current=detailResumeExpiry;
        detailResumeExpiry=null;
        current?.Cancel();
    }
    // The compositor detaches the movie visual on close. Keep only the
    // matching paused decoder briefly, and serialize its eventual retirement
    // with a new open, a page change, device migration or shutdown.
    private async Task ExpireDetailResumeAsync(string id)
    {
        CancelDetailResumeExpiry();
        using var pending=detailResumeExpiry=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5),pending.Token);
            if(detailResumeExpiry!=pending || mediaPreparationId!=id || openingPlayer ||
               playerOverlay!=null || shutdownRunning)return;
            detailResumeExpiry=null;
            mediaPreparationId=null;
            playerPreparation=ReleasePreparedMediaAsync(playerPreparation);
            await playerPreparation;
            StartupTrace.Mark("player-retained-media-expired");
        }
        catch(OperationCanceledException)when(pending.IsCancellationRequested){}
        catch(Exception ex){StartupTrace.Mark("player-retained-media-release-failed",new{error=ex.GetType().Name});}
        finally{if(detailResumeExpiry==pending)detailResumeExpiry=null;}
    }
    private async Task ReleasePreparedMediaAsync(Task? pending)
    {if(pending!=null)await pending;await Engine.CloseAsync();preparedVideoHost?.Dispose();preparedVideoHost=null;}
    private async Task PrepareSelectedMediaAsync(MediaItem item,Task? previous,CancellationToken ct)
    {
        try
        {
            if(previous!=null)await previous;
            await Task.Delay(100,ct);
            // CUDA model initialization competes with the compositor on the
            // same GPU. Prepare it after the detail slide, not midway through.
            if(!sceneSlide.IsCompleted)await sceneSlide.WaitAsync(ct);
            if(openingPlayer||playerOverlay!=null||selected?.Id!=item.Id)return;
            // UNC availability checks can block on a disconnected server.
            // Never probe them from a pointer/navigation handler.
            if(!await Task.Run(()=>Path.IsPathFullyQualified(item.Path)?File.Exists(item.Path)||BluRayMedia.Root(item.Path)!=null:Uri.TryCreate(item.Path,UriKind.Absolute,out _),ct).WaitAsync(ct))
            {await Engine.CloseAsync();preparedVideoHost?.Dispose();preparedVideoHost=null;return;}
            ct.ThrowIfCancellationRequested();
            var interpolation=PlaybackInterpolation(item.Technical?.FrameRate??0);
            if(!UseNvidiaNative(interpolation))
            {await Engine.CloseAsync();preparedVideoHost?.Dispose();preparedVideoHost=null;return;}
            await Task.Run(()=>{if(interpolation.NvidiaVfg)MpvPlayerController.PrepareVfgRuntime(Environment.ProcessPath!);else MpvPlayerController.PreparePlaybackRuntime();},ct);
            ct.ThrowIfCancellationRequested();if(openingPlayer||playerOverlay!=null||selected?.Id!=item.Id||interpolation.GpuLuid!=ConnectedPlaybackAdapter()?.Luid)return;
            preparedVideoHost??=new(WinRT.Interop.WindowNative.GetWindowHandle(this),ownedPopup:true);
            var area=Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).OuterBounds;
            preparedVideoHost.Resize(0,0,area.Width,area.Height);
            Engine.AttachWindow(preparedVideoHost.Handle);
            var start=preferences.GetChoice("继续播放","开启")=="开启"&&!item.Watched?item.PositionSeconds:0;
            var speedValue=preferences.GetChoice("播放速度","正常");
            var speed=double.TryParse(speedValue.TrimEnd('×'),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var parsed)?parsed:1;
            await Engine.PreloadAsync(ResolvePlayback(item),PlaybackSettings(item,interpolation,start,0,speed,area.Width,area.Height),ct);
            ct.ThrowIfCancellationRequested();StartupTrace.Mark("player-media-prepared");
        }
        catch(Exception ex) when(ex is OperationCanceledException or IOException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException or DllNotFoundException or System.ComponentModel.Win32Exception or TimeoutException or HttpRequestException)
        {
            await Engine.CloseAsync();preparedVideoHost?.Dispose();preparedVideoHost=null;
            StartupTrace.Mark("player-media-preparation-skipped");
        }
    }
}
