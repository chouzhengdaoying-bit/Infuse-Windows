using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Globalization;
using System.Text.Json;
using System.Runtime.InteropServices.WindowsRuntime;
namespace Luma.App;
public sealed partial class MainWindow
{
    private Grid? playerChrome,playerTop,playerBottom,playerMenu,playerAdvanced;
    private Border? playerVolumeGlass;
    private TextBlock? remainingLabel,volumeLabel;
    private PlayerValueSlider? playerVolume;
    private Button? playerMute,playerZoom,playerDevicesButton;
    private Button? playerKeyboardAnchor;
    private bool windowIsActive;
    private void RestorePlaybackFocus()
    {
        if(shutdownRunning||playerOverlay==null||closingPlayer||openingPlayer)return;
        if(windowIsActive&&playerOverlay.XamlRoot?.ContentIsland is {} island)
        {
            try{Microsoft.UI.Input.InputFocusController.GetForIsland(island).TrySetFocus();}
            catch(Exception ex)when(ex is System.Runtime.InteropServices.COMException or ObjectDisposedException){StartupTrace.Mark("player-native-focus-unavailable",new{error=ex.GetType().Name});}
        }

        if(playerMenu is {} menu&&!playerDialog)
        {
            // Native activation can leave the HWND focused while XAML has no
            // active input target. Reassert the current menu row in that scope.
            Control? target=null;var focused=FocusManager.GetFocusedElement(menu.XamlRoot) as DependencyObject;
            for(var node=focused;node!=null;node=VisualTreeHelper.GetParent(node))
                if(ReferenceEquals(node,menu)){target=focused as Control;break;}
            target??=ReferenceEquals(currentQuickMenu?.Layer,menu)?currentQuickMenu!.LastFocus??currentQuickMenu.Choices.FirstOrDefault():null;
            target??=GlassDescendants(menu).OfType<Control>().FirstOrDefault(x=>x.IsTabStop&&x.IsEnabled&&x.IsLoaded&&x.Visibility==Visibility.Visible);
            target?.Focus(FocusState.Programmatic);return;
        }
        if(playerDialog||playerAdvanced!=null)return;
        playerKeyboardAnchor?.Focus(FocusState.Programmatic);
    }
    private readonly List<(WeakReference<PlayerGlassBrush> Brush,WeakReference<FrameworkElement> Host)> playerGlassBrushes = [];
    private static readonly string[] PlayerZoomModes = ["拉伸", "标准", "适应", "裁切"];
    private StackPanel? playerLeading,playerViewing,playerTransport;
    private StackPanel? playerTitles;
    private void SetPlayerTitles(MediaItem item)
    {
        if(playerTitles==null)return;
        playerTitles.Children.Clear();
        if(item.Kind==MediaKind.Episode)playerTitles.Children.Add(PlayerGlyphContrast(PlayerText(UiStrings.Format($"第 {item.Season} 季 · 第 {item.Episode} 集")+(item.EpisodeTitle is {Length:>0}?" - "+item.EpisodeTitle:""),16,PlayerPalette.Video)));
        var name=PlayerTextRaw(item.Title,26,PlayerPalette.Video);name.TextTrimming=TextTrimming.None;playerTitles.Children.Add(PlayerGlyphContrast(name));
    }
    private DateTimeOffset lastPlayerInput;
    private bool? lastPausePlaying,lastMuteState;
    private double volumeBeforeMute=.7;
    private string advancedTab="视频";
    private MpvPlayerController Engine=>(MpvPlayerController)player;
    private static TextBlock PlayerText(string value,double size=16,Microsoft.UI.Xaml.Media.SolidColorBrush? color=null)
        =>PlayerTextRaw(UiStrings.Get(value),size,color);
    private static TextBlock PlayerTextRaw(string value,double size=16,Microsoft.UI.Xaml.Media.SolidColorBrush? color=null)
    {
        var label=UiTheme.RawLabel(value,size);label.Foreground=color??PlayerPalette.Ink;
        return label;
    }
    private static Button PlayerAction(string label,Action action,bool accent=false)
    {
        var button=Button(PlayerText(label,16,accent?PlayerPalette.Accent:PlayerPalette.Ink),action,label,"#00000000",0,focusRim:false);
        button.Padding=new(18,10,18,10);StyleFramelessPlayerButton(button);return button;
    }
    private double PlayerGlassStrength => double.TryParse(preferences.GetChoice("玻璃效果",preferences.GetChoice("播放器玻璃效果","65")),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)?Math.Clamp(value/100,0,1):.65;
    private void SetPlayerGlassStrength(double value)
    {
        preferences.Choices["玻璃效果"]=Numeric(Math.Clamp(value,0,100));
        hdrSceneDirty=true;
        UiTheme.ConfigureGlass(Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell).Compositor,PlayerGlassStrength);
        glassNavigation?.RefreshMaterial(Orange);
        playerGlassBrushes.RemoveAll(reference=>!reference.Brush.TryGetTarget(out _)||!reference.Host.TryGetTarget(out _));
        foreach(var reference in playerGlassBrushes)if(reference.Brush.TryGetTarget(out var brush))brush.SetStrength(PlayerGlassStrength);
    }
    private Border PlayerGlass(UIElement content,double radius=30,bool panel=false)
    {
        var brush=new PlayerGlassBrush(Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell).Compositor,PlayerGlassStrength,panel:panel);
        var layers=new Grid();var background=new Border{CornerRadius=new(radius),Background=brush,IsHitTestVisible=false};
        var surface=new Border{Child=layers,CornerRadius=new(radius)};
        layers.Children.Add(background);RegisterPlayerGlass(background,brush,surface);
        background.SizeChanged+=(_,_)=>
        {
            var corner=Math.Min(radius,Math.Min(background.ActualWidth,background.ActualHeight)/2);
            background.CornerRadius=surface.CornerRadius=new(corner);
            brush.SetGeometry(background.ActualWidth,background.ActualHeight,corner);UpdateGlassGeometry();
        };
        layers.Children.Add(content);return surface;
    }
    private void RegisterPlayerGlass(FrameworkElement host,PlayerGlassBrush brush,FrameworkElement? input=null)
    {
        playerGlassBrushes.Add((new(brush),new(host)));
        UiTheme.TrackGlass(host,brush,inputHost:input);
        host.Loaded+=(_,_)=>
        {
            if(!playerGlassBrushes.Any(item=>item.Host.TryGetTarget(out var target)&&ReferenceEquals(target,host)))playerGlassBrushes.Add((new(brush),new(host)));
            UpdateGlassGeometry();
        };
        host.Unloaded+=(_,_)=>
        {
            host.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
            {
                if(host.IsLoaded){UpdateGlassGeometry();return;}
                brush.ReleaseVideo();
                playerGlassBrushes.RemoveAll(item=>!item.Host.TryGetTarget(out var target)||ReferenceEquals(target,host));
            });
        };
    }
    private static Button PlayerIcon(string icon,Action action,string name,double size=40,double glyph=26)
    {
        var color=icon is "rewind" or "forward" or "pause"?PlayerPalette.Video:PlayerPalette.Ink;
        var content=UiIcons.DrawPlayback(icon,glyph,color,icon=="gear");
        var b=Button(content,action,name,"#00000000",size/2);b.Width=size;b.Height=size;return b;
    }
    private static UIElement PauseGlyph(bool playing,double size=44)
    {
        if(!playing)return UiIcons.DrawPlayback("play",size,"#FFFFFF",true);
        var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=size*.25};for(int i=0;i<2;i++)row.Children.Add(new Border{Width=size*.24,Height=size,CornerRadius=new(2.8),Background=UiTheme.Raw("#FFFFFF")});return row;
    }
    private Task BuildPlayerStage(MediaItem item,bool nativePopup)
    {
        playerOverlay=new Grid{Background=UiTheme.Raw("#000000"),RequestedTheme=ElementTheme.Default};
        ControlFeedback.Install(playerOverlay);
        if(openingPlayer)openingPlayerOverlay=playerOverlay;
        if(File.Exists(Path.Combine(AppContext.BaseDirectory,".input-qa")))InputSurfaceAudit.Attach(playerOverlay,()=>!sceneSlide.IsCompleted||openingPlayer||closingPlayer);
        RegisterPlayerPointerShortcuts();
        lastPausePlaying=lastMuteState=null;
        videoSurface=new Grid{Background=UiTheme.Raw("#000000")};playerOverlay.Children.Add(videoSurface);
        playerChrome=new Grid{Background=UiTheme.Raw("#00000000")};
        // Showing controls must not change the video outside their own bounds.
        // Local glass and glyph shadows provide contrast without a screen scrim.
        playerTop=new Grid{VerticalAlignment=VerticalAlignment.Top};
        var left=Row(10);playerLeading=left;left.VerticalAlignment=VerticalAlignment.Top;
        left.Children.Add(PlayerGlass(PlayerIcon("close",()=>_ = ClosePlayerAsync(),"关闭播放",54,27)));
        var viewing=Row(0);playerViewing=viewing;playerZoom=PlayerIcon(ZoomIcon(preferences.GetChoice("缩放模式","适应")),()=>_ = CyclePlayerZoomAsync(),"切换缩放模式",54,28);viewing.Children.Add(playerZoom);viewing.Children.Add(PlayerIcon("pip",ToggleCompactPlayer,"画中画",54,28));left.Children.Add(PlayerGlass(viewing));playerTop.Children.Add(left);
        var volumeContent=Row(10);volumeContent.Padding=new(14,2,8,2);volumeContent.VerticalAlignment=VerticalAlignment.Center;
        volumeLabel=PlayerText("70%",22);volumeLabel.MinWidth=48;volumeLabel.VerticalAlignment=VerticalAlignment.Center;volumeContent.Children.Add(PlayerGlyphContrast(volumeLabel));
        playerVolume=new PlayerValueSlider{Minimum=0,Maximum=1,Width=138,Value=double.TryParse(preferences.GetChoice("volume","0.7"),NumberStyles.Float,CultureInfo.InvariantCulture,out var v)?v:.7};AutomationProperties.SetName(playerVolume,UiStrings.Get("音量"));
        volumeLabel.Text=$"{playerVolume.Value*100:0}%";
        playerVolume.ValueChanged+=value=>{if(updatingTimeline)return;preferences.Choices["volume"]=value.ToString(CultureInfo.InvariantCulture);_ = ControlAsync(()=>player.SetVolumeAsync(value));TouchPlayer();};playerVolume.Committed+=SavePreferences;volumeContent.Children.Add(playerVolume);
        playerMute=PlayerIcon("volume",()=>_ = TogglePlayerMuteAsync(),"静音或恢复音量",42,25);volumeContent.Children.Add(playerMute);playerVolumeGlass=PlayerGlass(volumeContent);playerVolumeGlass.Height=54;playerVolumeGlass.HorizontalAlignment=HorizontalAlignment.Right;playerTop.Children.Add(playerVolumeGlass);playerChrome.Children.Add(playerTop);
        var transport=Row(58);playerTransport=transport;transport.HorizontalAlignment=HorizontalAlignment.Center;transport.VerticalAlignment=VerticalAlignment.Center;
        transport.Children.Add(PlayerIcon("rewind",()=>_ = SeekTransportAsync(false),"后退",58,38));pauseButton=PlayerIcon("pause",()=>_ = ControlAsync(TogglePauseAsync),"暂停或播放",68,44);pauseButton.Content=PauseGlyph(true);transport.Children.Add(pauseButton);transport.Children.Add(PlayerIcon("forward",()=>_ = SeekTransportAsync(true),"快进",58,38));playerChrome.Children.Add(transport);
        playerBottom=new Grid{VerticalAlignment=VerticalAlignment.Bottom};
        var bottomContent=new StackPanel{Spacing=8};var titles=new StackPanel{Spacing=1,MaxWidth=680,HorizontalAlignment=HorizontalAlignment.Left};
        playerTitles=titles;SetPlayerTitles(item);
        var info=new Grid{MinHeight=64,ColumnSpacing=16};info.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});info.ColumnDefinitions.Add(new(){Width=GridLength.Auto});info.Children.Add(titles);
        var right=Row(2);right.Padding=new(10,0,10,0);right.Children.Add(PlayerIcon("gear",ShowPlayerQuickMenu,"播放选项",48,27));playerDevicesButton=PlayerIcon("display",ShowPlayerDevices,"播放设备",48,28);right.Children.Add(playerDevicesButton);right.Children.Add(PlayerIcon("filmList",()=>ShowPlayerList("播放列表"),"播放列表与章节",48,28));
        var actions=PlayerGlass(right);playerActionsGlass=actions;actions.HorizontalAlignment=HorizontalAlignment.Right;actions.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(actions,1);info.Children.Add(actions);bottomContent.Children.Add(info);
        timeline=new PlayerSeekBar{Maximum=Math.Max(1,item.DurationSeconds??1)};timeline.Committed+=seconds=>_ = ControlAsync(()=>player.SeekAsync(TimeSpan.FromSeconds(seconds)));timeline.Previewed+=seconds=>RenderPlayerTimes(TimeSpan.FromSeconds(seconds),player.Snapshot.Duration);bottomContent.Children.Add(timeline);
        var times=new Grid();timeLabel=PlayerText("0:00",15,PlayerPalette.VideoDim);remainingLabel=PlayerText("-0:00",15,PlayerPalette.VideoDim);var elapsedText=PlayerGlyphContrast(timeLabel);elapsedText.HorizontalAlignment=HorizontalAlignment.Left;var remainingText=PlayerGlyphContrast(remainingLabel);remainingText.HorizontalAlignment=HorizontalAlignment.Right;times.Children.Add(elapsedText);times.Children.Add(remainingText);bottomContent.Children.Add(times);playerBottom.Children.Add(bottomContent);playerChrome.Children.Add(playerBottom);
        playerOverlay.Children.Add(playerChrome);BuildSeekPreview(item);
        // Keep a focus target outside the chrome that collapses on inactivity.
        // Re-activation must still route Esc/Space/arrow keys to this overlay.
        // Focus() requires a focusable control even for programmatic focus.
        // This anchor stays loaded when the visible chrome is collapsed, so
        // Space/Escape still reach the popup after auto-hide or activation.
        playerKeyboardAnchor=new Button{Width=1,Height=1,Opacity=0,IsTabStop=true,UseSystemFocusVisuals=false,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};
        AutomationProperties.SetAccessibilityView(playerKeyboardAnchor,Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        playerOverlay.Children.Add(playerKeyboardAnchor);
        playerOverlay.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,e)=>{if(!OverPlayerControl(e.OriginalSource))RestorePlaybackFocus();}),true);
        BuildPlayerWindowButtons(playerOverlay);
        lastPlayerPointer=null;
        playerOverlay.AddHandler(UIElement.PointerMovedEvent,new PointerEventHandler((_,e)=>{var point=e.GetCurrentPoint(playerOverlay).Position;if(lastPlayerPointer is {} last&&Math.Abs(point.X-last.X)<1&&Math.Abs(point.Y-last.Y)<1)return;lastPlayerPointer=point;TouchPlayer();}),true);
        playerIdleTimer??=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        playerIdleTimer.Tick-=OnPlayerIdleTick;playerIdleTimer.Tick+=OnPlayerIdleTick;playerIdleTimer.Start();
        // Pointer movement already reveals controls. A subsequent tap must not
        // immediately hide them again before the user can reach a button.
        videoSurface.Tapped+=(_,_)=>TouchPlayer();
        videoSurface.DoubleTapped+=(_,e)=>{ToggleFullscreen();e.Handled=true;};
        playerChrome.Tapped+=(_,e)=>{if(ReferenceEquals(e.OriginalSource,playerChrome)){TouchPlayer();e.Handled=true;}};
        playerOverlay.SizeChanged+=(_,_)=>{LayoutPlayerChrome();ResizeVideo();UpdateGlassGeometry();};
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);videoSurface.Loaded+=(_,_)=>ready.TrySetResult();
        if(nativePopup)
        {
            playerOverlay.Width=shell.ActualWidth;playerOverlay.Height=shell.ActualHeight;
            playerOverlay.PreviewKeyDown+=OnKeyDown;playerOverlay.PreviewKeyUp+=OnPlayerKeyUp;
            playerOverlay.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler(OnNavigationPointerPressed),true);
            smoothPopup=cachedSmoothPopup??=new(){ShouldConstrainToRootBounds=false,IsLightDismissEnabled=false};
            smoothPopup.XamlRoot=shell.XamlRoot;smoothPopup.Child=playerOverlay;
            shell.Children.Add(smoothPopup);smoothPopup.IsOpen=true;
        }
        else shell.Children.Add(playerOverlay);
        StartPlayerGlassRendering();SlideIntoPlayer(playerOverlay);LayoutPlayerChrome();TouchPlayer();return ready.Task;
    }
    private void LayoutPlayerChrome()
    {
        if(playerAdvanced!=null)SizePlayerSettingsPage(playerAdvanced);
        if(playerSettingsHost!=null)SizePlayerSettingsPage(playerSettingsHost);
        if(playerOverlay==null||playerTop==null||playerBottom==null)return;var width=playerOverlay.ActualWidth>0?playerOverlay.ActualWidth:PageWidth;var height=playerOverlay.ActualHeight>0?playerOverlay.ActualHeight:shell.ActualHeight;
        var margin=Math.Clamp(width*.085,22,110);playerTop.Margin=new(margin,Math.Max(AppWindow.Presenter is OverlappedPresenter?48:20,Math.Clamp(height*.065,20,44)),margin,0);playerBottom.Margin=new(margin,0,margin,Math.Clamp(height*.065,20,48));
        var compact=width<420;
        if(playerViewing!=null)foreach(var child in playerViewing.Children.OfType<Button>()){child.Width=child.Height=compact?36:54;if(child.Content is FrameworkElement glyph)glyph.Width=glyph.Height=compact?22:28;}
        if(playerLeading?.Children.FirstOrDefault() is Border glass&&glass.Child is Grid layers&&layers.Children.LastOrDefault() is Button close){close.Width=close.Height=compact?36:54;if(close.Content is FrameworkElement glyph)glyph.Width=glyph.Height=compact?21:27;}
        if(playerTransport!=null){playerTransport.Spacing=compact?18:58;playerTransport.VerticalAlignment=compact?VerticalAlignment.Bottom:VerticalAlignment.Center;playerTransport.Margin=compact?new(0,0,0,6):new(0);foreach(var button in playerTransport.Children.OfType<Button>()){button.Width=button.Height=compact?40:ReferenceEquals(button,pauseButton)?68:58;if(!ReferenceEquals(button,pauseButton)&&button.Content is FrameworkElement glyph)glyph.Width=glyph.Height=compact?28:38;}}
        if(playerVolumeGlass!=null)playerVolumeGlass.Visibility=width<620?Visibility.Collapsed:Visibility.Visible;
        if(playerBottom!=null)playerBottom.Visibility=height<340?Visibility.Collapsed:Visibility.Visible;
        if(smoothPopup!=null&&playerBottom?.Children.FirstOrDefault() is StackPanel bottom&&bottom.Children.FirstOrDefault() is Grid info)info.Width=Math.Max(100,width-2*margin);
    }
    private DispatcherTimer? playerIdleTimer;
    private Windows.Foundation.Point? lastPlayerPointer;
    private void OnPlayerIdleTick(object? sender,object e)
    {
        if(playerOverlay==null||closingPlayer||shutdownRunning){playerIdleTimer?.Stop();return;}
        if(playerDialog||playerMenu!=null||playerAdvanced!=null||timeline?.IsScrubbing==true||playerVolume?.IsDragging==true)return;
        if(player.Snapshot.State is PlaybackState.Paused or PlaybackState.Ended or PlaybackState.Failed)
        {
            if(playerChrome?.Visibility!=Visibility.Visible)TouchPlayer();
            return;
        }
        var seconds=double.TryParse(preferences.GetChoice("控件自动隐藏","3 秒").Split(' ')[0],out var delay)?Math.Clamp(delay,1,30):3;
        if(DateTimeOffset.UtcNow-lastPlayerInput<TimeSpan.FromSeconds(seconds))return;
        if(playerChrome?.Visibility==Visibility.Visible){HideSeekPreview();RestorePlaybackFocus();playerChrome.Visibility=Visibility.Collapsed;}
    }
    private void TouchPlayer()
    {
        lastPlayerInput=DateTimeOffset.UtcNow;
        if(playerChrome==null||playerAdvanced!=null)return;
        if(playerDialog||activeGlassDialogHost!=null||playerDevicePanel!=null&&ReferenceEquals(playerMenu,playerDevicePanel))
        {
            playerChrome.Visibility=Visibility.Collapsed;
            return;
        }
        var wasHidden=playerChrome.Visibility!=Visibility.Visible;playerChrome.Visibility=Visibility.Visible;
        if(!wasHidden)return;
        if(hdrScene is {CanFade:true}&&hdrSceneVideo!=0&&hdrScenePresentedEmpty&&OnlyVideoVisible(true)&&
           !openingPlayer&&!closingPlayer&&!originRuns.Any()&&sceneSlide.IsCompleted&&preferences.GetToggle("页面切换动画",true))
        {
            // A pure opacity change can run entirely on the compositor.
            // Still invalidate immediately for fresh glyphs, time and geometry.
            playerChrome.Opacity=1;pendingChromeFade=true;hdrSceneDirty=true;
        }
        else AnimatePlayerPopup(playerChrome,fromOrigin:false);
        RefreshPlayerTimeline(player.Snapshot);UpdatePlayerChrome(player.Snapshot);
    }
    private static string PlayerClock(TimeSpan time)=>time.TotalHours>=1?$"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}":$"{(int)time.TotalMinutes}:{time.Seconds:00}";
    private void RenderPlayerTimes(TimeSpan position,TimeSpan duration)
    {
        var current=PlayerClock(position);var remaining="-"+PlayerClock(duration>position?duration-position:TimeSpan.Zero);
        if(timeLabel!=null&&timeLabel.Text!=current)timeLabel.Text=current;
        if(remainingLabel!=null&&remainingLabel.Text!=remaining)remainingLabel.Text=remaining;
    }
    private async Task TogglePlayerMuteAsync(){if(player.Snapshot.Volume>0){volumeBeforeMute=player.Snapshot.Volume;await player.SetVolumeAsync(0);}else{await player.SetVolumeAsync(Math.Max(.1,volumeBeforeMute));}TouchPlayer();}
    private void ToggleCompactPlayer()=>RunPlayerWindowTransition(()=>{if(AppWindow.Presenter.Kind==AppWindowPresenterKind.CompactOverlay)EnterFullscreen();else AppWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);TouchPlayer();});
    private void ClosePlayerMenu()=>ClosePlayerMenu(true);
    private void ClosePlayerMenu(bool animate)
    {
        ForgetPlayerMenuParents();
        if(closingPlayer||shutdownRunning)foreach(var retire in popupRetirements.ToArray())retire();
        var wasDeviceSheet=playerDevicePanel!=null&&ReferenceEquals(playerMenu,playerDevicePanel);
        if(playerMenu is {} menu)
        {
            void Retire()
            {
            if(menu.Children.OfType<Border>().FirstOrDefault() is {} active&&originRuns.TryGetValue(active,out var run))run.Finish();
            // Removed menus must stop sampling video immediately, including
            // large device sheets that own a larger optical surface.
            playerGlassBrushes.RemoveAll(reference=>
            {
                if(!reference.Host.TryGetTarget(out var host))return true;
                for(DependencyObject? parent=host;parent!=null;parent=VisualTreeHelper.GetParent(parent))
                    if(ReferenceEquals(parent,menu)){if(reference.Brush.TryGetTarget(out var brush))brush.ReleaseVideo();return true;}
                return false;
            });
            playerOverlay?.Children.Remove(menu);
            }
            var surface=menu.Children.OfType<Border>().FirstOrDefault();
            if(!animate||surface==null||!ClosePopupToOrigin(surface,Retire))Retire();
        }
        playerMenu=playerDevicePanel=null;refreshPlayerAudioDevices=null;TouchPlayer();
        if(wasDeviceSheet&&playerDevicesButton?.IsLoaded==true)playerDevicesButton.Focus(FocusState.Programmatic);
        else RestorePlaybackFocus();
        DispatcherQueue.TryEnqueue(RestorePlaybackFocus);
    }
    private Border? playerActionsGlass;
    private void ShowPlayerMenu(string title,IEnumerable<(string Label,string Icon,Action Action)> entries,int branchCount=int.MaxValue,bool sibling=false)
        =>PresentQuickPlayerMenu(title,entries,branchCount,sibling);
    private static string TrackLanguage(PlaybackTrack? track)=>UiStrings.Get(track?.Language.ToLowerInvariant() switch{"en" or "eng"=>"英语","zh" or "chi" or "zho" or "zh-cn" or "chs"=>"中文","ja" or "jpn"=>"日语","uk" or "ukr"=>"乌克兰语","ru" or "rus"=>"俄语","ko" or "kor"=>"韩语","fr" or "fra" or "fre"=>"法语","de" or "ger" or "deu"=>"德语",null or ""=>"未标注语言",_=>track.Language});
    private string TrackSummary(bool subtitle)
    {
        var track=(subtitle?player.SubtitleTracks:player.AudioTracks).FirstOrDefault(x=>x.Id==(subtitle?Engine.SubtitleId:Engine.AudioId));if(track==null)return subtitle?"关闭字幕":"音轨";
        var codec=track.Codec.ToLowerInvariant() switch{"dts"=>track.Label.Contains("MA",StringComparison.OrdinalIgnoreCase)?"DTS-HD MA":"DTS","truehd"=>"TrueHD","ac3"=>"AC-3","eac3"=>"E-AC-3","aac"=>"AAC","hdmv_pgs_subtitle"=>"PGS","subrip"=>"SRT","ass"=>"ASS",_=>track.Codec.ToUpperInvariant()};
        var channels=Engine.Read("audio-params/channels");if(channels=="stereo")channels="2.0";if(channels=="mono")channels="1.0";if(channels?.Contains('(')==true)channels=channels[..channels.IndexOf('(')];
        return TrackLanguage(track)+(subtitle?"":" - "+codec+(channels is {Length:>0}?" "+channels:""));
    }
    private void ShowPlayerQuickMenu(){if(currentQuickMenu is {} menu&&(menu.Title.Length==0||quickMenuParents.Any(x=>x.Title.Length==0))){ClosePlayerMenu();return;}ShowPlayerMenu("",[("声音增强","volume",()=>ShowPlayerChoice("声音增强",["禁用","增强"],SetAudioEnhanceAsync)),("播放速度","speed",ShowPlayerSpeed),(TrackSummary(false),"music",()=>ShowPlayerTracks(false)),(TrackSummary(true),"subtitle",()=>ShowPlayerTracks(true)),("高级选项","gear",()=>ShowPlayerAdvanced("视频"))]);}
    private sealed class AdvancedPlaybackSession(Grid stage)
    {
        public readonly Grid Stage=stage;
        public bool Initialized,Resume,Open;
        public int Revision;
    }
    private AdvancedPlaybackSession? advancedPlaybackSession;
    private Task playerSettingsPause=Task.CompletedTask;
    private bool PlayerSettingsVisible=>playerAdvanced!=null;
    private void PauseForPlayerSettings()
    {
        if(playerOverlay==null||closingPlayer||shutdownRunning)return;
        var session=advancedPlaybackSession;
        if(session==null||!ReferenceEquals(session.Stage,playerOverlay))advancedPlaybackSession=session=new(playerOverlay);
        if(session.Open)return;
        session.Open=true;QueueAdvancedPlaybackState(session);
    }
    private void ResumeAfterPlayerSettings()
    {
        if(advancedPlaybackSession is not {} session)return;
        session.Open=false;QueueAdvancedPlaybackState(session);
    }
    private void QueueAdvancedPlaybackState(AdvancedPlaybackSession session)
    {
        var previous=playerSettingsPause;var revision=++session.Revision;
        playerSettingsPause=ControlAsync(async()=>
        {
            await previous;
            bool Current()=>ReferenceEquals(session,advancedPlaybackSession)&&ReferenceEquals(session.Stage,playerOverlay)&&!closingPlayer&&!shutdownRunning;
            if(!Current()||revision!=session.Revision)return;
            if(!session.Initialized)
            {
                var state=await Engine.CaptureResumeStateAsync();
                if(!Current())return;
                session.Resume=state.State==PlaybackState.Playing;session.Initialized=true;
            }
            if(revision!=session.Revision)return;
            if(session.Open){await player.PauseAsync();StartupTrace.Mark("player-settings-paused");}
            else
            {
                if(session.Resume)await player.PlayAsync();
                if(Current()&&revision==session.Revision)advancedPlaybackSession=null;
            }
        });
    }
    private void ShowPlayerChoice(string title,string[] values,Func<string,Task> apply,string? selectedValue=null)
    {
        var parent=advancedTab;var nested=playerAdvanced!=null;Grid? choicePage=null;
        ShowPlayerMenu(title,values.Select(value=>(value,value==(selectedValue??preferences.GetChoice(title,values.FirstOrDefault()??""))?"check":"",AwaitUiAction(async()=>
        {
            ClosePlayerMenu();await ControlAsync(()=>apply(value));
            if(nested&&ReferenceEquals(playerAdvanced,choicePage))ShowPlayerAdvanced(parent,true);
        }))),branchCount:0);
        if(nested)choicePage=playerAdvanced;
    }
    private void ShowPlayerSpeed()=>ShowPlayerChoice("播放速度",["0.5×","0.75×","正常","1.25×","1.5×","2×"],async value=>{await player.SetSpeedAsync(value=="正常"?1:double.Parse(value.TrimEnd('×'),CultureInfo.InvariantCulture));preferences.Choices["播放速度"]=value;SavePreferences();},player.Snapshot.Speed==1?"正常":$"{player.Snapshot.Speed:0.##}×");
    private void ShowPlayerTracks(bool subtitles)
    {
        var entries=new List<(string,string,Action)>();if(subtitles)entries.Add(("关闭字幕","subtitle",AwaitUiAction(async()=>{ClosePlayerMenu();await ControlAsync(()=>player.SelectSubtitleAsync(null));if(playerAdvanced!=null)ShowPlayerAdvanced(advancedTab,true);})));
        foreach(var track in subtitles?player.SubtitleTracks:player.AudioTracks){var current=track;var label=TrackLanguage(current)+" · "+current.Label;entries.Add((label,current.Id==(subtitles?Engine.SubtitleId:Engine.AudioId)?"check":subtitles?"subtitle":"music",AwaitUiAction(async()=>{ClosePlayerMenu();await ControlAsync(()=>subtitles?player.SelectSubtitleAsync(current.Id):player.SelectAudioAsync(current.Id));if(playerAdvanced!=null)ShowPlayerAdvanced(advancedTab,true);})));}
        if(subtitles)entries.Add(("载入字幕文件","folder",()=>_ = LoadPlayerSubtitleAsync()));ShowPlayerMenu(subtitles?"字幕":"音轨",entries,branchCount:0);
    }
    private async Task LoadPlayerSubtitleAsync()
    {
        ClosePlayerMenu();playerDialog=true;try{var picker=new Windows.Storage.Pickers.FileOpenPicker();foreach(var ext in new[]{".srt",".ass",".ssa",".sub",".sup",".vtt"})picker.FileTypeFilter.Add(ext);WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var file=await picker.PickSingleFileAsync();if(file!=null)await Engine.AddSubtitleAsync(file.Path);if(playerAdvanced!=null)ShowPlayerAdvanced("字幕",true,animate:playerAdvanced.Name=="SubtitleSearch");}catch(Exception ex){await PlayerNoticeAsync("字幕载入失败",ex.Message);}finally{playerDialog=playerAdvanced!=null;TouchPlayer();}
    }
    private void ShowPlayerList(string section)
    {
        var entries=new List<(string,string,Action)>();entries.Add((section=="章节"?"播放列表":"章节","filmList",()=>ShowPlayerList(section=="章节"?"播放列表":"章节")));
        if(section=="章节")foreach(var chapter in player.Chapters){var current=chapter;entries.Add(($"{PlayerClock(current.Start)}  {current.Title}","play",AwaitUiAction(async()=>{ClosePlayerMenu();await ControlAsync(()=>player.SeekAsync(current.Start));})));}
        else foreach(var item in CurrentQueue()){var current=item;entries.Add((current.Kind==MediaKind.Episode?UiStrings.Format($"第 {current.Season} 季 · 第 {current.Episode} 集  {current.EpisodeTitle}"):current.Title,"play",AwaitUiAction(async()=>{ClosePlayerMenu();await OpenPlayerAsync(current);})));}
        if(entries.Count==1)entries.Add((section=="章节"?"这个文件没有章节":"当前没有其他影片","info",()=>ClosePlayerMenu()));ShowPlayerMenu(section,entries,branchCount:1,sibling:true);
    }
    private static string ZoomIcon(string mode)=>mode switch{"拉伸"=>"zoomStretch","标准"=>"zoomStandard","适应"=>"zoomFit",_=>"crop"};
    private async Task CyclePlayerZoomAsync(){var current=Array.IndexOf(PlayerZoomModes,preferences.GetChoice("缩放模式","适应"));await ControlAsync(()=>SetPlayerZoomAsync(PlayerZoomModes[(current+1)%PlayerZoomModes.Length]));TouchPlayer();}
    private async Task SetPlayerZoomAsync(string value)
    {
        await Engine.SetAsync("keepaspect",value=="拉伸"?"no":"yes");await Engine.SetAsync("panscan",value=="裁切"?"1":"0");await Engine.SetAsync("video-unscaled",value=="标准"?"downscale-big":"no");
        preferences.Choices["缩放模式"]=value;if(playerZoom!=null){playerZoom.Content=UiIcons.DrawPlayback(ZoomIcon(value),playerOverlay?.ActualWidth<420?22:28,PlayerPalette.Ink);AutomationProperties.SetName(playerZoom,UiStrings.Get("缩放模式：")+UiStrings.Get(value));}ResizeVideo();SavePreferences();
    }
    private async Task SetAudioEnhanceAsync(string value){preferences.Choices["声音增强"]=value;await ApplyPlayerAudioAsync();SavePreferences();}
    private void UpdatePlayerChrome(PlaybackSnapshot snapshot)
    {
        if(playerOverlay==null||closingPlayer||shutdownRunning)return;
        UpdatePlaybackInfo();
        var chromeVisible=playerChrome?.Visibility==Visibility.Visible;
        if(chromeVisible&&timeline?.IsScrubbing!=true)RenderPlayerTimes(snapshot.Position,snapshot.Duration);
        var playing=snapshot.State==PlaybackState.Playing;var muted=snapshot.Volume<=0;
        if(chromeVisible&&pauseButton!=null&&lastPausePlaying!=playing){pauseButton.Content=PauseGlyph(playing,playerOverlay.ActualWidth<420?26:44);lastPausePlaying=playing;}
        if(chromeVisible&&playerMute!=null&&lastMuteState!=muted){playerMute.Content=UiIcons.DrawPlayback(muted?"volumeMute":"volume",25,PlayerPalette.Ink);lastMuteState=muted;}
        if(chromeVisible)
        {
            var volume=$"{snapshot.Volume*100:0}%";if(volumeLabel!=null&&volumeLabel.Text!=volume)volumeLabel.Text=volume;
            if(playerVolume!=null&&!playerVolume.IsDragging){updatingTimeline=true;playerVolume.Value=snapshot.Volume;updatingTimeline=false;}
        }
        OnPlayerIdleTick(null,EventArgs.Empty);
    }
}
