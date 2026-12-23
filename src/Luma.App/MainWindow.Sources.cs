using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
namespace Luma.App;
public sealed partial class MainWindow
{
    private bool selectingFiles;
    private const string SourceViewKey="文件来源列表视图";
    private const string SourceSortKey="文件来源排序";
    private readonly HashSet<string> selectedSources = [];
    private void DrawFiles()
    {
        var filesList=preferences.GetToggle(SourceViewKey,false);
        selectedSources.RemoveWhere(id=>!sources.Any(source=>source.Id==id));
        static Button SourceAction(string icon,Action run,string label,bool add=false)
        {
            var size=add?48:38;
            var b=Button(UiIcons.DrawDetailAction(icon,add?24:26,add?"#FFFFFF":Ink),run,label,add?Orange:"#00000000",size/2);
            b.Width=b.Height=size;
            return b;
        }
        var controls=Row(12);
        controls.Children.Add(ActionPill(SourceAction(filesList?"list":"grid",()=>{preferences.Toggles[SourceViewKey]=!filesList;SavePreferences();DrawPage();},"切换文件视图"),SourceAction("more",ShowFilesMenu,"文件菜单")));
        controls.Children.Add(SourceAction("plus",()=>Navigate("Add Source"),"新增文件来源",add:true));
        var body=PageBody("文件",controls);
        if(sources.Count==0)
        {
            var empty=new StackPanel {Spacing=16,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,100,0,0)};
            var icon=UiIcons.Draw("folder",58,Gray);icon.HorizontalAlignment=HorizontalAlignment.Center;empty.Children.Add(icon);
            empty.Children.Add(Text("添加你的文件来源",21,true));empty.Children.Add(Text("本地文件夹、网络共享或媒体服务器",14,color:Gray));
            var add=Action("新增文件来源",()=>Navigate("Add Source"),color:"#FFFFFF",background:Orange);add.HorizontalAlignment=HorizontalAlignment.Center;empty.Children.Add(add);body.Children.Add(empty);return;
        }
        FrameworkElement tiles=filesList?new StackPanel{Spacing=12}:CatalogGrid();
        var ordered=preferences.GetChoice(SourceSortKey,"名称升序") switch
        {
            "名称降序"=>sources.OrderByDescending(x=>x.Name,StringComparer.CurrentCultureIgnoreCase),
            "收藏优先"=>sources.OrderByDescending(x=>preferences.FavoriteSources.Contains(x.Id)).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase),
            "来源类型"=>sources.OrderBy(x=>x.Kind).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase),
            _=>sources.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase)
        };
        foreach(var source in ordered)
        {
            var favorite=preferences.FavoriteSources.Contains(source.Id);
            var visual=new StackPanel {Spacing=10};
            var art=new Grid {Tag="FileSourceCard",Width=filesList?64:156,Height=filesList?64:234,CornerRadius=new CornerRadius(22),Background=UiTheme.Raw(UiTheme.Dark?"#222325":"#FFFFFF"),BorderBrush=UiTheme.Raw(UiTheme.Dark?"#48494B":"#F5F5F5"),BorderThickness=new Thickness(UiTheme.Dark?1:.5)};
            var glyph=UiIcons.DrawDetailAction("star",filesList?30:54,Orange,filled:favorite);
            glyph.HorizontalAlignment=HorizontalAlignment.Center;glyph.VerticalAlignment=VerticalAlignment.Center;art.Children.Add(glyph);
            if(selectingFiles&&selectedSources.Contains(source.Id)){var check=UiIcons.Draw("select",22,Orange);check.HorizontalAlignment=HorizontalAlignment.Right;check.VerticalAlignment=VerticalAlignment.Top;check.Margin=new Thickness(12);art.Children.Add(check);}
            if(!UiTheme.Dark)Shadow(art,10);visual.Children.Add(art);
            var caption=new StackPanel {Spacing=5,VerticalAlignment=VerticalAlignment.Center};var name=TextRaw(source.Name,16,true);name.TextTrimming=TextTrimming.None;name.TextWrapping=TextWrapping.Wrap;name.MaxWidth=filesList?420:156;caption.Children.Add(name);
            if(filesList)caption.Children.Add(TextRaw(source.Location,14,color:Gray));
            visual.Children.Add(caption);if(filesList)visual.Orientation=Orientation.Horizontal;
            var b=Button(visual,()=>{if(selectingFiles){if(!selectedSources.Add(source.Id))selectedSources.Remove(source.Id);DrawPage();}else ShowSource(source);},source.Name,"#FAFAFA",0);
            b.Style=UiStyles.Surface("Button",feedback:false);b.Background=UiTheme.Raw("#00000000");
            if(!filesList)ToolTipService.SetToolTip(b,source.Kind==SourceKind.Local?source.Location:UiStrings.Get(source.Kind==SourceKind.Cloud?"云端服务":"网络共享"));
            b.HorizontalAlignment=HorizontalAlignment.Left;b.Margin=new Thickness(0,0,20,22);
            Action toggleFavorite=()=>{if(!preferences.FavoriteSources.Remove(source.Id))preferences.FavoriteSources.Add(source.Id);SavePreferences();DrawPage();};
            var scan=AwaitUiAction(()=>ScanSourceAsync(source,refresh:true));var removeSource=AwaitUiAction(()=>RemoveSourceAsync(source));
            GlassContextMenu(b,()=>[("star",favorite?"移出收藏夹":"添加到收藏夹",toggleFavorite),("refresh","刷新来源",scan),("close","移除来源",removeSource)]);
            if(tiles is GridView grid)grid.Items.Add(b);else ((StackPanel)tiles).Children.Add(b);
        }
        body.Children.Add(tiles);
        if(selectingFiles)body.Children.Add(Action("完成选择",ToggleSourceSelection,color:Orange));
    }
    private void ToggleSourceSelection()
    {
        selectedSources.Clear();selectingFiles=!selectingFiles;DrawPage();
    }
    private void ShowFilesMenu()=>ShowMenu([
        ("select",selectingFiles?"完成选择":"选择",ToggleSourceSelection),
        ("sort",SourceSortKey,()=>_ = ChooseAsync(SourceSortKey,["名称升序","名称降序","收藏优先","来源类型"],DrawPage)),
        ("star","添加到收藏夹",()=>{if(selectedSources.Count==0){Notify("先选择文件来源");return;}foreach(var id in selectedSources)if(!preferences.FavoriteSources.Contains(id))preferences.FavoriteSources.Add(id);SavePreferences();ToggleSourceSelection();}),
        ("refresh","刷新媒体库",AwaitUiAction(()=>RefreshLibraryAsync()))
    ]);
    private void ShowSource(MediaSource source)
    {
        if(currentSourceId!=source.Id||selected!=null)RememberNavigation();
        route="Files";selected=null;currentSourceId=source.Id;glassNavigation?.Select(route);
        pageHost.Children.Clear();floatingNav.Visibility=Visibility.Visible;
        var body=PageBody(source.Name,IconButton("back",GoBack,"返回文件"),true);
        var grid=CatalogGrid();foreach(var item in SeriesItems(items.Where(x=>x.BelongsTo(source.Id)))){var card=Card(item);card.Margin=new Thickness(0,0,18,20);grid.Items.Add(card);}body.Children.Add(grid);
        if(grid.Items.Count==0)body.Children.Add(Text("这个来源中暂无影片",color:Gray));
    }
    private readonly record struct SourceEntry(string Title,string Badge,string Color,string Icon,Action Run);
    private FrameworkElement SourceBadge(string badge,string color,string icon="folder")
    {
        var content=new Grid {Width=30,Height=30,CornerRadius=new CornerRadius(8),Background=UiTheme.Raw(color)};
        if(badge.Length>0)
        {
            content.Children.Add(new Border{Width=9,Height=5,CornerRadius=new CornerRadius(2,2,0,0),Background=UiTheme.Raw("#FFFFFF"),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(5,6,0,0)});
            content.Children.Add(new Border{Width=20,Height=15,CornerRadius=new CornerRadius(2),Background=UiTheme.Raw("#FFFFFF"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,9,0,0)});
            var text=Text(badge,8,false,color);text.Padding=new Thickness(0);text.TextWrapping=TextWrapping.NoWrap;text.HorizontalAlignment=HorizontalAlignment.Center;text.VerticalAlignment=VerticalAlignment.Top;text.Margin=new Thickness(0,10,0,0);content.Children.Add(text);
        }
        else {var glyph=UiIcons.Draw(icon,20,"#FFFFFF");glyph.HorizontalAlignment=HorizontalAlignment.Center;glyph.VerticalAlignment=VerticalAlignment.Center;content.Children.Add(glyph);}
        return content;
    }
    private void DrawAddSource()
    {
        var layout=new Grid();
        layout.ColumnDefinitions.Add(new(){Width=new GridLength(Math.Clamp(PageWidth*.27,292,380))});
        layout.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var left=new Grid {Background=Brush("#FAFAFA")};
        left.RowDefinitions.Add(new(){Height=new GridLength(82)});left.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});left.RowDefinitions.Add(new(){Height=new GridLength(66)});
        var header=Row(13);header.Margin=new Thickness(18,18,10,12);
        header.Children.Add(IconButton("close",GoBack,"关闭新增文件来源",42,Orange,"#FFFFFF"));var heading=Text("新增文件来源",22,true);heading.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(heading);left.Children.Add(header);
        var sidebar=new StackPanel {Padding=new Thickness(18,12,18,18),Spacing=14};
        var shortcuts=new Grid {ColumnSpacing=12};shortcuts.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});shortcuts.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        int shortcutIndex=0;
        foreach(var (name,icon,color,subtitle) in new[]{("浏览器","globe","#2485E8","通过 Wi-Fi 传输"),("USB 线","usb","#6C7482","选择设备上的文件")})
        {
            var stack=new StackPanel {Spacing=7,Padding=new Thickness(12),MinHeight=132};
            stack.Children.Add(UiIcons.Draw(icon,29,color));stack.Children.Add(Text(name,16,true));stack.Children.Add(Text(subtitle,12.5,color:Gray));
            var b=Button(stack,()=>{if(name=="USB 线")_ = PickAndScanAsync();else _ = ShowTransferAsync();},name,"#FFFFFF",14);
            b.BorderBrush=Brush("#DDDDDF");b.BorderThickness=new Thickness(1);b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            Grid.SetColumn(b,shortcutIndex++);shortcuts.Children.Add(b);
        }
        sidebar.Children.Add(shortcuts);
        var locations=preferences.GetToggle("source-locations-expanded",true);
        sidebar.Children.Add(SourceSidebarHeading("位置",locations,()=>{preferences.Toggles["source-locations-expanded"]=!locations;SavePreferences();DrawPage();}));
        if(locations)
        {
            var entries=new[]{
                new SourceEntry("FTP","FTP","#3884EA","folder",AwaitUiAction(()=>AddNetworkSourceAsync("FTP",SourceKind.Ftp))),
                new SourceEntry("文件","","#66BD68","folder",AwaitUiAction(PickAndScanAsync)),
                new SourceEntry("其他应用","","#6554DA","star",AwaitUiAction(PickAndScanAsync)),
                new SourceEntry("通过 URL 链接","","#3884EA","globe",()=>_ = AddNetworkSourceAsync("URL",SourceKind.Url)),
                new SourceEntry("下载","","#FF8000","download",()=>_ = PickDownloadsAsync())
            };
            foreach(var entry in entries)sidebar.Children.Add(SourceSidebarRow(entry));
        }
        var expanded=preferences.GetToggle("source-saved-expanded",true);
        sidebar.Children.Add(SourceSidebarHeading("已储存的共享",expanded,()=>{preferences.Toggles["source-saved-expanded"]=!expanded;SavePreferences();DrawPage();}));
        if(expanded)foreach(var source in sources)sidebar.Children.Add(SourceSidebarRow(new(source.Name,"","#8E76DF",source.Kind==SourceKind.Local?"folder":"network",()=>ShowSource(source))));
        var sideScroll=new ScrollViewer {Content=sidebar,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden};Grid.SetRow(sideScroll,1);left.Children.Add(sideScroll);
        var storage=new StackPanel {Padding=new Thickness(22,12,22,12),Spacing=9};
        try
        {
            var drive=new DriveInfo(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))!);
            storage.Children.Add(Text(UiStrings.Format($"{drive.AvailableFreeSpace/1073741824.0:0.0} GB 可用"),11.5,color:Gray));
            var used=drive.TotalSize>0?Math.Clamp(1.0-drive.AvailableFreeSpace/(double)drive.TotalSize,0,1):0;
            // The native ProgressBar caused an XAML fail-fast in this unpackaged runtime.
            // Use two bounded grid columns for a static storage indicator.
            var track=new Grid {Height=4,CornerRadius=new CornerRadius(2),Background=Brush("#D9D9DE")};
            track.ColumnDefinitions.Add(new(){Width=new GridLength(used,GridUnitType.Star)});track.ColumnDefinitions.Add(new(){Width=new GridLength(1-used,GridUnitType.Star)});
            track.Children.Add(new Border{Height=4,CornerRadius=new CornerRadius(2),Background=Brush(Orange)});storage.Children.Add(track);
        }
        catch(IOException){storage.Children.Add(Text("存储空间暂不可用",12,color:Gray));}
        Grid.SetRow(storage,2);left.Children.Add(storage);layout.Children.Add(left);
        var right=new Grid {Background=Brush("#F2F2F6"),BorderBrush=Brush("#DEDEE2"),BorderThickness=new Thickness(1,0,0,0)};
        right.RowDefinitions.Add(new(){Height=new GridLength(82)});right.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        var title=Text("添加共享",22,true);title.HorizontalAlignment=HorizontalAlignment.Center;title.VerticalAlignment=VerticalAlignment.Center;
        var rightHeader=new Grid {Background=Brush("#FAFAFA")};rightHeader.Children.Add(title);right.Children.Add(rightHeader);
        var content=new StackPanel {Spacing=23,Padding=new Thickness(26,16,26,32)};
        void Group(string name,SourceEntry[] entries)
        {
            var group=new StackPanel {Spacing=9};group.Children.Add(new Border{Padding=new Thickness(16,0,0,0),Child=Text(name,13,true,Gray)});
            var rows=new StackPanel {Background=Brush("#FFFFFF"),CornerRadius=new CornerRadius(22)};
            for(int i=0;i<entries.Length;i++)
            {
                var entry=entries[i];var row=new Grid {ColumnSpacing=12};
                row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                row.Children.Add(BrandIcons.Draw(entry.Title)??SourceBadge(entry.Badge,entry.Color,entry.Icon));var label=Text(entry.Title,17,true);label.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(label,1);row.Children.Add(label);
                var arrow=UiIcons.Draw("chevron",16,"#B4BAC5");arrow.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(arrow,2);row.Children.Add(arrow);
                var button=Button(row,entry.Run,entry.Title,"#FFFFFF",16);button.Padding=new Thickness(20,17,20,17);button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;rows.Children.Add(button);
                if(i<entries.Length-1)rows.Children.Add(new Border {Height=.7,Background=Brush("#DEDEE1"),Margin=new Thickness(62,0,20,0)});
            }
            group.Children.Add(rows);content.Children.Add(group);
        }
        Group("本地共享",[new("添加本地文件夹","","#66BD68","folder",AwaitUiAction(PickAndScanAsync))]);
        Group("网络共享",[
            new("添加 SMB","SMB","#645AD8","folder",AwaitUiAction(()=>AddNetworkSourceAsync("SMB",SourceKind.Smb))),
            new("添加 FTP","FTP","#3884EA","folder",AwaitUiAction(()=>AddNetworkSourceAsync("FTP",SourceKind.Ftp))),
            new("添加 NFS","NFS","#66BD68","folder",AwaitUiAction(()=>AddNetworkSourceAsync("NFS",SourceKind.Nfs))),
            new("添加 WebDAV","DAV","#BD53D5","folder",AwaitUiAction(()=>AddNetworkSourceAsync("WebDAV",SourceKind.WebDav)))]);
        Group("云端服务",new (string Name,string Badge,string Color)[]{
            ("Google Drive","G","#53A667"),("Dropbox","DB","#2D63CE"),("OneDrive","OD","#198BD4"),("Box","box","#176AD1"),("pCloud","p","#26B8C4"),
            ("Yandex.Disk","Y","#4D86E9"),("阿里云盘","A","#7C78EE"),("123 云盘","123","#6284FA"),("百度网盘","B","#24B6E9")
        }.Select(x=>new SourceEntry("添加 "+x.Name,x.Badge,x.Color,"globe",AwaitUiAction(()=>ChooseCloudConnectionAsync(x.Name)))).ToArray());
        Group("媒体服务器",[
            new("添加 Plex","","#D49235","play",AwaitUiAction(ChoosePlexConnectionAsync)),
            new("通过 Emby Connect 账号添加","","#64B45A","play",AwaitUiAction(ConnectEmbyAccountAsync)),
            new("添加 Emby","","#64B45A","play",AwaitUiAction(()=>AddNetworkSourceAsync("Emby",SourceKind.Emby))),
            new("添加 Jellyfin","","#7656C8","play",AwaitUiAction(()=>AddNetworkSourceAsync("Jellyfin",SourceKind.Jellyfin)))]);
        var scroll=new ScrollViewer {Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Grid.SetRow(scroll,1);right.Children.Add(scroll);Grid.SetColumn(right,1);layout.Children.Add(right);pageHost.Children.Add(layout);
    }
    private Button SourceSidebarHeading(string title,bool expanded,Action run)
    {
        var row=new Grid();row.Children.Add(Text(title,19,true));var arrow=UiIcons.Draw("chevron",18,Gray);arrow.RenderTransform=new RotateTransform{Angle=expanded?90:0,CenterX=9,CenterY=9};arrow.HorizontalAlignment=HorizontalAlignment.Right;arrow.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(arrow);
        var b=Button(row,run,title,"#FAFAFA",8);b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.HorizontalAlignment=HorizontalAlignment.Stretch;b.Padding=new Thickness(2,17,2,12);return b;
    }
    private Button SourceSidebarRow(SourceEntry entry)
    {
        var row=new Grid {ColumnSpacing=12};row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        row.Children.Add(BrandIcons.Draw(entry.Title)??SourceBadge(entry.Badge,entry.Color,entry.Icon));var label=Text(entry.Title,16);label.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(label,1);row.Children.Add(label);
        var b=Button(row,entry.Run,entry.Title,"#FAFAFA",10);b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.Padding=new Thickness(0,9,0,9);return b;
    }
    private async Task PickDownloadsAsync()
    {
        var downloads=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        if(Directory.Exists(downloads))await ScanAsync(downloads);else await PickAndScanAsync();
    }
    private Task AddNetworkSourceAsync(string protocol,SourceKind? kind)=>kind==null?Task.CompletedTask:ConnectSourceAsync(protocol,kind.Value);
    private async Task PickAndScanAsync()
    {
        try {var picker=new FolderPicker();picker.FileTypeFilter.Add("*");WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var folder=await picker.PickSingleFolderAsync();if(folder!=null)await ScanAsync(folder.Path);}catch(Exception ex){ShowError(ex);}
    }
    private CancellationTokenSource? batchScanCancellation;
    private void CancelScan()=>(batchScanCancellation??scanCancellation)?.Cancel();

    private async Task RefreshLibraryAsync()
    {
        if(scanCancellation!=null||batchScanCancellation!=null){Notify("已有扫描正在进行");return;}
        using var batch=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        batchScanCancellation=batch;
        try
        {
            var refreshed=0;
            foreach(var source in sources.ToArray())
            {
                if(batch.IsCancellationRequested)break;
                if(!sources.Any(x=>x.Id==source.Id))continue;
                if(await ScanSourceAsync(source,navigate:false,refresh:true,batch:batch.Token))refreshed++;
            }
            if(lifetime.IsCancellationRequested)return;
            await ReloadAsync();
            if(shutdownRunning)return;
            if(playerOverlay==null)RefreshAppearance();
            if(batch.IsCancellationRequested)Notify("读取已取消");
            else
            {
                Notify(UiStrings.Format($"已刷新 {refreshed} 个来源"));
                if(refreshed>0&&preferences.GetToggle("自动下载元数据",true))RequestScanMetadataRefresh();
            }
        }
        catch(OperationCanceledException) when(batch.IsCancellationRequested){}
        catch(Exception ex){ShowError(ex);}
        finally{batchScanCancellation=null;}
    }
    private async Task ScanAsync(string path,bool navigate=true)
    {
        var full=Path.GetFullPath(path.Trim());var id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full.ToUpperInvariant())));
        await ScanSourceAsync(new(id,Path.GetFileName(full),SourceKind.Local,full),navigate:navigate);
    }
}
