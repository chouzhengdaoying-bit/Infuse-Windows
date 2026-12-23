using Luma.Infrastructure;
using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Globalization;
namespace Luma.App;
public sealed partial class MainWindow
{
    private void SizePlayerSettingsPage(Grid page)
    {
        page.Width=Math.Max(1,Math.Min(980,(playerOverlay?.ActualWidth??PageWidth)-48));
        page.Height=Math.Max(1,Math.Min(760,(playerOverlay?.ActualHeight??shell.ActualHeight)-48));
        page.HorizontalAlignment=HorizontalAlignment.Center;page.VerticalAlignment=VerticalAlignment.Center;
        page.CornerRadius=new(28);page.Background=null;
    }
    private Grid AdvancedUnderlay(Grid page)
    {
        SizePlayerSettingsPage(page);
        var underlay=new Grid();
        underlay.RowDefinitions.Add(new(){Height=new(86)});underlay.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        // Keep the viewport clear of the stationary, frameless tab strip even
        // halfway through a scroll. Trailing content padding alone cannot do that.
        underlay.Margin=new(0,0,0,88);
        Grid.SetRowSpan(underlay,2);page.Children.Add(underlay);
        page.SizeChanged+=(_,e)=>
        {
            var compact=e.NewSize.Height<380;
            var height=new GridLength(compact?64:86);
            page.RowDefinitions[0].Height=underlay.RowDefinitions[0].Height=height;
            underlay.Margin=new(0,0,0,compact?72:88);
        };
        return underlay;
    }
    private static string Numeric(double value)=>value.ToString(CultureInfo.InvariantCulture);
    private void ClosePlayerAdvanced(){finishPlayerPageTransition?.Invoke();playerAdvancedBack=null;CancelSubtitleSearch();ClosePlayerMenu();if(playerSettingsHost is {} host){var stage=playerOverlay;void Remove()=>stage?.Children.Remove(host);if(!ClosePopupToOrigin(host,Remove))Remove();}playerSettingsHost=null;playerSettingsTabs=null;playerAdvanced=null;playerDialog=false;ResumeAfterPlayerSettings();UpdateGlassGeometry();TouchPlayer();RestorePlaybackFocus();}
    private void ShowPlayerAdvanced(string tab,bool returning=false,bool animate=true)
    {
        finishPlayerPageTransition?.Invoke();ClosePlaybackInfo();CancelSubtitleSearch();ClosePlayerMenu();if(playerOverlay==null)return;var previous=playerAdvanced;advancedTab=tab;var parent=tab switch{"NVIDIA" or "AMD"=>"画面增强","画面增强"=>"视频",_=>null};playerAdvancedBack=parent!=null?()=>ShowPlayerAdvanced(parent,true):ClosePlayerAdvanced;PauseForPlayerSettings();playerDialog=true;if(playerChrome!=null)playerChrome.Visibility=Visibility.Collapsed;
        playerAdvanced=new Grid{Name=tab switch{"画面增强"=>"EnhancementOverview","NVIDIA"=>"EnhancementNvidia","AMD"=>"EnhancementAmd",_=>"PlayerAdvanced"},RequestedTheme=ElementTheme.Default};
        playerAdvanced.RowDefinitions.Add(new(){Height=new(86)});playerAdvanced.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        var underlay=AdvancedUnderlay(playerAdvanced);
        var close=PlayerPanelBack(()=>playerAdvancedBack?.Invoke(),parent!=null?"返回":"关闭高级选项",parent!=null?"back":"close");
        close.Name="PlayerAdvancedClose";
        AddPlayerHeader(playerAdvanced,underlay,PlayerText(tab,24),close);
        var rows=new StackPanel{Margin=new(22,0,22,14)};
        void Row(string label,UIElement right,Action? click=null,string? hint=null)
        {
            var grid=new Grid{MinHeight=76,ColumnSpacing=14,Padding=new(0,13,0,13)};
            grid.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});
            grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            grid.ColumnDefinitions.Add(new(){Width=new(click==null?0:16)});
            grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            var name=PlayerText(label,22);name.VerticalAlignment=VerticalAlignment.Center;grid.Children.Add(name);
            var element=(FrameworkElement)right;
            element.VerticalAlignment=VerticalAlignment.Center;grid.Children.Add(element);
            void Layout(double width)
            {
                var narrow=width<420;
                grid.ColumnSpacing=narrow?6:14;
                Grid.SetColumnSpan(name,narrow?2:1);Grid.SetColumn(element,narrow?0:1);
                Grid.SetColumnSpan(element,narrow?2:1);Grid.SetRow(element,narrow?1:0);
                element.MaxWidth=narrow?Math.Max(1,width-32):Math.Max(140,width*.46);
                element.HorizontalAlignment=narrow?HorizontalAlignment.Left:HorizontalAlignment.Right;
                element.Margin=new(0,narrow?5:0,0,0);
            }
            Layout(playerAdvanced.Width-44);
            grid.SizeChanged+=(_,e)=>{if(e.NewSize.Width!=e.PreviousSize.Width)Layout(e.NewSize.Width);};
            if(click!=null)
            {
                var arrow=UiIcons.DrawPlayback("chevron",17,PlayerPalette.Symbol);
                arrow.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(arrow,2);Grid.SetRowSpan(arrow,2);grid.Children.Add(arrow);
                var button=Button(grid,click,label,"#00000000",0,focusRim:false);
                StyleFramelessPlayerButton(button);button.HorizontalAlignment=HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment=HorizontalAlignment.Stretch;rows.Children.Add(button);
            }
            else rows.Children.Add(grid);
            if(hint!=null){var text=PlayerText(UiStrings.Diagnostic(hint),12,PlayerPalette.Secondary);text.Margin=new(0,5,0,8);rows.Children.Add(text);}
        }
        void Choice(string label,string value,string[] choices,Func<string,Task> set,bool enabled=true)=>Row(label,PlayerText(enabled?value:UiStrings.Get("当前显卡不可用"),21,PlayerPalette.Secondary),enabled?()=>ShowPlayerChoice(label,choices,set,value):null);
        void Toggle(string label,bool on,Func<bool,Task> set,bool enabled=true)
        {
            var control=new ToggleButton{IsChecked=on,IsEnabled=enabled,Width=64,Height=34,HorizontalAlignment=HorizontalAlignment.Right,Padding=new(0),BorderThickness=new(0),Background=UiTheme.Raw("#00000000"),CornerRadius=new(17),Style=(Style)Application.Current.Resources["SurfaceToggle"]};
            void Render(){var track=new Grid{Width=64,Height=34,CornerRadius=new(17),Background=control.IsChecked==true?UiTheme.Raw(Orange):PlayerPalette.SwitchOff,Opacity=enabled?1:.4};track.Children.Add(new Border{Width=29,Height=29,Margin=new(2.5),CornerRadius=new(14.5),Background=UiTheme.Raw("#FFFFFF"),HorizontalAlignment=control.IsChecked==true?HorizontalAlignment.Right:HorizontalAlignment.Left});control.Content=track;}
            Render();AutomationProperties.SetName(control,UiStrings.Get(label));var apply=AwaitUiAction(async()=>{Render();await ControlAsync(()=>set(control.IsChecked==true));});control.Click+=(_,_)=>apply();Row(label,control);
        }
        void Number(string label,double value,double min,double max,string unit,Func<double,Task> set)
        {
            Row(label,PlayerText(value.ToString("0.##",CultureInfo.InvariantCulture)+" "+unit,21,PlayerPalette.Secondary),()=>ShowPlayerNumber(label,value,min,max,unit,set));
        }
        if(tab=="画面增强")
        {
            var nvidia=Engine.IsNvidiaGpu;var amd=MotionInterpolationPolicy.IsAmd(Engine.GpuAdapter);
            Row("当前显示器显卡",PlayerText(Engine.GpuAdapter??UiStrings.Get("未知"),17,PlayerPalette.Secondary));
            Row("垂直同步",PlayerText("开启",16,PlayerPalette.Secondary));
            Row("G-SYNC / VRR",PlayerText(VrrStatusLabel(),16,PlayerPalette.Secondary));
            Row("插帧状态",PlayerText(Engine.MotionInterpolationStatus,16,PlayerPalette.Secondary),hint:Engine.MotionInterpolationFailure??Engine.RtxSdkFailure??Engine.AmdSdkFailure);
            Row("NVIDIA",PlayerText(nvidia?Engine.GpuAdapter??"NVIDIA":UiStrings.Get("当前显卡不可用"),17,PlayerPalette.Secondary),()=>ShowPlayerAdvanced("NVIDIA"));
            Row("AMD",PlayerText(amd?Engine.GpuAdapter??"AMD":UiStrings.Get("当前显卡不可用"),17,PlayerPalette.Secondary),()=>ShowPlayerAdvanced("AMD"));
        }
        else if(tab=="NVIDIA")
        {
            var nvidia=Engine.IsNvidiaGpu;
            Choice("NVIDIA RTX Video Super Resolution",preferences.GetChoice("RTX Video Super Resolution","自动"),VideoEnhancementPolicy.Choices,v=>SetPlayerEnhancementModeAsync("RTX Video Super Resolution",v),nvidia);
            Choice("NVIDIA TrueHDR",preferences.GetChoice("RTX Video HDR","自动"),VideoEnhancementPolicy.Choices,v=>SetPlayerEnhancementModeAsync("RTX Video HDR",v),nvidia);
            rows.Children.Add(PlayerText("自动：仅在 SDR 片源和显示器 HDR 开启时启用",13,PlayerPalette.Secondary));
            Choice("NVIDIA VFG",FrameInterpolationChoice,["自动","关闭","NVIDIA VFG"],SetPlayerMotionModeAsync,nvidia);
            Choice("插帧倍数",preferences.GetChoice("插帧倍数","2×"),["2×","3×"],v=>SetVfgPreferenceAsync("插帧倍数",v),nvidia);
            Choice("插帧质量",preferences.GetChoice("插帧质量","低"),["低","中","高"],v=>SetVfgPreferenceAsync("插帧质量",v),nvidia);
            rows.Children.Add(PlayerText("倍数是请求目标。GPU 忙时省略过期插帧以保持同步，实际帧率和省略数量见播放信息。",13,PlayerPalette.Secondary));
        }
        else if(tab=="AMD")
        {
            var amd=MotionInterpolationPolicy.IsAmd(Engine.GpuAdapter);
            Choice("AMD VideoSR",preferences.GetChoice("AMD VideoSR","自动"),VideoEnhancementPolicy.Choices,v=>SetAmdEnhancementModeAsync("AMD VideoSR",v),amd);
            Choice("AMD HDR 映射",preferences.GetChoice("AMD HDR 映射","自动"),VideoEnhancementPolicy.Choices,v=>SetAmdEnhancementModeAsync("AMD HDR 映射",v),amd);
            rows.Children.Add(PlayerText("AMF VideoSR 超分；HDR 使用 SDR 到 HDR10 色彩映射，不进行 AI 高光重建。",13,PlayerPalette.Secondary));
            Choice("AMD 硬件插帧",preferences.GetChoice("AMD 插帧","自动"),VideoEnhancementPolicy.Choices,SetAmdMotionModeAsync,amd);
        }
        else if(tab=="视频")
        {
            Choice("缩放模式",preferences.GetChoice("缩放模式","适应"),PlayerZoomModes,SetPlayerZoomAsync);
            var glass=new PlayerValueSlider{Minimum=0,Maximum=100,Value=PlayerGlassStrength*100,SmallChange=5,FillColor=Orange,ThumbWidth=28,ThumbHeight=22,Width=230};AutomationProperties.SetName(glass,UiStrings.Get("透明度"));glass.ValueChanged+=SetPlayerGlassStrength;glass.Committed+=SavePreferences;Row("透明度",glass);rows.Children.Add(PlayerText("透明  ← →  模糊",13,PlayerPalette.Secondary));
            Choice("宽高比",preferences.GetChoice("宽高比","自动"),["自动","16:9","4:3","21:9","2.35:1"],async v=>{await Engine.SetAsync("video-aspect-override",v switch{"自动"=>"-1","2.35:1"=>"2.35",_=>v});preferences.Choices["宽高比"]=v;SavePreferences();});
            Row("章节",PlayerText(PlayerClock(player.Snapshot.Position),21,PlayerPalette.Secondary),()=>ShowPlayerList("章节"));
            Row("播放速度",PlayerText(player.Snapshot.Speed==1?"正常":$"{player.Snapshot.Speed:0.##}×",21,PlayerPalette.Secondary),ShowPlayerSpeed);
            Row("画面增强",PlayerText("",21),()=>ShowPlayerAdvanced("画面增强"));
        }
        else if(tab=="音频")
        {
            Row("音轨",PlayerText(TrackSummary(false),20,PlayerPalette.Secondary),()=>ShowPlayerTracks(false));
            Choice("声音增强",preferences.GetChoice("声音增强","禁用"),["禁用","增强"],SetAudioEnhanceAsync);
            Choice("降混声道",preferences.GetChoice("降混声道","原始"),["原始","立体声"],async v=>{preferences.Choices["降混声道"]=v;await ApplyPlayerAudioAsync();SavePreferences();});
            Toggle("通过 HDMI 实现多声道直通",preferences.GetToggle("HDMI 音频直通",false),async on=>{await Engine.SetAsync("audio-spdif",on?"ac3,dts,dts-hd,eac3,truehd":"");await Engine.ReloadAudioAsync();preferences.Toggles["HDMI 音频直通"]=on;SavePreferences();});
            Toggle("立体声使用低频声道",preferences.GetToggle("立体声使用低频声道",false),async on=>{preferences.Toggles["立体声使用低频声道"]=on;await ApplyPlayerAudioAsync();SavePreferences();},preferences.GetChoice("降混声道","原始")=="立体声");
            Number("延迟",ReadPlayerNumber("audio-delay")*1000,-3000,3000,"ms",async v=>{await Engine.SetAsync("audio-delay",Numeric(v/1000));preferences.Choices["音频延迟"]=Numeric(v);SavePreferences();});
        }
        else
        {
            var subtitleValue=new StackPanel{Spacing=3,HorizontalAlignment=HorizontalAlignment.Right};var language=PlayerText(TrackSummary(true),21);language.HorizontalAlignment=HorizontalAlignment.Right;subtitleValue.Children.Add(language);
            var selectedSubtitle=player.SubtitleTracks.FirstOrDefault(x=>x.Id==Engine.SubtitleId);if(selectedSubtitle?.Title is {Length:>0} subtitleTitle){var name=PlayerTextRaw(subtitleTitle.Replace(" | "," "),16,PlayerPalette.Secondary);name.HorizontalAlignment=HorizontalAlignment.Right;subtitleValue.Children.Add(name);}
            Row("字幕",subtitleValue,()=>ShowPlayerTracks(true));
            Row("查找更多字幕",PlayerText("",21),ShowMoreSubtitles);
            rows.Children.Add(new Border{Height=28});
            Choice("字体",preferences.GetChoice("字幕字体","默认"),["默认","Microsoft YaHei UI","Segoe UI","Arial"],v=>SetSubtitlePreferenceAsync("字幕字体",v));
            Choice("尺寸",preferences.GetChoice("字幕尺寸","中"),["小","中","大","特大"],v=>SetSubtitlePreferenceAsync("字幕尺寸",v));
            Choice("颜色",preferences.GetChoice("字幕颜色","白色"),["白色","黄色","绿色","青色"],v=>SetSubtitlePreferenceAsync("字幕颜色",v));
            Choice("粗细",preferences.GetChoice("字幕粗细","常规体"),["常规体","粗体"],v=>SetSubtitlePreferenceAsync("字幕粗细",v));
            Choice("轮廓",preferences.GetChoice("字幕轮廓","边框"),["边框","阴影","关闭"],v=>SetSubtitlePreferenceAsync("字幕轮廓",v));
            Choice("背景不透明度",preferences.GetChoice("字幕背景","关闭"),["关闭","25%","50%","75%"],v=>SetSubtitlePreferenceAsync("字幕背景",v));
            Choice("透明度",preferences.GetChoice("字幕透明度","不透明"),["不透明","75%","50%"],v=>SetSubtitlePreferenceAsync("字幕透明度",v));
            Choice("垂直对齐",preferences.GetChoice("字幕对齐","默认"),["默认","底部","居中","顶部"],v=>SetSubtitlePreferenceAsync("字幕对齐",v));
            Choice("3D 模式",preferences.GetChoice("3D 模式","自动"),["自动","2D","左右格式（左眼）","上下格式（上眼）"],SetPlayerStereoAsync);
            Number("延迟",ReadPlayerNumber("sub-delay")*1000,-120000,120000,"ms",async v=>{await Engine.SetAsync("sub-delay",Numeric(v/1000));preferences.Choices["字幕延迟"]=Numeric(v);SavePreferences();});
        }
        AddPlayerScroll(underlay,rows);
        var dock=BuildPlayerTabs(tab is "画面增强" or "NVIDIA" or "AMD"?"视频":tab);dock.Name="PlayerSettingsTabs";Grid.SetRow(dock,1);playerAdvanced.Children.Add(dock);PresentPlayerPage(playerAdvanced,previous,!returning,animate&&previous?.Name!=playerAdvanced.Name);
    }
    private static void AddPlayerHeader(Grid page,Grid underlay,TextBlock title,Button close)
    {
        close.HorizontalAlignment=HorizontalAlignment.Left;close.VerticalAlignment=VerticalAlignment.Center;
        title.TextAlignment=TextAlignment.Center;title.VerticalAlignment=VerticalAlignment.Center;
        var font=title.FontSize;
        void Layout(double width)
        {
            var inset=width<440?4:30;
            close.Margin=new(inset,0,0,0);
            title.Margin=new(inset+55,0,inset+55,0);
            title.FontSize=width<440?16:font;title.LineHeight=title.FontSize*1.3;
        }
        Layout(page.Width);
        page.SizeChanged+=(_,e)=>Layout(e.NewSize.Width);
        page.Children.Add(close);underlay.Children.Add(title);
    }
    private static void AddPlayerScroll(Grid underlay,StackPanel rows)
    {
        if(rows.Margin.Left>0)
        {
            void SetMargin(double width)
            {
                var inset=width<524?18:36;
                rows.Margin=new(inset,0,inset,14);
            }
            SetMargin(underlay.ActualWidth);
            underlay.SizeChanged+=(_,e)=>SetMargin(e.NewSize.Width);
        }
        var scroll=new ScrollViewer{Name="PlayerSettingsScroll",Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetRow(scroll,1);underlay.Children.Add(scroll);
    }
    private Border BuildPlayerTabs(string tab)
    {
        var tabs=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
        var dock=new Border{Child=tabs,VerticalAlignment=VerticalAlignment.Bottom};
        var items=new List<(StackPanel Content,TextBlock Label,Button Button)>();
        foreach(var (name,icon) in new[]{("视频","video"),("音频","volume"),("字幕","subtitle")})
        {
            var ink=name==tab?PlayerPalette.Accent:PlayerPalette.Ink;
            var content=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
            var label=PlayerText(name,19,ink);
            label.HorizontalAlignment=HorizontalAlignment.Center;
            var symbol=UiIcons.DrawPlayback(icon,27,ink);
            symbol.HorizontalAlignment=HorizontalAlignment.Center;
            content.Children.Add(symbol);content.Children.Add(label);
            var button=Button(content,()=>ShowPlayerAdvanced(name,animate:false),UiStrings.Get(name)+UiStrings.Get("选项"),"#00000000",0,focusRim:false);
            StyleFramelessPlayerButton(button);tabs.Children.Add(button);items.Add((content,label,button));
        }
        void Layout(double width)
        {
            var compact=width<524;
            tabs.Spacing=compact?0:12;
            dock.Margin=new(0,0,0,compact?8:15);
            foreach(var (content,label,button) in items)
            {
                content.Orientation=compact?Orientation.Vertical:Orientation.Horizontal;content.Spacing=compact?1:9;
                label.FontSize=compact?14:19;label.LineHeight=label.FontSize*1.4;
                button.Width=compact?Math.Clamp(Math.Floor((width-8)/3),1,132):double.NaN;
                button.Padding=compact?new Thickness(0,4,0,4):new Thickness(16,10,16,10);
            }
        }
        Layout(playerAdvanced!.Width);
        dock.SizeChanged+=(_,e)=>{if(e.NewSize.Width>8&&e.NewSize.Width!=e.PreviousSize.Width)Layout(e.NewSize.Width);};
        return dock;
    }
    private static Button PlayerPanelBack(Action action,string name,string icon="back")
    {
        var button=Button(UiIcons.DrawPlayback(icon,29,PlayerPalette.Ink),action,name,"#00000000",0,focusRim:false);
        button.Width=button.Height=54;
        StyleFramelessPlayerButton(button);
        return button;
    }
    private static void StyleFramelessPlayerButton(Button button)
    {
        button.Style=(Style)Application.Current.Resources["PlayerMenuButton"];button.BorderThickness=new(0);button.BorderBrush=null;button.UseSystemFocusVisuals=false;
        if(button.Content is not UIElement content)return;
        button.Content=null;var host=new Grid();host.Children.Add(content);
        var focus=new Border{Name="PlayerOptionFocusMark",Width=2,Height=18,Background=PlayerPalette.Accent,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed,IsHitTestVisible=false};
        host.Children.Add(focus);button.Content=host;
        button.GotFocus+=(_,_)=>focus.Visibility=button.FocusState==FocusState.Keyboard?Visibility.Visible:Visibility.Collapsed;
        button.LostFocus+=(_,_)=>focus.Visibility=Visibility.Collapsed;
    }
    private double ReadPlayerNumber(string property)=>double.TryParse(Engine.Read(property),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:0;
    private void ShowPlayerNumber(string label,double value,double min,double max,string unit,Func<double,Task> apply)
    {
        if(playerOverlay==null)return;
        ClosePlayerMenu();
        playerMenu=new Grid{Background=UiTheme.Raw("#00000000"),Padding=new(12)};
        var fields=new StackPanel{Spacing=12,Padding=new(22,18,22,16)};
        fields.Children.Add(PlayerText(label,22));
        var number=new NumberBox
        {
            Minimum=min,Maximum=max,Value=Math.Clamp(value,min,max),
            SmallChange=unit=="ms"?50:1,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Hidden,
            FontFamily=UiTheme.TextFont,Foreground=PlayerPalette.Ink,MinWidth=0,VerticalAlignment=VerticalAlignment.Center
        };
        AutomationProperties.SetName(number,UiStrings.Get(label)+" ("+UiStrings.Get(unit)+")");
        // Compact NumberBox opens a separate flyout. Use paths on the same
        // glass as the field so the HDR scene and the XAML view agree.
        Button StepButton(bool increase)
        {
            void Step()
            {
                var current=double.IsFinite(number.Value)?number.Value:value;
                number.Value=Math.Clamp(current+(increase?1:-1)*number.SmallChange,min,max);
            }
            var button=Button(UiIcons.DrawPlayback(increase?"plus":"minus",22,PlayerPalette.Ink),Step,
                increase?"增加":"减少","#00000000",0,focusRim:false);
            button.Name=increase?"PlayerNumberIncrease":"PlayerNumberDecrease";
            button.Width=button.Height=42;StyleFramelessPlayerButton(button);return button;
        }
        var editor=new Grid{ColumnSpacing=4};
        editor.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        editor.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        editor.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var plus=StepButton(true);Grid.SetColumn(plus,2);Grid.SetColumn(number,1);
        editor.Children.Add(StepButton(false));editor.Children.Add(number);editor.Children.Add(plus);
        fields.Children.Add(PlayerTextRaw(UiStrings.Get(unit),14,PlayerPalette.Secondary));
        fields.Children.Add(editor);
        var actions=Row(8);actions.HorizontalAlignment=HorizontalAlignment.Right;
        actions.Children.Add(PlayerAction("取消",ClosePlayerMenu));
        actions.Children.Add(PlayerAction("应用",AwaitUiAction(async()=>
        {
            if(!double.IsFinite(number.Value))return;
            var next=number.Value;ClosePlayerMenu();await ControlAsync(()=>apply(next));
            if(playerAdvanced!=null)ShowPlayerAdvanced(advancedTab,animate:false);
        }),accent:true));
        fields.Children.Add(actions);
        var glass=PlayerGlass(fields,28,panel:true);glass.MaxWidth=330;
        glass.HorizontalAlignment=HorizontalAlignment.Stretch;glass.VerticalAlignment=VerticalAlignment.Center;
        AnimatePlayerPopup(glass);playerMenu.Children.Add(glass);playerOverlay.Children.Add(playerMenu);
    }
    private async Task SetPlayerEnhancementModeAsync(string key,string value)
    {
        var previous=preferences.GetChoice(key,"自动");preferences.Choices[key]=value;
        if(previous==value)return;
        var vsr=VideoEnhancementPolicy.Mode(preferences.GetChoice("RTX Video Super Resolution","自动"));
        var hdr=VideoEnhancementPolicy.Mode(preferences.GetChoice("RTX Video HDR","自动"));
        var nvidia=Engine.IsNvidiaGpu;var displayHdr=IsDisplayHdrEnabled();
        try{await ConfigureEnhancementInBackgroundAsync(()=>Engine.ConfigureEnhancementsAsync(vsr,hdr,nvidia,displayHdr));playbackInfoDetails=null;SavePreferences();}
        catch{preferences.Choices[key]=previous;throw;}
    }
    private async Task SetAmdEnhancementModeAsync(string key,string value)
    {
        var old=preferences.GetChoice(key,"自动");preferences.Choices[key]=value;
        var displayHdr=IsDisplayHdrEnabled();var sr=VideoEnhancementPolicy.Mode(preferences.GetChoice("AMD VideoSR","自动"));var hdr=VideoEnhancementPolicy.Mode(preferences.GetChoice("AMD HDR 映射","自动"));
        try{await ConfigureEnhancementInBackgroundAsync(()=>Engine.ConfigureAmdEnhancementsAsync(sr,hdr,displayHdr));SavePreferences();playbackInfoDetails=null;}
        catch{preferences.Choices[key]=old;throw;}
    }
    private async Task SetAmdMotionModeAsync(string value)
    {
        var old=preferences.GetChoice("AMD 插帧","自动");preferences.Choices["AMD 插帧"]=value;
        try{await ConfigureEnhancementInBackgroundAsync(()=>Engine.ConfigureMotionInterpolationAsync(VideoEnhancementPolicy.Mode(value)));SavePreferences();playbackInfoDetails=null;}
        catch{preferences.Choices["AMD 插帧"]=old;throw;}
    }
    private string FrameInterpolationChoice=>FrameInterpolationSelection.Normalize(preferences.GetChoice("插帧",preferences.GetChoice("NVIDIA Smooth Motion","关闭")=="开启"?"NVIDIA Smooth Motion":preferences.GetChoice("硬件插帧","自动") switch{"开启"=>"AMD 插帧","关闭"=>"关闭",_=>"自动"}));
    private int VfgMultiplier=>int.TryParse(preferences.GetChoice("插帧倍数","2×").TrimEnd('×'),out var value)?FrameInterpolationSelection.ClampMultiplier(value):2;
    private string VfgQuality=>preferences.GetChoice("插帧质量","低") switch{"中"=>"medium","高"=>"high",_=>"low"};
    private int pendingEnhancementConfigurations;
    private bool enhancementConfigurationPending=>pendingEnhancementConfigurations>0;
    private async Task ConfigureEnhancementInBackgroundAsync(Func<Task> configure)
    {
        pendingEnhancementConfigurations++;
        try{await Task.Run(configure);}
        finally{pendingEnhancementConfigurations--;}
    }
    private string VrrStatusLabel()=>Engine.VariableRefresh is {Error:not null}?"无法读取显示器状态":Engine.VariableRefresh is {Active:true}?"驱动报告显示器处于 VRR 模式":Engine.VariableRefresh is {Enabled:true}?"VRR 已启用，活跃状态未验证":Engine.VariableRefresh is {Enabled:false}?"驱动未报告 VRR 启用":"无法读取显示器状态";
    private async Task SetVfgPreferenceAsync(string key,string value)
    {
        var old=preferences.GetChoice(key,key=="插帧倍数"?"2×":"低");preferences.Choices[key]=value;
        if(old==value)return;
        try
        {
            if(Engine.NvidiaVfgRequested)
            {
                var multiplier=VfgMultiplier;var quality=VfgQuality;
                await ConfigureEnhancementInBackgroundAsync(()=>Engine.ConfigureVfgAsync(true,multiplier,quality));
            }
            SavePreferences();playbackInfoDetails=null;
        }
        catch{preferences.Choices[key]=old;throw;}
    }
    private async Task SetPlayerMotionModeAsync(string value)
    {
        if(selected==null||openingPlayer||closingPlayer)return;
        var item=selected;var snapshot=player.Snapshot;var audio=Engine.AudioId;var subtitle=Engine.SubtitleId;
        string? externalSubtitle=null,externalTitle=null,externalLanguage=null;
        for(var i=0;i<(int)ReadPlayerNumber("track-list/count");i++)
            if(Engine.Read($"track-list/{i}/type")=="sub"&&Engine.Read($"track-list/{i}/id")==subtitle&&Engine.Read($"track-list/{i}/external-filename") is {Length:>0} path)
            {externalSubtitle=path;externalTitle=Engine.Read($"track-list/{i}/title");externalLanguage=Engine.Read($"track-list/{i}/lang");}
        preferences.Choices["插帧"]=value;SavePreferences();
        var decision=PlaybackInterpolation(item.Technical?.FrameRate??Engine.SourceFrameRate,value);
        var adapter=PlaybackAdapter(decision);
        if(adapter==Engine.GpuAdapter&&decision.GpuLuid==Engine.GpuLuid)
        {
            var multiplier=VfgMultiplier;var quality=VfgQuality;
            if(decision.NvidiaVfg||Engine.NvidiaVfgRequested)await ConfigureEnhancementInBackgroundAsync(()=>Engine.ConfigureVfgAsync(decision.NvidiaVfg,multiplier,quality));
            else await ConfigureEnhancementInBackgroundAsync(()=>Engine.ConfigureMotionInterpolationAsync(decision.AmdMode));
        }
        else
        {
            switchingPlayerGpu=true;
            try{await OpenPlayerAsync(item,snapshot.Position.TotalSeconds,snapshot.Speed,snapshot.State==PlaybackState.Paused,audio,externalSubtitle==null?subtitle:"no",externalSubtitle,externalTitle,externalLanguage);}
            finally{switchingPlayerGpu=false;}
            if(playerOverlay==null)ReleaseSourcePlayback();
        }
    }
    private async Task SetPlayerStereoAsync(string value)
    {
        var width=ReadPlayerNumber("video-params/w");var height=ReadPlayerNumber("video-params/h");var crop=value switch{"左右格式（左眼）"=>$"{(int)width/2}x{(int)height}+0+0","上下格式（上眼）"=>$"{(int)width}x{(int)height/2}+0+0",_=>""};await Engine.SetAsync("video-crop",crop);preferences.Choices["3D 模式"]=value;SavePreferences();
    }
    private async Task ApplyPlayerAudioAsync()
    {
        var stereo=preferences.GetChoice("降混声道","原始")=="立体声";var lfe=stereo&&preferences.GetToggle("立体声使用低频声道",false);await Engine.SetAsync("audio-channels",lfe?"2.1":stereo?"stereo":"auto");
        var filters=new List<string>();if(preferences.GetChoice("声音增强","禁用")=="增强")filters.Add("loudnorm=I=-16:TP=-1.5:LRA=11");if(lfe)filters.Add("pan=2.1|FL=FL|FR=FR|LFE=0.5*FL+0.5*FR,lowpass=f=120:c=LFE");await Engine.SetAsync("af",filters.Count>0?"lavfi=["+string.Join(',',filters)+"]":"");await Engine.ReloadAudioAsync();
    }
    private async Task SetSubtitlePreferenceAsync(string key,string value){preferences.Choices[key]=value;await ApplyPlayerSubtitlesAsync();SavePreferences();}
    private async Task ApplyPlayerSubtitlesAsync()
    {
        if(!preferences.Choices.Keys.Any(x=>x.StartsWith("字幕")&&x!="字幕语言"))return;
        await Engine.SetAsync("sub-ass-override","force");await Engine.SetAsync("sub-font",preferences.GetChoice("字幕字体","默认") is "默认"?"Microsoft YaHei UI":preferences.GetChoice("字幕字体","默认"));
        await Engine.SetAsync("sub-scale",preferences.GetChoice("字幕尺寸","中") switch{"小"=>"0.85","大"=>"1.25","特大"=>"1.5",_=>"1"});await Engine.SetAsync("sub-bold",preferences.GetChoice("字幕粗细","常规体")=="粗体"?"yes":"no");
        var opacity=preferences.GetChoice("字幕透明度","不透明") switch{"75%"=>"BF","50%"=>"80",_=>"FF"};var color=preferences.GetChoice("字幕颜色","白色") switch{"黄色"=>"FFFF40","绿色"=>"70FF70","青色"=>"80FFFF",_=>"FFFFFF"};await Engine.SetAsync("sub-color","#"+opacity+color);
        var outline=preferences.GetChoice("字幕轮廓","边框");await Engine.SetAsync("sub-border-size",outline=="边框"?"2":"0");await Engine.SetAsync("sub-shadow-offset",outline=="阴影"?"2":"0");var back=preferences.GetChoice("字幕背景","关闭");await Engine.SetAsync("sub-back-color",back switch{"25%"=>"#40000000","50%"=>"#80000000","75%"=>"#BF000000",_=>"#00000000"});await Engine.SetAsync("sub-border-style",back=="关闭"?"outline-and-shadow":"background-box");
        await Engine.SetAsync("sub-pos",preferences.GetChoice("字幕对齐","默认") switch{"顶部"=>"8","居中"=>"50",_=>"95"});await Engine.SetAsync("sub-delay",Numeric(double.TryParse(preferences.GetChoice("字幕延迟","0"),NumberStyles.Float,CultureInfo.InvariantCulture,out var delay)?delay/1000:0));
    }
    private void ShowMoreSubtitles()
    {
        ShowSubtitleSearch();
    }
}
