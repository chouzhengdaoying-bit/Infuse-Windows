using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private sealed record PlayerAudioEndpoint(string Id,string Label);
    private sealed record PlayerAudioDevices(PlayerAudioEndpoint[] Endpoints,string Selected);
    private Grid? playerDevicePanel;
    private PlayerAudioDevices? cachedPlayerAudioDevices;
    private WeakReference<Grid>? cachedAudioDevicesStage;
    private DateTimeOffset cachedAudioDevicesAt;
    private Task<PlayerAudioDevices>? playerAudioDevicesQuery;
    private WeakReference<Grid>? playerAudioQueryStage;
    private long playerAudioQuerySelectionRevision;
    private Action<PlayerAudioDevices>? refreshPlayerAudioDevices;
    private long playerAudioSelectionRevision;
    private long playerAudioAppliedRevision;
    private bool AudioDevicesCachedFor(Grid stage)=>cachedAudioDevicesStage?.TryGetTarget(out var target)==true&&ReferenceEquals(target,stage);
    private async Task<bool> WaitForDevicePlayerAsync(Grid stage)
    {
        while(openingPlayer)
        {
            if(!ReferenceEquals(stage,playerOverlay)||closingPlayer||shutdownRunning)return false;
            await Task.Delay(30);
        }
        return ReferenceEquals(stage,playerOverlay)&&!closingPlayer&&!shutdownRunning;
    }

    private void ShowPlayerDevices()
    {
        if(playerDevicePanel!=null&&ReferenceEquals(playerMenu,playerDevicePanel)){ClosePlayerMenu();return;}
        _=ControlAsync(ShowPlayerDevicesAsync);
    }

    private async Task ShowPlayerDevicesAsync()
    {
        if(playerOverlay==null||closingPlayer||shutdownRunning)return;
        ClosePlayerMenu();ClosePlaybackInfo();var stage=playerOverlay;var watch=System.Diagnostics.Stopwatch.StartNew();
        var panel=new Grid{Background=UiTheme.Raw("#00000000"),TabFocusNavigation=KeyboardNavigationMode.Cycle};playerMenu=playerDevicePanel=panel;
        var outside=DismissTarget(ClosePlayerMenu,"关闭设备选择");
        outside.HorizontalAlignment=HorizontalAlignment.Stretch;
        outside.VerticalAlignment=VerticalAlignment.Stretch;
        panel.Children.Add(outside);

        var body=new Grid{ColumnSpacing=32,Padding=new(32),Background=UiTheme.Raw("#00000000")};
        body.ColumnDefinitions.Add(new(){Width=new(.38,GridUnitType.Star)});
        body.ColumnDefinitions.Add(new(){Width=new(.62,GridUnitType.Star)});
        var artwork=new StackPanel{Spacing=12,VerticalAlignment=VerticalAlignment.Center};
        var item=selected;
        var poster=new Border{CornerRadius=new(8),HorizontalAlignment=HorizontalAlignment.Center,IsHitTestVisible=false};
        if(item!=null)poster.Child=Art(item);
        artwork.Children.Add(poster);
        var title=PlayerTextRaw(item?.Title??"",22);title.FontWeight=FontWeights.Medium;artwork.Children.Add(title);
        TextBlock? episode=null;
        if(item is {Kind:MediaKind.Episode})
        {
            episode=PlayerTextRaw(UiStrings.Format($"第 {item.Season} 季 · 第 {item.Episode} 集")+(item.EpisodeTitle is {Length:>0}?" · "+item.EpisodeTitle:""),17,PlayerPalette.Secondary);
            artwork.Children.Add(episode);
        }
        var artworkScroll=new ScrollViewer{Content=artwork,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollMode=ScrollMode.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        body.Children.Add(artworkScroll);

        var right=new Grid{RowSpacing=8};
        right.RowDefinitions.Add(new(){Height=GridLength.Auto});
        right.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        right.RowDefinitions.Add(new(){Height=GridLength.Auto});
        right.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        right.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var audioHeading=PlayerText("音频输出",15,PlayerPalette.Secondary);audioHeading.Margin=new(16,0,16,2);right.Children.Add(audioHeading);
        var audioRows=new StackPanel{Spacing=8};
        var audioScroll=new ScrollViewer{Name="PlayerAudioList",Content=audioRows,VerticalScrollBarVisibility=ScrollBarVisibility.Visible,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollMode=ScrollMode.Disabled,Padding=new(0,0,8,0)};
        Grid.SetRow(audioScroll,1);right.Children.Add(audioScroll);
        var rows=new StackPanel{Spacing=8};
        var displayHeading=PlayerText("显示器",15,PlayerPalette.Secondary);displayHeading.Margin=new(16,0,16,2);Grid.SetRow(displayHeading,2);right.Children.Add(displayHeading);
        var displayScroll=new ScrollViewer{Name="PlayerDisplayList",Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Visible,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollMode=ScrollMode.Disabled,Padding=new(0,0,8,0)};
        Grid.SetRow(displayScroll,3);right.Children.Add(displayScroll);
        var displays=DisplayArea.FindAll();var currentArea=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest);var targets=new List<object>();
        // Count/GetAt avoids this runtime's broken IIterable projection.
        for(int i=0;i<displays.Count;i++)
        {
            var area=displays[i];var bounds=area.OuterBounds;
            var device=WindowsDisplayAdapter.DisplayAt(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
            var adapter=device==null?null:MatchOutput(physicalDisplays,device);
            if(adapter==null&&physicalDisplays.Count>0)continue;
            var index=targets.Count+1;
            var label=UiStrings.Format($"显示器 {index}");
            var detail=$"{bounds.Width} × {bounds.Height}"+(adapter==null?"":" · "+adapter.Name);
            targets.Add(new{index,bounds.X,bounds.Y,bounds.Width,bounds.Height,display=device,adapter=adapter?.Name,luid=adapter?.Luid});
            var (button,_) = DeviceChoice(label,detail,"display",bounds.Equals(currentArea.OuterBounds),()=>
            {
                MovePlayerToDisplay(area);
            });
            rows.Children.Add(button);
        }
        var full=Button(PlayerText("全屏显示",17),()=>{ClosePlayerMenu();ToggleFullscreen();},"全屏显示","#00000000",0,focusRim:false);
        StyleFramelessPlayerButton(full);
        full.HorizontalAlignment=HorizontalAlignment.Stretch;full.Padding=new(16,8,16,8);Grid.SetRow(full,4);right.Children.Add(full);
        // In a short window keep at least one usable endpoint and display row.
        // Scroll the complete column when it no longer fits, including its footer.
        var detailsScroll=new ScrollViewer{Name="PlayerDeviceColumn",Content=right,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollMode=ScrollMode.Disabled,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Grid.SetColumn(detailsScroll,1);body.Children.Add(detailsScroll);
        var surface=PlayerGlass(body,38,panel:true);surface.HorizontalAlignment=HorizontalAlignment.Center;surface.VerticalAlignment=VerticalAlignment.Center;panel.Children.Add(surface);
        void Layout()
        {
            surface.Width=Math.Max(160,Math.Min(1040,stage.ActualWidth*.82));
            surface.Height=Math.Max(100,Math.Min(648,stage.ActualHeight*.82));
            var wide=surface.Width>=650&&surface.Height>=340;
            artworkScroll.Visibility=wide?Visibility.Visible:Visibility.Collapsed;
            body.ColumnDefinitions[0].Width=wide?new(.38,GridUnitType.Star):new(0);
            body.ColumnDefinitions[1].Width=wide?new(.62,GridUnitType.Star):new(1,GridUnitType.Star);
            body.ColumnSpacing=wide?32:0;body.Padding=new(wide?32:16);
            var photoWidth=Math.Max(110,(surface.Width-96)*.38-12);
            var available=new Windows.Foundation.Size(photoWidth,double.PositiveInfinity);
            title.Measure(available);episode?.Measure(available);
            var text=title.DesiredSize.Height+(episode?.DesiredSize.Height??0)+(episode==null?12:24);
            poster.Height=Math.Max(90,Math.Min(Math.Min(350,photoWidth*1.5),surface.Height-72-text));
            poster.Width=poster.Height/1.5;
            // Make space for complete rows in each independently scrollable
            // list. Keep the active endpoint reachable even on a short window.
            var inset=wide?64:32;
            right.Height=Math.Max(340,surface.Height-inset);
            var listHeight=right.Height-2*29-54-32;
            var displayHeight=rows.Children.Count*80-8;
            var audioHeight=Math.Max(58,listHeight-Math.Min(displayHeight,listHeight*.5));
            var visibleRows=Math.Max(1,(int)((audioHeight+8)/64));
            var fitted=visibleRows*64-8;
            if(listHeight>=206&&fitted<=listHeight-78)
            {
                right.RowDefinitions[1].Height=new(fitted);
                right.RowDefinitions[3].Height=new(1,GridUnitType.Star);
            }
            else
            {
                right.RowDefinitions[1].Height=new(1,GridUnitType.Star);
                right.RowDefinitions[3].Height=new(1,GridUnitType.Star);
            }
        }
        Layout();stage.SizeChanged+=OnSize;
        void OnSize(object? sender,SizeChangedEventArgs args){if(ReferenceEquals(panel,playerMenu))Layout();}
        panel.Unloaded+=(_,_)=>stage.SizeChanged-=OnSize;

        var selectionRows=new List<(string Id,Button Button,Action<bool> SetSelected)>();
        PlayerAudioEndpoint[]? displayedEndpoints=null;
        void FocusAudioChoice()
        {
            var chosen=selectionRows.FirstOrDefault(row=>row.Id==cachedPlayerAudioDevices?.Selected);
            (chosen.Button??selectionRows.FirstOrDefault().Button)?.Focus(FocusState.Programmatic);
        }
        void SetAudioRows(PlayerAudioDevices? devices)
        {
            var endpoints=devices?.Endpoints is {Length:>0} known?known:[new PlayerAudioEndpoint("auto",UiStrings.Get("系统默认"))];
            if(displayedEndpoints?.SequenceEqual(endpoints)==true)
            {
                foreach(var row in selectionRows)row.SetSelected(row.Id==(devices?.Selected??"auto"));
                return;
            }
            var restoreFocus=selectionRows.Any(row=>ReferenceEquals(row.Button,FocusManager.GetFocusedElement(stage.XamlRoot)));
            audioRows.Children.Clear();selectionRows.Clear();
            if(Engine.PlaybackClockAbnormal)
            {
                var notice=PlayerText("播放时钟推进异常，可切换音频输出后重试。",14,PlayerPalette.Warning);notice.TextWrapping=TextWrapping.Wrap;notice.Margin=new(16,2,16,10);audioRows.Children.Add(notice);
            }
            displayedEndpoints=endpoints;
            foreach(var endpoint in endpoints)
            {
                var id=endpoint.Id;
                var label=id=="auto"?UiStrings.Get("系统默认"):endpoint.Label;
                var headphones=label.Contains("headphone",StringComparison.OrdinalIgnoreCase)||label.Contains("headset",StringComparison.OrdinalIgnoreCase)||label.Contains("耳机",StringComparison.Ordinal);
                var (button,setSelected)=DeviceChoice(label,null,headphones?"headphones":"volume",(devices?.Selected??"auto")==id,()=>_ = ControlAsync(async()=>
                {
                    if(!ReferenceEquals(stage,playerOverlay)||!ReferenceEquals(panel,playerMenu))return;
                    var revision=++playerAudioSelectionRevision;
                    if(!await WaitForDevicePlayerAsync(stage)||revision!=playerAudioSelectionRevision)return;
                    await Engine.SetAsync("audio-device",id);
                    if(revision!=playerAudioSelectionRevision||!ReferenceEquals(stage,playerOverlay))return;
                    preferences.Choices["音频输出设备"]=id;SavePreferences();
                    var latestEndpoints=AudioDevicesCachedFor(stage)?cachedPlayerAudioDevices?.Endpoints??endpoints:endpoints;
                    cachedPlayerAudioDevices=new(latestEndpoints,id);cachedAudioDevicesStage=new(stage);cachedAudioDevicesAt=DateTimeOffset.UtcNow;
                    ++playerAudioAppliedRevision;
                    refreshPlayerAudioDevices?.Invoke(cachedPlayerAudioDevices);
                    StartupTrace.Mark("player-audio-device-selected",new{systemDefault=id=="auto"});TouchPlayer();
                }));
                selectionRows.Add((id,button,setSelected));audioRows.Children.Add(button);
            }
            if(restoreFocus)FocusAudioChoice();
        }
        refreshPlayerAudioDevices=devices=>
        {
            if(ReferenceEquals(stage,playerOverlay)&&ReferenceEquals(panel,playerMenu))SetAudioRows(devices);
        };
        SetAudioRows(AudioDevicesCachedFor(stage)?cachedPlayerAudioDevices:null);
        panel.Loaded+=(_,_)=>{if(ReferenceEquals(panel,playerMenu))FocusAudioChoice();};
        AnimatePlayerPopup(surface);stage.Children.Add(panel);TouchPlayer();
        StartupTrace.Mark("player-device-panel-shown",new{milliseconds=watch.Elapsed.TotalMilliseconds,cached=AudioDevicesCachedFor(stage)});
        StartupTrace.Mark("player-display-targets",new{targets});
        if(AudioDevicesCachedFor(stage)&&DateTimeOffset.UtcNow-cachedAudioDevicesAt<TimeSpan.FromSeconds(2))return;
        if(!await WaitForDevicePlayerAsync(stage)||!ReferenceEquals(panel,playerMenu))return;
        if(playerAudioDevicesQuery==null||playerAudioQueryStage?.TryGetTarget(out var queryStage)!=true||!ReferenceEquals(queryStage,stage))
        {
            playerAudioQueryStage=new(stage);
            playerAudioQuerySelectionRevision=playerAudioAppliedRevision;
            playerAudioDevicesQuery=Task.Run(()=>
            {
                var state=Engine.ReadAudioDeviceState();using var json=JsonDocument.Parse(state.DevicesJson);
                var endpoints=new List<PlayerAudioEndpoint>();
                foreach(var device in json.RootElement.EnumerateArray())
                    if(device.TryGetProperty("name",out var name)&&name.GetString() is {Length:>0} id)
                        endpoints.Add(new(id,device.TryGetProperty("description",out var description)?description.GetString()??UiStrings.Get("音频设备"):UiStrings.Get("音频设备")));
                return new PlayerAudioDevices(endpoints.ToArray(),state.SelectedDevice);
            });
        }
        var query=playerAudioDevicesQuery;
        var initialSelection=playerAudioQuerySelectionRevision;
        try
        {
            var devices=await query;
            if(!ReferenceEquals(stage,playerOverlay)||!ReferenceEquals(panel,playerMenu))return;
            if(initialSelection!=playerAudioAppliedRevision&&AudioDevicesCachedFor(stage)&&cachedPlayerAudioDevices is {} latest)devices=devices with{Selected=latest.Selected};
            cachedPlayerAudioDevices=devices;cachedAudioDevicesStage=new(stage);cachedAudioDevicesAt=DateTimeOffset.UtcNow;SetAudioRows(devices);
            StartupTrace.Mark("player-device-panel-ready",new{count=devices.Endpoints.Length,milliseconds=watch.Elapsed.TotalMilliseconds});
        }
        finally{if(ReferenceEquals(query,playerAudioDevicesQuery)){playerAudioDevicesQuery=null;playerAudioQueryStage=null;}}
    }

    private void MovePlayerToDisplay(DisplayArea area)
    {
        ClosePlayerMenu();RunPlayerWindowTransition(()=>
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            var work=area.WorkArea;var inset=Math.Min(30,Math.Min(work.Width,work.Height)/20);
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(work.X+inset,work.Y+inset,Math.Min(AppWindow.Size.Width,work.Width-2*inset),Math.Min(AppWindow.Size.Height,work.Height-2*inset)));EnterFullscreen();
        });
    }

    private (Button Button,Action<bool> SetSelected) DeviceChoice(string label,string? detail,string icon,bool selected,Action action)
    {
        var content=new Grid{ColumnSpacing=14,MinHeight=42};
        content.ColumnDefinitions.Add(new(){Width=new(30)});content.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});content.ColumnDefinitions.Add(new(){Width=new(24)});
        var text=new StackPanel{Spacing=0,VerticalAlignment=VerticalAlignment.Center};
        var title=PlayerTextRaw(label,21);title.FontWeight=FontWeights.Medium;text.Children.Add(title);
        TextBlock? subtitle=null;if(detail!=null){subtitle=PlayerTextRaw(detail,15);text.Children.Add(subtitle);}
        Grid.SetColumn(text,1);content.Children.Add(text);
        var glyph=new Border{VerticalAlignment=VerticalAlignment.Center};content.Children.Add(glyph);
        var check=UiIcons.DrawPlayback("check",19,PlayerPalette.Accent);
        check.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(check,2);content.Children.Add(check);
        var button=Button(content,action,label,"#00000000",0,focusRim:false);
        button.Name="PlayerDeviceChoice";StyleFramelessPlayerButton(button);
        button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        button.Padding=new(12,7,12,7);button.MinHeight=54;
        bool? renderedSelection=null;
        void SetSelected(bool value)
        {
            if(renderedSelection==value)return;renderedSelection=value;
            var foreground=value?PlayerPalette.Accent:PlayerPalette.Ink;
            title.Foreground=foreground;if(subtitle!=null)subtitle.Foreground=PlayerPalette.Secondary;
            glyph.Child=UiIcons.DrawPlayback(icon,27,foreground);check.Visibility=value?Visibility.Visible:Visibility.Collapsed;
            AutomationProperties.SetName(button,label+(detail==null?"":" · "+detail)+(value?" · "+UiStrings.Get("已选择"):""));
        }
        SetSelected(selected);return (button,SetSelected);
    }
}
