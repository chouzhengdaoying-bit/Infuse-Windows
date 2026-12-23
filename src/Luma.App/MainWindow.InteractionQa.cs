using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;
public sealed partial class MainWindow
{
    private async Task RunInteractionQaAsync()
    {
        var report=new List<object>();var path=Path.Combine(AppContext.BaseDirectory,"interaction-qa.json");
        try
        {
            var fixture=Environment.GetCommandLineArgs().Skip(1).First(File.Exists);
            await SelectQaDisplayAsync();
            preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧倍数"]="3×";preferences.Choices["插帧质量"]="高";preferences.Choices["播放速度"]="正常";
            preferences.Choices["连续播放"]="关闭";preferences.Toggles["循环播放"]=false;
            // Bind the real desktop share source twice without showing the
            // system sheet, writing the clipboard or transferring user data.
            _ = BindShareManager(out var firstWindow);
            var firstSource = shareManager;
            _ = BindShareManager(out var secondWindow);
            if (firstWindow == 0 || firstWindow != secondWindow || firstSource == null ||
                !ReferenceEquals(firstSource, shareManager) || shareRequest != null)
                throw new InvalidOperationException("Share source is not scoped to the active window");
            ReleaseShareManager();
            report.Add(new { scene = "share-source", bound = true, dispatched = false });
            if(HdrSceneRequested)
            {
                var share=ShareMediaAsync(new MediaItem{Id="preview",Title="Share preview",Path=fixture,ImdbId="tt0123456"});
                try
                {
                    await Task.Delay(200,lifetime.Token);
                    var dialog=hdrDialogDismissals.Keys.Single();
                    if(activeGlassDialogHost==null||string.IsNullOrEmpty(dialog.PrimaryButtonText)||
                       string.IsNullOrEmpty(dialog.SecondaryButtonText)||string.IsNullOrEmpty(dialog.CloseButtonText)||
                       !GlassDescendants(shell).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Any(x=>
                          x.Text.Contains("Share preview")&&x.Text.Contains("www.imdb.com/title/tt0123456/")&&!x.Text.Contains(fixture)))
                        throw new InvalidOperationException("Share preview is missing text or actions");
                }
                finally
                {
                    foreach(var dismiss in hdrDialogDismissals.Values.ToArray())dismiss();
                    await share.WaitAsync(TimeSpan.FromSeconds(3),lifetime.Token);
                }
                if(activeGlassDialogHost!=null||hdrDialogDismissals.Count!=0||shareManager!=null||shareRequest!=null)
                    throw new InvalidOperationException("Canceling the share preview left a handler active");
                report.Add(new{scene="share-preview",cancel=true,dispatched=false});
            }
            await CheckVisualInteractionQaAsync(report);
            await CheckMetadataSettingsQaAsync(report);
            await CheckPosterArtworkQaAsync(report);
            var episodes=items.Where(x=>x.Kind==MediaKind.Episode&&File.Exists(x.Path)).Take(2).ToArray();
            if(episodes.Length!=2)throw new InvalidOperationException("Two real episodes are required");
            var previousLocation=CurrentLocation();OpenDetail(episodes[0]);await sceneSlide;
            var previousPaint=PaintMetadataAsync();
            SelectDetailEpisode(episodes[1],0,0);shell.UpdateLayout();
            var selectedPage=cachedDetailPage;
            await previousPaint;
            if(selectedPage==null||!ReferenceEquals(selectedPage,cachedDetailPage)||!selectedPage.IsLoaded)
                throw new InvalidOperationException("Delayed metadata paint replaced the selected episode page");
            report.Add(new{scene="episode-stale-refresh",samePage=true});
            if(finishSceneSlide!=null||selected?.Id!=episodes[1].Id)throw new InvalidOperationException("In-page episode selection navigated");
            if(!history.Back(CurrentLocation(),out var prior)||prior!=previousLocation)throw new InvalidOperationException("Episode selection added navigation history");
            history.Forward(prior,out _);
            await CheckEpisodeArtworkQaAsync(report);
            if(GlassDescendants(pageHost).OfType<Microsoft.UI.Xaml.Controls.Button>().FirstOrDefault(x=>x.Name=="ConcealedSynopsis") is {} synopsis&&synopsis.Background is SolidColorBrush fill&&fill.Color.A!=0)
                throw new InvalidOperationException("Synopsis has an opaque background");
            var blur=Art(episodes[1],true,true,true).Source as Microsoft.UI.Xaml.Media.Imaging.BitmapImage;
            for(var i=0;i<100&&blur?.PixelWidth==0;i++)await Task.Delay(100,lifetime.Token);
            if(blur==null||blur.PixelWidth<600||blur.DecodePixelWidth<600)throw new InvalidOperationException("Concealed image is unavailable or low-resolution");
            report.Add(new{scene="detail-selection-and-blur",blurWidth=blur.PixelWidth,historyUnchanged=true});
            await OpenLocalFileAsync(fixture);await Task.Delay(1300,lifetime.Token);
            await CheckPlaybackPresentationQaAsync(report);
            await CheckPlaybackOverlayReadabilityQaAsync(report);
            async Task Check(bool paused,string scene)
            {
                await playerSettingsPause;
                var state=await Engine.CaptureResumeStateAsync();
                if((state.State==PlaybackState.Paused)!=paused)throw new InvalidOperationException(scene+" state="+state.State);
                report.Add(new{scene,state=state.State.ToString(),speed=state.Speed});
            }
            ShowPlayerQuickMenu();await Task.Delay(400,lifetime.Token);await Check(false,"quick-menu-playing");
            ClosePlayerMenu();
            ShowPlayerSpeed();await Task.Delay(150,lifetime.Token);await Check(false,"quick-speed-playing");ClosePlayerMenu();
            await CheckQuickMenuQaAsync(report);
            await ShowPlayerDevicesAsync();await Task.Delay(400,lifetime.Token);
            ClosePlayerMenu(false);
            var settingsPresenter=AppWindow.Presenter.Kind;
            ShowPlayerAdvanced("视频");await Check(true,"advanced-paused");
            shell.UpdateLayout();
            if(AppWindow.Presenter.Kind!=settingsPresenter||playerSettingsHost==null||playerAdvanced!.ActualWidth>980.1||playerAdvanced.ActualHeight>760.1||playerAdvanced.ActualWidth>=playerOverlay!.ActualWidth||playerAdvanced.ActualHeight>=playerOverlay.ActualHeight)
                throw new InvalidOperationException("Advanced settings expanded the window or covered the whole player");
            // Pausing can finish before WinUI raises Loaded. Check the first real
            // visible surface and the regions submitted by normal rendering.
            for(var frame=0;frame<60&&(!PlayerGlassHostVisible(playerSettingsHost)||
                !directGlassRegions.Any(x=>Math.Abs(x.Readability)>=.75f));frame++)
                await Task.Delay(16,lifetime.Token);
            CheckFramelessSettings("视频");
            report.Add(new{scene="bounded-settings-panel",width=playerAdvanced.ActualWidth,height=playerAdvanced.ActualHeight,presenter=settingsPresenter.ToString(),nestedHost=true});
            await Task.Delay(300,lifetime.Token);
            void CheckFramelessSettings(string tab)
            {
                if(playerSettingsTabs?.Background!=null||playerSettingsTabs?.BorderBrush!=null||GlassDescendants(playerSettingsTabs!).OfType<Microsoft.UI.Xaml.Controls.Border>().Any(x=>x.Background is PlayerGlassBrush))
                    throw new InvalidOperationException("Settings tabs contain nested glass");
                var buttons=GlassDescendants(playerAdvanced!).OfType<Microsoft.UI.Xaml.Controls.Button>().ToArray();
                if(buttons.Any(x=>x.BorderThickness!=new Thickness(0)||x.Background is PlayerGlassBrush))throw new InvalidOperationException("Settings option has an individual frame");
                var close=buttons.Single(x=>x.Name=="PlayerAdvancedClose");
                if(!close.Focus(FocusState.Keyboard))throw new InvalidOperationException("Settings close did not accept keyboard focus");
                if(GlassRimBrush.Strength(close) is >0)throw new InvalidOperationException("Keyboard focus recreated an inner close-button rim");
                buttons.First(x=>!ReferenceEquals(x,close)).Focus(FocusState.Programmatic);
                var body=GlassDescendants(playerSettingsHost!).OfType<Microsoft.UI.Xaml.Controls.Border>().Select(x=>x.Background).OfType<PlayerGlassBrush>().First();
                var alpha=body.HdrState.Tint.A*GlassMaterialProfile.TintOpacity/255;
                var optics=body.DirectOptics;
                var tint=body.HdrState.Tint;
                static double Linear(byte value){var v=value/255d;return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);}
                static double Y(Windows.UI.Color c)=>.2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);
                var white=displayColor.ReferenceWhiteNits;
                var amount=Math.Clamp(Math.Abs(optics.Readability),0,1);
                var videoWhite=Engine.Read("d3d11-output-csp")=="pq"?203d:80;
                var limit=UiTheme.Dark?(60-40*amount)/203:.24+.12*amount;
                var background=limit*videoWhite/white*(1-alpha)+Y(tint)*alpha;
                double Contrast(Windows.UI.Color color)
                {
                    var y=Y(color);
                    return (Math.Max(y,background)+.05)/(Math.Min(y,background)+.05);
                }
                var contrast=Contrast(PlayerPalette.Ink.Color);
                var secondaryContrast=Contrast(PlayerPalette.Secondary.Color);
                if(!DirectVideoGlass||!directGlassRegions.Any(x=>Math.Abs(x.Readability)>=.75f&&(x.Readability>0)==UiTheme.Dark)||optics.Blur<18||contrast<4.5||secondaryContrast<4.5||
                    (optics.Readability>0)!=UiTheme.Dark)
                    throw new InvalidOperationException($"Settings readability insufficient: blur={optics.Blur}, contrast={contrast:F2}/{secondaryContrast:F2}, regions={directGlassRegions.Length}");
                report.Add(new{scene="settings-without-inner-frames",tab,buttons=buttons.Length,effectiveTintAlpha=alpha,localBlur=optics.Blur,dark=UiTheme.Dark,backgroundNits=background*white,contrast,secondaryContrast,directRegions=directGlassRegions.Length});
            }
            var fixedHost=playerSettingsHost;var fixedBackdrop=fixedHost!.Children[0];
            foreach(var sibling in new[]{"音频","字幕","视频"})
            {
                ShowPlayerAdvanced(sibling,animate:false);shell.UpdateLayout();
                if(!ReferenceEquals(fixedHost,playerSettingsHost)||!ReferenceEquals(fixedBackdrop,playerSettingsHost!.Children[0])||finishPlayerPageTransition!=null||playerAdvanced!.Translation!=System.Numerics.Vector3.Zero)
                    throw new InvalidOperationException("Sibling settings moved the page or replaced its backdrop");
                CheckFramelessSettings(sibling);
                report.Add(new{scene="sibling-settings-in-place",sibling,backgroundFixed=true});
            }
            if(GlassDescendants(playerAdvanced!).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Any(x=>x.Text is "Ambient Mode" or "Playback Statistics (HUD)" or "氛围模式" or "播放统计（HUD）"))throw new InvalidOperationException("Retired auxiliary option remains visible");
            ShowPlayerAdvanced("字幕",animate:false);ShowSubtitleSearch();await Task.Delay(300,lifetime.Token);
            ShowSubtitleSearch();
            if(finishPlayerPageTransition!=null||playerAdvanced!.Translation!=System.Numerics.Vector3.Zero||!ReferenceEquals(fixedBackdrop,playerSettingsHost!.Children[0]))throw new InvalidOperationException("Subtitle retry moved the page or backdrop");
            report.Add(new{scene="subtitle-retry-in-place",networkSubmitted=false,backgroundFixed=true});
            ShowPlayerSelectionPage("语言",[("Original","check",()=>{})]);await Task.Delay(300,lifetime.Token);ShowSubtitleSearch();
            if(!ReferenceEquals(fixedBackdrop,playerSettingsHost!.Children[0])||((Microsoft.UI.Xaml.UIElement)fixedBackdrop).Translation!=System.Numerics.Vector3.Zero)throw new InvalidOperationException("Subtitle language did not return over a fixed backdrop");
            report.Add(new{scene="subtitle-language-return",translation=playerAdvanced.Translation.X,backgroundFixed=true});
            ShowPlayerAdvanced("视频",true);await Task.Delay(300,lifetime.Token);
            ShowPlayerAdvanced("画面增强");ShowPlayerAdvanced("NVIDIA");await Check(true,"nested-paused");
            if(!ReferenceEquals(fixedBackdrop,playerSettingsHost!.Children[0])||((Microsoft.UI.Xaml.UIElement)fixedBackdrop).Translation!=System.Numerics.Vector3.Zero)
                throw new InvalidOperationException("Child page moved the settings backdrop");
            ClosePlayerAdvanced();await Check(false,"advanced-resumed");
            ToggleFullscreen();await Task.Delay(500,lifetime.Token);
            var windowedPresenter=AppWindow.Presenter.Kind;var windowedSize=AppWindow.Size;
            if(windowedPresenter!=Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped)throw new InvalidOperationException("Windowed test did not leave fullscreen");
            ShowPlayerAdvanced("视频");await Check(true,"windowed-advanced-paused");
            shell.UpdateLayout();await Task.Delay(300,lifetime.Token);
            if(AppWindow.Presenter.Kind!=windowedPresenter||!AppWindow.Size.Equals(windowedSize)||playerAdvanced!.ActualWidth>=playerOverlay!.ActualWidth||playerAdvanced.ActualHeight>=playerOverlay.ActualHeight)
                throw new InvalidOperationException("Windowed advanced settings changed presenter or window size");
            report.Add(new{scene="windowed-settings-panel",windowWidth=windowedSize.Width,windowHeight=windowedSize.Height,width=playerAdvanced.ActualWidth,height=playerAdvanced.ActualHeight,presenter=windowedPresenter.ToString()});
            ClosePlayerAdvanced();await Check(false,"windowed-advanced-resumed");await CheckCompactQuickMenuQaAsync(report);ToggleFullscreen();await Task.Delay(500,lifetime.Token);
            await player.PauseAsync();ShowPlayerAdvanced("视频");await Check(true,"deliberate-pause-enter");ClosePlayerAdvanced();await Check(true,"deliberate-pause-preserved");
            await player.PlayAsync();
            for(var i=0;i<10;i++){ShowPlayerAdvanced("视频");ClosePlayerAdvanced();}
            await Check(false,"rapid-open-close-resumed");
            var stage=playerOverlay;var host=smoothHost;var presenter=AppWindow.Presenter.Kind;
            for(var i=0;i<6;i++)
            {
                var next=episodes[i%2];await OpenPlayerAsync(next,resume:10);await Task.Delay(800,lifetime.Token);
                if(!ReferenceEquals(stage,playerOverlay)||!ReferenceEquals(host,smoothHost)||playerAdvanced!=null||playerDialog||selected?.Id!=next.Id||pageHost.Visibility!=Visibility.Collapsed||finishSceneSlide!=null||AppWindow.Presenter.Kind!=presenter)throw new InvalidOperationException("Episode switch left the active player");
                var before=await Engine.CaptureResumeStateAsync();var clock=Stopwatch.StartNew();await Task.Delay(1000,lifetime.Token);var middle=await Engine.CaptureResumeStateAsync();
                var initialRatio=(middle.Position-before.Position).TotalSeconds/clock.Elapsed.TotalSeconds;
                clock.Restart();await Task.Delay(3000,lifetime.Token);var after=await Engine.CaptureResumeStateAsync();
                var ratio=(after.Position-middle.Position).TotalSeconds/clock.Elapsed.TotalSeconds;
                report.Add(new{scene="episode-clock-readings",cycle=i,initialRatio,ratio,firstPosition=before.Position.TotalSeconds,middlePosition=middle.Position.TotalSeconds,lastPosition=after.Position.TotalSeconds});
                if(after.State!=PlaybackState.Playing||Math.Abs(after.Speed-1)>.001||ratio<.8||ratio>1.2)throw new InvalidOperationException("Episode switch clock="+ratio);
                report.Add(new{scene="in-player-episode-switch",cycle=i,sameStage=true,sameHost=true,ratio,adapter=Engine.GpuAdapter});
            }
            await ShowPlaybackInfoAsync();await Task.Delay(1500,lifetime.Token);
            if(playbackInfo?.Background!=null||playbackInfo?.BorderBrush!=null||GlassDescendants(playbackInfo!).Any(x=>x is Microsoft.UI.Xaml.Controls.Border {Background:PlayerGlassBrush}))throw new InvalidOperationException("Playback information must overlay text without a glass panel");
            report.Add(new{scene="playback-info-text-overlay",panelBackground=false,panelBorder=false,readback=false});
            ClosePlaybackInfo();ShowPlayerQuickMenu();await Task.Delay(400,lifetime.Token);
            await CheckPreviewIdleQaAsync(report);
            var sampleStart=glassFrameSamples;var nativeStart=Engine.GpuGlassDiagnostics?.Passes??0;var glassClock=Stopwatch.StartNew();
            StartupTrace.Mark("glass-latency-measure-start");await Task.Delay(3000,lifetime.Token);
            var sampleCount=glassFrameSamples-sampleStart;
            StartupTrace.Mark("glass-latency-measure-end");
            var native=Engine.GpuGlassDiagnostics;var nativePasses=(native?.Passes??0)-nativeStart;
            report.Add(new{scene="live-glass-cadence",sampleCount,seconds=glassClock.Elapsed.TotalSeconds,lastCaptureMilliseconds=lastGlassCaptureMilliseconds,direct=DirectVideoGlass,nativePasses,native});
            if(DirectVideoGlass?sampleCount!=0||nativePasses<45:sampleCount<45||lastGlassCaptureMilliseconds>100)throw new InvalidOperationException("Live glass update rate or latency is too slow");
            ClosePlayerMenu();Notify("Could not send playback activity to Trakt. Progress is saved locally.");await Task.Delay(300,lifetime.Token);
            var notificationBackdrop=GlassDescendants(toast!).OfType<Microsoft.UI.Xaml.Controls.Border>().First(x=>x.Background is PlayerGlassBrush);
            if(Math.Abs(notificationBackdrop.ActualWidth-toast!.ActualWidth)>.5||Math.Abs(notificationBackdrop.ActualHeight-toast.ActualHeight)>.5)
                throw new InvalidOperationException("Notification background does not cover its padded text");
            report.Add(new{scene="notification-glass-bounds",width=toast.ActualWidth,height=toast.ActualHeight,backgroundWidth=notificationBackdrop.ActualWidth,backgroundHeight=notificationBackdrop.ActualHeight});
            DismissToast();ShowPlayerQuickMenu();
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=true,report,scope="Real detail selection, decoded Gaussian spoiler blur, quick/advanced settings ownership, rapid close/reopen and six media switches on the same player stage and physical display GPU. Physical keyboard input is verified separately."},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex)
        {
            string failure;
            try{failure=JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true});}
            catch(Exception serialization)when(serialization is InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
            {failure=JsonSerializer.Serialize(new{passed=false,error=ex.ToString(),serialization=serialization.ToString(),records=report.Count});}
            await File.WriteAllTextAsync(path,failure);
        }
    }
}
