using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
namespace Luma.App;

public sealed partial class MainWindow
{
    private string settingsCategory = "通用";
    private bool settingsCollapsed;
    private StackPanel? settingsRows;
    private readonly (string Label, string Icon)[] settingCategories = [
        ("通用","sliders"), ("媒体库","library"), ("同步","sync"), ("元数据和封面","metadata"), ("系列与版本","versions"),
        ("播放设置","playback"), ("音频","volume"), ("语言","globe")
    ];
    private void DrawSettings()
    {
        var layout = new Grid { Background = Brush("#FAFAFA") };
        layout.ColumnDefinitions.Add(new() { Width = settingsCollapsed ? new GridLength(0) : new GridLength(Math.Clamp(PageWidth * .27, 270, 380)) });
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        if(!settingsCollapsed)
        {
            var left = new StackPanel { Padding = new Thickness(22, 38, 18, 115), Spacing = 16 };
            var top = new Grid(); top.Children.Add(Text("设置", 36, true));
            var buttons = Row(10); buttons.HorizontalAlignment = HorizontalAlignment.Right; buttons.VerticalAlignment = VerticalAlignment.Center;
            buttons.Children.Add(TraktAvatarButton());
            buttons.Children.Add(IconButton("panel", () => { settingsCollapsed = true; DrawPage(); }, "收起设置侧栏", 34, background: "#FAFAFA")); top.Children.Add(buttons); left.Children.Add(top);
            left.Children.Add(SettingsNav("新增文件来源", "plus", () => Navigate("Add Source")));
            foreach (var (label, icon) in settingCategories) left.Children.Add(SettingsNav(label, icon, () => NavigateSettings(label), settingsCategory == label));
            var spacer = new Border { Height = 12 }; left.Children.Add(spacer);
            left.Children.Add(Text(typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"0.6.5", 12, color: Gray));
            var master = new ScrollViewer { Name="SettingsSidebar",Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden }; layout.Children.Add(master);
        }
        var detail = new Grid { BorderBrush = Brush("#E3E3E6"), BorderThickness = new Thickness(1,0,0,0) };
        detail.RowDefinitions.Add(new() { Height = new GridLength(90) }); detail.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var heading = Text(settingsCategory, 22, true); heading.HorizontalAlignment = HorizontalAlignment.Center; heading.VerticalAlignment = VerticalAlignment.Center;
        var header = new Grid { BorderBrush=Brush("#DDDDDF"), BorderThickness=new Thickness(0,0,0,1) }; header.Children.Add(heading);
        if (settingsCollapsed) { var expand = IconButton("panel", () => { settingsCollapsed = false; DrawPage(); }, "展开设置侧栏", 40, background: "#FAFAFA"); expand.Margin = new Thickness(22,0,0,0); expand.HorizontalAlignment = HorizontalAlignment.Left; header.Children.Add(expand); }
        detail.Children.Add(header); settingsRows = new StackPanel { Margin = new Thickness(24,0,24,115) };
        var scroller = new ScrollViewer { Content = settingsRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetRow(scroller,1); detail.Children.Add(scroller); Grid.SetColumn(detail,1); layout.Children.Add(detail); pageHost.Children.Add(layout);
        DrawSettingsRows();libraryGlassSource=layout;
    }
    private Button SettingsNav(string label, string icon, Action action, bool selectedRow = false)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new() {Width=GridLength.Auto}); grid.ColumnDefinitions.Add(new() {Width=new GridLength(1,GridUnitType.Star)}); grid.ColumnDefinitions.Add(new() {Width=GridLength.Auto});
        grid.Children.Add(UiIcons.Draw(icon,25,Orange)); var text=Text(label,17); Grid.SetColumn(text,1); grid.Children.Add(text);
        var arrow=UiIcons.Draw("chevron",14,Gray); Grid.SetColumn(arrow,2); grid.Children.Add(arrow);
        var b=Button(grid,action,label,"#FAFAFA",10);if(selectedRow)b.Background=UiTheme.AccentSurface(Orange);b.HorizontalAlignment=HorizontalAlignment.Stretch; b.HorizontalContentAlignment=HorizontalAlignment.Stretch; b.Padding=new Thickness(10,12,8,12); return b;
    }
    private void SectionLabel(string value) => settingsRows!.Children.Add(new Border { Padding = new Thickness(0,24,0,12), Child = Text(value,14,true,Gray) });
    private void SettingRow(string label, FrameworkElement control, string? description=null)
    {
        var grid = new Grid { MinHeight = 64, ColumnSpacing = 16, Padding = new Thickness(0, 12, 0, 12), BorderBrush = Brush("#DEDEE1"), BorderThickness = new Thickness(0,0,0,1) };
        grid.ColumnDefinitions.Add(new() {Width=new GridLength(1,GridUnitType.Star)}); grid.ColumnDefinitions.Add(new() {Width=GridLength.Auto});
        var text = Text(label,17,color:"#56565B"); text.VerticalAlignment=VerticalAlignment.Center; grid.Children.Add(text); control.VerticalAlignment=VerticalAlignment.Center; Grid.SetColumn(control,1); grid.Children.Add(control); settingsRows!.Children.Add(grid);
        if(description!=null) settingsRows.Children.Add(new Border {Padding=new Thickness(0,8,0,8),Child=Text(description,12,color:Gray)});
    }
    private void ToggleSetting(string label, bool fallback, bool enabled=true,Action? changed=null)
    {
        var toggle = new ToggleButton { IsChecked=preferences.GetToggle(label,fallback), IsEnabled=enabled, Style=(Style)Application.Current.Resources["SurfaceToggle"], Padding=new Thickness(0), BorderThickness=new Thickness(0), Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent), CornerRadius=new CornerRadius(18) };
        AutomationProperties.SetName(toggle,UiStrings.Get(label));
        void Render() {
            var on=toggle.IsChecked==true; var track=new Grid {Width=62,Height=30,CornerRadius=new CornerRadius(15),Background=Brush(on?Orange:"#D9D9DE")};
            var knob = new Microsoft.UI.Xaml.Shapes.Ellipse {Width=26,Height=26,Fill=UiTheme.Raw("#FFFFFF"),HorizontalAlignment=on?HorizontalAlignment.Right:HorizontalAlignment.Left,Margin=new Thickness(2)};
            Shadow(knob,2); track.Children.Add(knob); toggle.Content=track;
        }
        Render(); toggle.Click+=(_,_)=> {preferences.Toggles[label]=toggle.IsChecked==true; SavePreferences(); Render();changed?.Invoke();};
        SettingRow(label,toggle);
    }
    private void ChoiceSetting(string label, string fallback, params string[] choices)
    {
        var action = Action(preferences.GetChoice(label,fallback), AwaitUiAction(async() => {var refreshMetadata=false;await ChooseAsync(label,choices,() => {refreshMetadata=label=="资料语言"; if(label=="强调色")ApplyAccent();if(label=="外观")ApplyTheme();glassNavigation?.RefreshMaterial(Orange);DrawPage(); },fallback);if(refreshMetadata)await RefreshMetadataAsync(true);}), color:Orange, background:"#FAFAFA");
        action.Padding = new Thickness(12,6,0,6); SettingRow(label,action);
    }
    private void LinkSetting(string label, string value, Action action)
    { var b=Action(value,action,color:Orange,background:"#FAFAFA"); b.Padding=new Thickness(12,6,0,6); SettingRow(label,b); }
    private void DrawSettingsRows()
    {
        switch(settingsCategory)
        {
            case "通用":
                ToggleSetting("显示文件名",false);ChoiceSetting("排列顺序","标题","标题","年份","添加时间");ToggleSetting("显示海报片名",true);
                ToggleSetting("页面切换动画",true);ChoiceSetting("外观","自动","自动","浅色","深色");ChoiceSetting("强调色","橙色","橙色","跟随系统");
                GlassSetting();
                ChoiceSetting("观看状态指示器","开启","开启","关闭");ChoiceSetting("每日精选","电影与电视剧","电影与电视剧","电影","电视剧");
                ToggleSetting("隐藏剧透",false);ToggleSetting("自动选择下一集",true);break;
            case "媒体库":
                SectionLabel("媒体库");SettingRow("电影",Text(items.Count(x=>x.HasMetadata&&x.Kind==MediaKind.Movie).ToString(),17));SettingRow("电视剧集",Text(items.Count(x=>x.HasMetadata&&x.Kind==MediaKind.Episode).ToString(),17));SettingRow("其他",Text(items.Count(x=>!x.HasMetadata).ToString(),17));
                LinkSetting("所有影片","查看",()=>Navigate("Library"));SectionLabel("文件来源");
                foreach(var source in sources)LinkSetting(source.Name,"查看",()=>ShowSource(source));
                LinkSetting("刷新媒体库","刷新",()=>_ = RefreshLibraryAsync());LinkSetting("取消扫描","取消",()=>scanCancellation?.Cancel());
                LinkSetting("刷新元数据","刷新",()=>_ = RefreshMetadataAsync(true));break;
            case "同步":
                ToggleSetting("自动记录播放",true);
                SectionLabel("备份与恢复");LinkSetting("导出媒体库与观看记录","导出",()=>_ = ExportBackupAsync());LinkSetting("导入备份","导入",()=>_ = ImportBackupAsync());
                SectionLabel("Trakt");LinkSetting("连接到 Trakt",TraktConnected?"已连接":"连接",()=>_ = ConnectTraktAsync());LinkSetting("同步观看记录","同步",()=>_ = SyncTraktAsync());break;
            case "元数据和封面":
                ToggleSetting("自动下载元数据",true,changed:RequestMetadataSelectionRefresh);
                ToggleSetting("内嵌海报优先",false,changed:RequestMetadataSelectionRefresh);ToggleSetting("本地封面优先",false,changed:RequestMetadataSelectionRefresh);ToggleSetting("本地元数据优先",false,changed:RequestMetadataSelectionRefresh);
                ChoiceSetting("显示 Logo","开启","开启","关闭");ChoiceSetting("显示外部评分","开启","开启","关闭");
                LinkSetting("评分源","编辑",ShowRatingSources);
                if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".hdr-dialog-manual-qa")))LinkSetting("HDR Input Test","Open",()=>_=ShowManualHdrInputAsync());
                ChoiceSetting("资料语言","自动","自动","简体中文","英语","日语","韩语","法语","德语","西班牙语");
                LinkSetting("刷新元数据","刷新",()=>_ = RefreshMetadataAsync(true));CacheStorageSetting();break;
            case "系列与版本":
                ToggleSetting("使用 TMDB 电影系列",true);ToggleSetting("电影多版本合并",true);
                LinkSetting("系列","查看",()=>Navigate("Collections"));LinkSetting("播放列表","查看",()=>Navigate("Playlists"));break;
            case "播放设置":
                ChoiceSetting("服务器播放方式","自动","自动","直放","转码");ChoiceSetting("转码码率","20 Mbps","8 Mbps","20 Mbps","40 Mbps");
                ChoiceSetting("控件自动隐藏","3 秒","1 秒","2 秒","3 秒","5 秒","8 秒","10 秒");
                LinkSetting("OpenSubtitles","字幕账号",()=>_ = ConfigureSubtitlesAsync());
                ChoiceSetting("字幕","开启","开启","关闭");ChoiceSetting("跳过模式","时间","时间","章节");ChoiceSetting("快进","10 秒","5 秒","10 秒","30 秒");ChoiceSetting("后退","10 秒","5 秒","10 秒","30 秒");
                ChoiceSetting("跳转精度","快速","快速","精确");LinkSetting("快捷键","查看",()=>_ = ShowShortcutsAsync());
                ChoiceSetting("连续播放","开启","开启","关闭");ChoiceSetting("继续播放","开启","开启","关闭");ChoiceSetting("网络缓存","128 MB","128 MB","512 MB");ChoiceSetting("播放速度","正常","0.5×","正常","1.5×","2×");
                ChoiceSetting("HDR 输出","自动","自动","SDR","HDR10");break;
            case "音频":
                ToggleSetting("HDMI 音频直通",false);ToggleSetting("WASAPI 独占模式",false);ChoiceSetting("声音增强","禁用","禁用","增强");ChoiceSetting("降混声道","原始","原始","立体声");
                SettingRow("音频输出",Text("WASAPI · 跟随 Windows 输出设备",14,color:Gray));break;
            case "语言":
                SettingRow("界面语言",Action(UiStrings.English?"English":"简体中文",AwaitUiAction(()=>ChooseInterfaceLanguageAsync()),color:Orange,background:"#FAFAFA"));ChoiceSetting("音频语言","自动",PlaybackLanguages.Original,"自动","简体中文","英语","日语","韩语","法语","德语","西班牙语");ChoiceSetting("字幕语言","自动",PlaybackLanguages.Original,"自动","简体中文","英语","日语","韩语","法语","德语","西班牙语");break;

        }
    }
    private void GlassSetting()
    {
        var content=new StackPanel{Width=230,Spacing=3};var labels=new Grid();labels.Children.Add(Text("透明",12,color:Gray));var blur=Text("模糊",12,color:Gray);blur.HorizontalAlignment=HorizontalAlignment.Right;labels.Children.Add(blur);content.Children.Add(labels);
        var slider=new PlayerValueSlider{Minimum=0,Maximum=100,Value=PlayerGlassStrength*100,SmallChange=5,FillColor=Orange,TrackColor=UiTheme.Resolve("#D9D9DE"),ThumbColor=Orange,ThumbWidth=20,ThumbHeight=20};AutomationProperties.SetName(slider,UiStrings.Get("透明度"));slider.ValueChanged+=SetPlayerGlassStrength;slider.Committed+=SavePreferences;content.Children.Add(slider);SettingRow("透明度",content,"调整底部导航、顶部按钮、菜单和播放控件的玻璃背景。");
    }
    private void ShowHomeEditor()
    {
        CloseOverlay();
        var draft = preferences.HomeSections.ToList(); var names = new Dictionary<string,string>(preferences.SectionNames);
        overlay = new Grid {Background=new SolidColorBrush(Windows.UI.Color.FromArgb(85,0,0,0)),TabFocusNavigation=Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle};
        var surface = new Grid {Name="HomeEditorGlass",Width=Math.Min(PageWidth*.51,660),MaxHeight=Math.Max(430,shell.ActualHeight-70),CornerRadius=new CornerRadius(32),Background=UiTheme.Glass(.45),Padding=new Thickness(20)};
        UiTheme.TrackGlass(surface,interactive:false);
        surface.HorizontalAlignment=HorizontalAlignment.Center;surface.VerticalAlignment=VerticalAlignment.Center;
        surface.RowDefinitions.Add(new(){Height=GridLength.Auto});surface.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        var head=new Grid{Height=50};var title=Text("主页",23,true);title.HorizontalAlignment=HorizontalAlignment.Center;title.VerticalAlignment=VerticalAlignment.Center;head.Children.Add(title);
        var cancel=IconButton("close",CloseOverlay,"取消编辑主页",36,background:"#E7E7E9");cancel.HorizontalAlignment=HorizontalAlignment.Left;head.Children.Add(cancel);
        var content=new StackPanel{Spacing=12,Margin=new Thickness(0,20,0,6)};
        var selectedList=new ListView {SelectionMode=ListViewSelectionMode.None,CanDragItems=true,CanReorderItems=true,AllowDrop=true,Background=Brush("#FFFFFF"),CornerRadius=new CornerRadius(18)};
        void CaptureOrder() { draft=selectedList.Items.Cast<ListViewItem>().Select(x=>(string)x.Tag).ToList(); }
        var available=new StackPanel{Spacing=0,Background=Brush("#FFFFFF"),CornerRadius=new CornerRadius(18)};
        string Label(string key)=>names.TryGetValue(key,out var custom)&&custom!=key?custom:HomeSectionTitle(key);
        async Task Rename(string key) {
            var box=new TextBox {Text=Label(key)};
            var dialog=new ContentDialog {XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("修改主页分区名称"),Content=UiStrings.Content(box),PrimaryButtonText=UiStrings.Get("完成"),CloseButtonText=UiStrings.Get("取消")};
            if(await ShowGlassDialogAsync(dialog)==ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text)) {CaptureOrder();names[key]=box.Text.Trim();Render();}
        }
        void Render() {
            selectedList.Items.Clear();available.Children.Clear();
            foreach(var key in draft) {
                var grid=new Grid {Padding=new Thickness(6,8,6,8),ColumnSpacing=10};
                grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                grid.Children.Add(TextRaw(Label(key),18));var edit=IconButton("pencil",AwaitUiAction(()=>Rename(key)),UiStrings.Format($"重命名 {Label(key)}"),28,Gray,"#FFFFFF");Grid.SetColumn(edit,1);grid.Children.Add(edit);
                var remove=IconButton("minus",()=>{CaptureOrder();draft.Remove(key);Render();},UiStrings.Format($"移除 {Label(key)}"),26,"#FFFFFF","#F84A4D");Grid.SetColumn(remove,2);grid.Children.Add(remove);
                selectedList.Items.Add(new ListViewItem {Content=grid,Tag=key,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(6)});
            }
            foreach(var key in new[]{"Favorites","Watching","Playlists","Collections","Recent","Unwatched","Daily","Movies","TV Shows","Other","Library"}) {
                var grid=new Grid {Padding=new Thickness(18,14,18,14),BorderBrush=Brush("#E9E9ED"),BorderThickness=new Thickness(0,0,0,1)};grid.Children.Add(TextRaw(Label(key),18));
                if(!draft.Contains(key)) {var add=IconButton("plus",()=>{CaptureOrder();draft.Add(key);Render();},UiStrings.Format($"添加 {Label(key)}"),26,"#FFFFFF","#34C759");add.HorizontalAlignment=HorizontalAlignment.Right;grid.Children.Add(add);} available.Children.Add(grid);
            }
        }
        var done=IconButton("check",()=>{CaptureOrder();preferences.HomeSections=draft;preferences.SectionNames=names;SavePreferences();CloseOverlay();DrawPage();},"保存主页",36,"#FFFFFF",Orange);done.HorizontalAlignment=HorizontalAlignment.Right;head.Children.Add(done);surface.Children.Add(head);
        Border Group(string title,UIElement rows)
        {
            var group=new StackPanel();group.Children.Add(new Border{Padding=new Thickness(18,12,18,6),Child=Text(title,14,true,Gray)});group.Children.Add(rows);
            return new Border{CornerRadius=new CornerRadius(18),Background=Brush("#FFFFFF"),Child=group};
        }
        content.Children.Add(Group("显示项目",selectedList));content.Children.Add(Group("媒体库",available));
        var scroll=new ScrollViewer {Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden};Grid.SetRow(scroll,1);surface.Children.Add(scroll);Render();Shadow(surface,32);AnimatePlayerPopup(surface);overlay.Children.Add(surface);shell.Children.Add(overlay);FocusWhenLoaded(done);
    }
}
