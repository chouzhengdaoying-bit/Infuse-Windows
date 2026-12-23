using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Composition;
using System.Numerics;

namespace Luma.App;

public sealed partial class MainWindow
{
    private Border? playbackInfo;
    private TextBlock? playbackInfoText;
    private CancellationTokenSource? displayFpsCancellation;
    private Task? displayFpsTask;
    private string? displayFpsTaskKey,measuredDisplayKey;
    private DateTimeOffset lastPlaybackInfoUpdate;
    private string? playbackInfoDetails;
    private string? playbackInfoStateKey;
    private bool displayProbeUnavailable;
    private DateTimeOffset displayProbeRetryAfter;
    private bool playbackInfoReadBusy;
    private static string DiagnosticDimension(int value)=>value>0?value.ToString(System.Globalization.CultureInfo.InvariantCulture):"—";
    private static string DiagnosticFrameRate(double value)=>value>0?value.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture):"—";

    private string DisplayMeasurementKey()=>string.Join('|',selected?.Id,Engine.GpuAdapter,
        Engine.MotionInterpolationStatus,player.Snapshot.Speed,displayInfoDevice,animationRefreshRate,
        preferences.GetChoice("插帧质量","低"),preferences.GetChoice("插帧倍数","2×"),
        Engine.Enhancements,Engine.DriverSuperResolutionAccepted,Engine.DriverHdrAccepted,
        preferences.GetChoice("缩放模式","适应"),preferences.GetChoice("宽高比","自动"),
        AppWindow.Presenter.Kind,Math.Round(shell.ActualWidth),Math.Round(shell.ActualHeight));

    private bool DisplayFpsVisible=>playbackInfoText!=null;
    private double? CachedDisplayFps()=>measuredDisplayKey==DisplayMeasurementKey()&&DateTimeOffset.UtcNow-measuredDisplayAt<TimeSpan.FromSeconds(3)?measuredDisplayFps:null;

    private void RequestDisplayFps()
    {
        if(DateTimeOffset.UtcNow<displayProbeRetryAfter)return;
        if(Engine.ObservedDiagnostics.SourceFps<=0&&Engine.ObservedFilterFrameRate<=0)return;
        var key=DisplayMeasurementKey();
        if(displayFpsTask is {IsCompleted:false}&&displayFpsTaskKey==key)return;
        var preceding=displayFpsTask;
        displayFpsCancellation?.Cancel();displayFpsCancellation?.Dispose();
        displayFpsCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        displayFpsTaskKey=key;displayProbeUnavailable=false;
        measuredDisplayKey=null;measuredDisplayFps=null;
        // estimated-vf-fps may still describe the old graph during an in-place
        // filter switch. Use the requested rate only as a rejection ceiling;
        // the displayed result always comes from real presentation intervals.
        var requested=Engine.ObservedDiagnostics.SourceFps*(Engine.NvidiaVfgRequested?VfgMultiplier:Engine.MotionInterpolationActive?2:1);
        var stage=playerOverlay;var maximum=Math.Max(requested,Engine.ObservedFilterFrameRate)*player.Snapshot.Speed;var token=displayFpsCancellation.Token;
        displayFpsTask=Task.Run(()=>WatchDisplayFpsAsync(key,stage,maximum,token,preceding));
    }
    private async Task WatchDisplayFpsAsync(string key,Grid? stage,double maximum,CancellationToken ct,Task? preceding)
    {
        try
        {
            if(preceding!=null)await preceding.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();StartupTrace.Mark("display-fps-stream-start");
            await DisplayFrameRateProbe.WatchAsync(Path.Combine(AppContext.BaseDirectory,"NativeTools","PresentMon","PresentMon.exe"),Environment.ProcessId,maximum,reading=>
                DispatcherQueue.TryEnqueue(()=>
                {
                    if(ct.IsCancellationRequested||!DisplayFpsVisible||!ReferenceEquals(stage,playerOverlay)||DisplayMeasurementKey()!=key)return;
                    if(player.Snapshot.State==PlaybackState.Playing&&!Engine.IsSeekingObserved&&reading.FramesPerSecond is {} fps)
                    {measuredDisplayFps=fps;measuredDisplayAt=reading.MeasuredAt;measuredDisplayKey=key;displayProbeUnavailable=false;}
                    else{measuredDisplayFps=null;measuredDisplayKey=null;}
                    StartupTrace.Mark("display-fps-live",new{fps=reading.FramesPerSecond,samples=reading.Samples,measuredAt=reading.MeasuredAt});
                    _=UpdatePlaybackInfoTextAsync();
                }),ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            DispatcherQueue.TryEnqueue(()=>{if(!ct.IsCancellationRequested&&ReferenceEquals(stage,playerOverlay)){displayProbeUnavailable=true;displayProbeRetryAfter=DateTimeOffset.UtcNow.AddSeconds(10);_ =UpdatePlaybackInfoTextAsync();}});
        }
    }

    private void ClosePlaybackInfo()
    {
        if(displayFpsTask is {IsCompleted:false}){displayFpsCancellation?.Cancel();StartupTrace.Mark("display-fps-stream-canceled");}
        displayFpsTaskKey=null;
        if(playbackInfo!=null)playerOverlay?.Children.Remove(playbackInfo);
        playbackInfo=null;playbackInfoText=null;playbackInfoDetails=null;playbackInfoStateKey=null;
    }

    private void ResetDisplayFps()
    {
        ClosePlaybackInfo();displayFpsCancellation?.Cancel();displayFpsCancellation?.Dispose();displayFpsCancellation=null;
        displayFpsTaskKey=measuredDisplayKey=null;measuredDisplayFps=null;measuredDisplayAt=default;displayProbeRetryAfter=default;
    }

    private async Task StopDisplayFpsAsync()
    {
        var collecting=displayFpsTask;ResetDisplayFps();
        if(collecting!=null)try{await collecting.WaitAsync(TimeSpan.FromSeconds(3));}catch(TimeoutException){}
    }

    private async Task<string> PlaybackInfoMessageAsync()
    {
        var stage=playerOverlay;var label=playbackInfoText;
        var diagnostics=Engine.ObservedDiagnostics;
        var fps=player.Snapshot.State!=PlaybackState.Playing?UiStrings.Get("暂停"):CachedDisplayFps() is {} value
            ?$"{value:0.00} fps"+UiStrings.Get("（近 2 秒）")
            :displayProbeUnavailable?UiStrings.Get("暂不可测"):UiStrings.Get("采样中");
        // Stable codec/device details are read once when opening, not polled each frame.
        var stateKey=string.Join('|',selected?.Id,displayInfoDevice,lastVideoSize,player.Snapshot.Backend,diagnostics.SourceFps,diagnostics.OutputWidth,diagnostics.OutputHeight,Engine.MotionInterpolationStatus,Engine.DriverSuperResolutionAccepted,Engine.DriverHdrAccepted,Engine.Enhancements,Engine.AmdSdkRequested,Engine.AmdSuperResolutionActive,Engine.AmdHdrActive);
        var cached=stateKey==playbackInfoStateKey?playbackInfoDetails:null;
        var data=await Task.Run(()=>
        {
            var details=cached??UiStrings.Format($"{PlaybackEngineLabel()}\n{string.Join(" · ",player.Snapshot.Backend.Split(" · ").Select(UiStrings.Get))}\n视频输出：{Engine.VideoOutput}\n解码：{Engine.Decoder}\n片源帧率：{DiagnosticFrameRate(diagnostics.SourceFps)} fps\n处理尺寸：{DiagnosticDimension(diagnostics.OutputWidth)} × {DiagnosticDimension(diagnostics.OutputHeight)}\n掉帧：{{DROPS}}\n音频输出：{Engine.Read("current-ao")??UiStrings.Get("无")}{(Engine.PassthroughFallback?UiStrings.Get("（已回退 PCM）"):"")}\nVSR：{(Engine.Enhancements.SuperResolution?(Engine.DriverSuperResolutionAccepted?UiStrings.Get(Engine.RtxSdkVsrFrames>0?"SDK 已启用":"驱动已启用"):UiStrings.Get("已请求")):UiStrings.Get("关闭"))}\nTrueHDR：{(Engine.Enhancements.RtxHdr?(Engine.DriverHdrAccepted?UiStrings.Get("已启用"):UiStrings.Get("已请求")):UiStrings.Get("关闭"))}\n插帧：{UiStrings.Get(Engine.MotionInterpolationStatus)}\n实际显示帧率：{{FPS}}\n显卡：{Engine.GpuAdapter??UiStrings.Get("自动")}");
            if(Engine.AmdSdkRequested)details=string.Join('\n',details.Split('\n').Select(line=>line.StartsWith("VSR",StringComparison.Ordinal)?"AMD VideoSR: "+UiStrings.Get(Engine.AmdSuperResolutionActive?"已启用":"关闭"):line.StartsWith("TrueHDR",StringComparison.Ordinal)?UiStrings.Get("AMD HDR 映射")+": "+UiStrings.Get(Engine.AmdHdrActive?"已启用":"关闭"):line));
            return new{Details=details,Drops=diagnostics.FrameDrops.ToString(System.Globalization.CultureInfo.InvariantCulture),Error=Engine.ActiveError??Engine.AmdSdkFailure,Recovery=Engine.RecoveryNotice,Vrr=VrrStatusLabel()};
        });
        if(ReferenceEquals(stage,playerOverlay)&&ReferenceEquals(label,playbackInfoText)){playbackInfoDetails=data.Details;playbackInfoStateKey=stateKey;}
        return data.Details.Replace("{DROPS}",data.Drops).Replace("{FPS}",fps)+
            (Engine.PlaybackClockRate is {} clockRate?"\n"+UiStrings.Get("播放时钟速度")+": "+clockRate.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture)+"×"+(Engine.PlaybackClockAbnormal?" · "+UiStrings.Get("异常，可切换音频输出检查"):""):"")+
            (Engine.NvidiaVfgRequested&&Engine.VfgSkippedFrames>0?"\n"+UiStrings.Format($"为保持同步省略的插帧：{Engine.VfgSkippedFrames}"):"")+
            "\n"+UiStrings.Get("垂直同步")+": "+UiStrings.Get("开启")+"\nG-SYNC / VRR: "+UiStrings.Get(data.Vrr)+
            (data.Error is {Length:>0} error?UiStrings.Get("\n当前内核错误：")+UiStrings.Diagnostic(error):data.Recovery is {Length:>0} recovery?UiStrings.Get("\n读取状态：")+UiStrings.Get(recovery):"");
    }

    private string PlaybackEngineLabel()
    {
        // Source archives have no .git directory; mpv's vcs_tag fallback adds
        // -UNKNOWN. Keep the real base version and identify our custom build.
        var version=Engine.Version.Trim();
        return version.EndsWith("-UNKNOWN",StringComparison.OrdinalIgnoreCase)
            ?version[..^8]+UiStrings.Get("（Winfuse 定制构建）"):version;
    }

    private Task ShowPlaybackInfoAsync()
    {
        if(playbackInfo!=null){ClosePlaybackInfo();return Task.CompletedTask;}
        if(playerOverlay==null||playerDialog)return Task.CompletedTask;
        var chromeVisibility=playerChrome?.Visibility;
        if(playerMenu!=null)ClosePlayerMenu();
        if(playerChrome!=null&&chromeVisibility is {} visibility)playerChrome.Visibility=visibility;
        displayProbeUnavailable=false;displayProbeRetryAfter=default;lastPlaybackInfoUpdate=default;
        var rows=new StackPanel{Spacing=12,Padding=new(18)};
        rows.Children.Add(PlayerGlyphContrast(PlayerText("播放信息",21,PlayerPalette.Video)));playbackInfoText=PlayerText(player.Snapshot.Backend,15,PlayerPalette.Video);
        rows.Children.Add(new ScrollViewer{Content=PlayerGlyphContrast(playbackInfoText),MaxHeight=Math.Max(100,playerOverlay.ActualHeight-200),VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        // Reserve the top control row even while paused, when it stays visible.
        // Diagnostics are text over video. Only glyphs cast a soft shadow;
        // there is no panel fill, edge, rim, refraction or video readback.
        playbackInfo=new Border{Child=rows,Name="PlaybackInformationOverlay",HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new(20,100,20,20),MaxWidth=Math.Max(220,playerOverlay.ActualWidth-40),IsHitTestVisible=false};
        playerOverlay.Children.Add(playbackInfo);
        _ = UpdatePlaybackInfoTextAsync();
        UpdatePlaybackInfo();
        return Task.CompletedTask;
    }
    private static Grid PlayerGlyphContrast(TextBlock label)
    {
        // A panel has its own luminance floor or ceiling. Shadow only text
        // placed directly on the film, never the label on top of a lens.
        if(!ReferenceEquals(label.Foreground,PlayerPalette.Video)&&!ReferenceEquals(label.Foreground,PlayerPalette.VideoDim))
        {
            var plain=new Grid();plain.Children.Add(label);return plain;
        }
        var grid=new Grid{Name="PlayerGlyphContrast"};var shadowHost=new Border{IsHitTestVisible=false};
        grid.Children.Add(shadowHost);grid.Children.Add(label);
        SpriteVisual? visual=null;DropShadow? shadow=null;
        grid.Loaded+=(_,_)=>
        {
            if(visual!=null)return;
            var compositor=ElementCompositionPreview.GetElementVisual(grid).Compositor;
            shadow=compositor.CreateDropShadow();shadow.Color=Microsoft.UI.Colors.Black;
            shadow.BlurRadius=4;shadow.Opacity=.95f;shadow.Offset=new(0,1,0);shadow.Mask=label.GetAlphaMask();
            visual=compositor.CreateSpriteVisual();visual.RelativeSizeAdjustment=Vector2.One;visual.Shadow=shadow;
            ElementCompositionPreview.SetElementChildVisual(shadowHost,visual);
        };
        grid.Unloaded+=(_,_)=>
        {
            ElementCompositionPreview.SetElementChildVisual(shadowHost,null);
            visual?.Dispose();visual=null;shadow?.Dispose();shadow=null;
        };
        return grid;
    }
    private void UpdatePlaybackInfo()
    {
        if(!DisplayFpsVisible)
        {
            if(displayFpsTask is {IsCompleted:false})displayFpsCancellation?.Cancel();
            displayFpsTaskKey=null;return;
        }
        if(DateTimeOffset.UtcNow-lastPlaybackInfoUpdate<TimeSpan.FromSeconds(1))return;
        lastPlaybackInfoUpdate=DateTimeOffset.UtcNow;
        if(player.Snapshot.State==PlaybackState.Playing&&!Engine.IsSeekingObserved)RequestDisplayFps();
        else{displayFpsCancellation?.Cancel();displayFpsTaskKey=null;measuredDisplayFps=null;measuredDisplayKey=null;}
        _=UpdatePlaybackInfoTextAsync();
    }
    private async Task UpdatePlaybackInfoTextAsync()
    {
        if(playbackInfoReadBusy||playbackInfoText==null)return;
        playbackInfoReadBusy=true;var label=playbackInfoText;var stage=playerOverlay;
        try
        {
            var text=await PlaybackInfoMessageAsync();
            if(ReferenceEquals(label,playbackInfoText)&&ReferenceEquals(stage,playerOverlay)&&label.Text!=text)label.Text=UiStrings.Get(text);
        }
        catch(Exception ex) when(ex is InvalidOperationException or ObjectDisposedException){}
        finally{playbackInfoReadBusy=false;}
    }
}
