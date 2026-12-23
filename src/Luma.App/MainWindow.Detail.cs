using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
namespace Luma.App;
public sealed partial class MainWindow
{
    private ScrollViewer? detailScroll;
    private Grid? detailHeader;
    private Grid? cachedDetailPage;
    private string? cachedDetailId;
    private (bool Dark,string Accent) detailAppearance;
    private Action<MediaItem>? refreshCachedDetail;
    private Action? refreshVisibleCastPortraits;
    private sealed record DetailPageCache(MediaItem Item,Grid Page,ScrollViewer Scroll,Grid Header,Action<MediaItem> Refresh,Action? Portraits,Action Rebind,int Season);
    private DetailPageCache? detachedDetailPage;
    private MediaItem? detailRenderedItem;
    private Action? rebindDetailGlass;
    private void CacheDetailForReturn()
    {
        if(detailRenderedItem!=null&&cachedDetailPage!=null&&detailScroll!=null&&detailHeader!=null&&refreshCachedDetail!=null&&rebindDetailGlass!=null)
            detachedDetailPage=new(detailRenderedItem,cachedDetailPage,detailScroll,detailHeader,refreshCachedDetail,refreshVisibleCastPortraits,rebindDetailGlass,selectedSeason);
    }
    private bool RestoreDetachedDetail(MediaItem item,double offset)
    {
        if(detachedDetailPage is not {} saved||!ReferenceEquals(saved.Item,item)||detailAppearance!=(UiTheme.Dark,Orange))return false;
        if(selected?.Id!=item.Id)RememberNavigation();
        detachedDetailPage=null;
        libraryGlass?.Dispose();libraryGlass=null;libraryGlassSource=null;detailGlass?.Dispose();detailGlass=null;
        if(saved.Page.Parent is Panel parent)parent.Children.Remove(saved.Page);
        pageHost.Children.Clear();pageHost.Children.Add(saved.Page);floatingNav.Visibility=Visibility.Collapsed;renderedLibraryRoute=null;
        selected=detailRenderedItem=item;selectedSeason=saved.Season;cachedDetailPage=saved.Page;cachedDetailId=item.Id;
        detailScroll=saved.Scroll;detailHeader=saved.Header;refreshCachedDetail=saved.Refresh;refreshVisibleCastPortraits=saved.Portraits;rebindDetailGlass=saved.Rebind;
        if(saved.Page.IsLoaded)saved.Scroll.ChangeView(null,offset,null,true);
        else
        {
            RoutedEventHandler? loaded=null;loaded=(_,_)=>{saved.Page.Loaded-=loaded;saved.Scroll.ChangeView(null,offset,null,true);};saved.Page.Loaded+=loaded;
        }
        saved.Rebind();QueueMediaPreparation(item);StartupTrace.Mark("detail-page-reused");return true;
    }
    private bool RestoreDetail(MediaItem item)
    {
        if(cachedDetailId!=item.Id||cachedDetailPage==null||!pageHost.Children.Contains(cachedDetailPage)||refreshCachedDetail==null)return false;
        // An OS appearance change while playing also invalidates the
        // hidden detail view. Rebuild on return with the scroll offsets intact.
        if(detailAppearance!=(UiTheme.Dark,Orange)){RedrawCurrentDetail(item);return true;}
        if(detailRenderedItem is {} rendered&&
            (rendered.Title!=item.Title||rendered.Overview!=item.Overview||rendered.Poster!=item.Poster||
             rendered.Backdrop!=item.Backdrop||rendered.MetadataUpdatedAt!=item.MetadataUpdatedAt||
             rendered.Technical?.ResolutionBadge!=item.Technical?.ResolutionBadge||!rendered.Ratings.SequenceEqual(item.Ratings)||
             rendered.Kind==MediaKind.Episode&&rendered.Watched!=item.Watched))
        {
            RedrawCurrentDetail(item);
            return true;
        }
        refreshCachedDetail(item);detailRenderedItem=item;return true;
    }
    private int selectedSeason = 1;
    private int visibleArtworkWarmCount;
    private int visibleArtworkWarmScheduled;
    private async Task WarmVisibleArtworkAsync(FrameworkElement card,MediaItem item)
    {
        if(visibleArtworkWarmCount>=4||visibleArtworkWarmScheduled>=16)return;
        visibleArtworkWarmScheduled++;
        await Task.Delay(200,lifetime.Token);
        if(shutdownRunning||selected!=null||!card.IsLoaded||visibleArtworkWarmCount>=4)return;
        var point=card.TransformToVisual(shell).TransformPoint(new(0,0));
        if(point.Y<0||point.Y>shell.ActualHeight||point.X<0||point.X>shell.ActualWidth)return;
        visibleArtworkWarmCount++;WarmDetailArtwork(item);
    }
    private static void WarmDetailArtwork(MediaItem item)
    {
        _=Art(item,true,priority:false);
        if(item.Logo!=null)_=ArtworkImages.Get(item.Logo,640,false);
        foreach(var member in item.Cast.Take(10))if(member.Portrait!=null)_=ArtworkImages.Get(member.Portrait,212,false);
        foreach(var rating in item.Ratings)_=BrandIcons.Draw(rating.Provider,25);
    }
    private void RedrawCurrentDetail(MediaItem item)
    {
        var scroller=cachedDetailPage==null?null:GlassDescendants(cachedDetailPage).OfType<ScrollViewer>().FirstOrDefault(x=>x.Name=="DetailEpisodes");
        DrawDetail(item,detailScroll?.VerticalOffset??0,remember:false,episodeOffset:scroller?.HorizontalOffset??0,season:selectedSeason);
    }
    private void DrawDetail(MediaItem item,double offset=0,bool remember=true,double episodeOffset=0,int? season=null,[System.Runtime.CompilerServices.CallerMemberName] string caller="")
    {
        if(StartupTrace.Enabled)StartupTrace.Mark("detail-render-request",new{caller,same=selected?.Id==item.Id,offset,episodeOffset,hasTechnical=item.Technical!=null});
        renderedLibraryRoute=null;
        if(!buildingScene)CancelSceneSlide();
        var buildClock=System.Diagnostics.Stopwatch.StartNew();
        libraryGlass?.Dispose();libraryGlass=null;libraryGlassSource=null;
        detailGlass?.Dispose();detailGlass=null;
        if(remember&&selected?.Id!=item.Id)RememberNavigation();
        if(item.Technical==null&&!item.IsDemo)_ = EnsureTechnicalAsync(item);
        selected=item;selectedSeason=season??item.Season??1;refreshVisibleCastPortraits=null;pageHost.Children.Clear();floatingNav.Visibility=Visibility.Collapsed;
        if(playerOverlay==null&&!closingPlayer&&!item.IsDemo&&Path.IsPathFullyQualified(item.Path)&&!item.Path.StartsWith(@"\\"))WarmSeekPreview(item,800);
        var page=new Grid {Background=Brush("#FAFAFA")};var canvas=new Grid();var hero=new Grid {Height=PageWidth*.60,VerticalAlignment=VerticalAlignment.Top};canvas.Children.Add(hero);var glassControls=new List<Control>();
        var heroHeight=PageWidth*.60;var art=Art(item,true);art.Height=heroHeight;art.VerticalAlignment=VerticalAlignment.Top;hero.Children.Add(art);
        var pageColor=UiTheme.Page;
        var fade=new Border {Height=heroHeight,VerticalAlignment=VerticalAlignment.Top,Background=new LinearGradientBrush {StartPoint=new(0,0),EndPoint=new(0,1),GradientStops={
            new(){Color=Color.FromArgb(0,pageColor.R,pageColor.G,pageColor.B),Offset=.40},new(){Color=Color.FromArgb(100,pageColor.R,pageColor.G,pageColor.B),Offset=.65},new(){Color=pageColor,Offset=.92},new(){Color=pageColor,Offset=1}}}};hero.Children.Add(fade);
        var content=new StackPanel {Spacing=28,Margin=new Thickness(0,PageWidth*.43,0,40)};
        // A return page may be built while the player is still full screen.
        // Recompute its hero when the original window/DPI is restored.
        page.SizeChanged+=(_,args)=>
        {
            var width=args.NewSize.Width;if(width<=0)return;
            hero.Height=art.Height=fade.Height=width*.60;
            content.Margin=new Thickness(0,width*.43,0,40);
        };
        var info=new Grid {Margin=new Thickness(42,0,42,0),ColumnSpacing=22};
        info.ColumnDefinitions.Add(new(){Width=new GridLength(.27,GridUnitType.Star)});info.ColumnDefinitions.Add(new(){Width=new GridLength(.73,GridUnitType.Star)});
        var left=new StackPanel {Spacing=16};var seriesTitle=TextRaw(item.Title,42,true);seriesTitle.MaxLines=2;if(preferences.GetChoice("显示 Logo","开启")!="关闭"&&item.Logo!=null){var logo=new Image{Source=ArtworkImages.Get(item.Logo,640),Height=92,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Left};logo.ImageFailed+=(_,_)=>{if(left.Children.Contains(logo)){left.Children.Remove(logo);left.Children.Insert(0,seriesTitle);}};left.Children.Add(logo);}else left.Children.Add(seriesTitle);
        var playLabel=Text(item.PositionSeconds>0?UiStrings.Format($"继续 {TimeSpan.FromSeconds(item.PositionSeconds):hh\\:mm\\:ss}"):"播放",18,true);
        playLabel.Name="DetailPlayLabel";playLabel.Foreground=UiTheme.TextBrush("#111111");playLabel.FontWeight=Microsoft.UI.Text.FontWeights.Medium;
        var playContent=new Grid{CornerRadius=new(28),MinHeight=52};
        if(item.PositionSeconds>0&&item.DurationSeconds>0)
        {
            var fraction=Math.Clamp(item.PositionSeconds/item.DurationSeconds.Value,0,1);
            playContent.ColumnDefinitions.Add(new(){Width=new(fraction,GridUnitType.Star)});
            playContent.ColumnDefinitions.Add(new(){Width=new(1-fraction,GridUnitType.Star)});
            playContent.Children.Add(new Border{Background=UiTheme.Raw(UiTheme.Dark?"#28FFFFFF":"#18000000"),CornerRadius=new(27,0,0,27),Margin=new(1)});
            Grid.SetColumnSpan(playLabel,2);
        }
        playContent.Children.Add(playLabel);playLabel.HorizontalAlignment=HorizontalAlignment.Center;playLabel.VerticalAlignment=VerticalAlignment.Center;
        var play=Button(playContent,AwaitUiAction(()=>OpenPlayerAsync(item)),item.PositionSeconds>0?"继续播放":"播放");play.HorizontalAlignment=HorizontalAlignment.Stretch;play.Height=52;play.HorizontalContentAlignment=HorizontalAlignment.Stretch;UiTheme.ApplyGlass(play,28);glassControls.Add(play);left.Children.Add(play);if(Versions(item).Count>1)left.Children.Add(Action(UiStrings.Format($"{Versions(item).Count} 个版本"),AwaitUiAction(()=>ShowVersionsAsync(item))));
        var controls=new Grid {ColumnSpacing=8};for(int i=0;i<5;i++)controls.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        Button? watchedButton=null;
        int index=0; foreach(var (icon,name,run) in new (string,string,Action)[]{
            (item.Watched?"eyeSlash":"eye",item.Watched?"标记未观看":"标记已观看",()=>_ = UpdateItemAsync(item.Id,x=>x with{Watched=!x.Watched},true)),
            ("download","保存影片副本",()=>_ = DownloadMediaAsync(item)),
            ("bookmark",preferences.Watchlist.Contains(item.Id)?"移出正在观看列表":"加入到正在观看列表",()=>ToggleWatchlist(item)),
            ("trailer","预告片",()=>ShowTrailer(item)),("star","评分",()=>_ = RateAsync(item))}) {
                var b=Button(UiIcons.DrawDetailAction(icon,28,icon=="bookmark"&&preferences.Watchlist.Contains(item.Id)?Orange:Ink),run,name);b.Height=44;b.HorizontalAlignment=HorizontalAlignment.Stretch;UiTheme.ApplyGlass(b,22);glassControls.Add(b);if(index==0)watchedButton=b;Grid.SetColumn(b,index++);controls.Children.Add(b);
            }left.Children.Add(controls);info.Children.Add(left);
        var right=new StackPanel {Spacing=10,VerticalAlignment=VerticalAlignment.Bottom};
        right.Children.Add(TextRaw(item.Kind==MediaKind.Episode?UiStrings.Format($"第 {item.Season} 季 · 第 {item.Episode} 集 - {item.EpisodeTitle??item.Title}"):item.Title,22,true));
        var hide=SpoilerPolicy.Conceal(item,preferences.GetToggle("隐藏剧透",false));
        if(hide) {
            var concealed=new StackPanel{Spacing=7};for(int i=0;i<2;i++)concealed.Children.Add(new Border{Height=13,CornerRadius=new CornerRadius(7),Background=Brush("#D3D3D6"),Margin=new Thickness(0,0,i==1?80:0,0)});
            var reveal=Button(concealed,()=>_ = NoticeAsync("剧情简介",item.Overview,true),"临时显示剧情", "#00000000",0);ToolTipService.SetToolTip(reveal,UiStrings.Content("显示剧情简介"));reveal.Name="ConcealedSynopsis";reveal.Padding=new(0);reveal.HorizontalAlignment=HorizontalAlignment.Stretch;reveal.HorizontalContentAlignment=HorizontalAlignment.Stretch;right.Children.Add(reveal);
        } else {
            var summary=new Grid();var overview=TextRaw(item.Overview,16);overview.MaxLines=2;overview.TextTrimming=TextTrimming.CharacterEllipsis;overview.Padding=new(2,1,52,2);summary.Children.Add(overview);
            var more=Button(Text("更多",14,color:Gray),()=>_ = NoticeAsync("剧情简介",item.Overview,true),"展开剧情简介","#00000000",0);more.Padding=new Thickness(0);more.Width=48;more.Height=24;more.HorizontalAlignment=HorizontalAlignment.Right;more.VerticalAlignment=VerticalAlignment.Bottom;summary.Children.Add(more);right.Children.Add(summary);
        }
        var metadata=new FlowPanel{Spacing=12};
        foreach(var value in new[]{item.DurationSeconds>0?UiStrings.Format($"{item.DurationSeconds/60:0} 分钟"):null,item.ReleaseDate??item.Year?.ToString(),item.Certification,item.Technical?.ResolutionBadge,item.Genre}.Where(x=>!string.IsNullOrWhiteSpace(x)))
        {
            var label=TextRaw(value!,17,color:"#56565B");label.VerticalAlignment=VerticalAlignment.Center;
            if(value==item.Certification)metadata.Children.Add(new Border{Child=label,BorderBrush=Brush("#56565B"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(3),Padding=new Thickness(3,0,3,0),VerticalAlignment=VerticalAlignment.Center});
            else metadata.Children.Add(label);
        }
        right.Children.Add(metadata);
        if(preferences.GetChoice("显示外部评分","开启")!="关闭")right.Children.Add(new Border{Name="DetailRatings",Child=RatingRow(item)});
        else if(preferences.RatingSourceOrder.Contains("personal")&&preferences.Ratings.TryGetValue(item.Id,out var localRating))right.Children.Add(Text($"★  {localRating}/10",17,true,Orange));
        Grid.SetColumn(right,1);info.Children.Add(right);content.Children.Add(info);
        if(item.HasMetadata&&item.Kind==MediaKind.Episode) BuildEpisodes(item,content,episodeOffset);
        else if(item.HasMetadata){var section=new StackPanel{Margin=new Thickness(42,0,42,0),Spacing=14};AddSection(UiStrings.Get("更多电影"),items.Where(x=>x.HasMetadata&&x.Kind==MediaKind.Movie&&x.Id!=item.Id),"Movies",section);content.Children.Add(section);}
        BuildCast(item,content);
        var file=new StackPanel{Spacing=8,Margin=new Thickness(42,0,42,0)};
        file.Children.Add(TextRaw(UiStrings.Format($"在 {sources.FirstOrDefault(x=>x.Id==item.SourceId)?.Name??UiStrings.Get("本地文件")} 上"),15,color:Gray));
        file.Children.Add(TextRaw(Path.GetFileName(item.Path),14,color:Gray));
        var tech=item.Technical;
        if(tech!=null)
        {
            var primaryAudio=tech.Audio.OrderByDescending(x=>AudioQuality(x.Format)).ThenByDescending(x=>x.Channels).FirstOrDefault();
            var summary=string.Join("    ",new[]{$"{tech.FileSize/1073741824.0:0.00} GB",tech.VideoCodec,tech.ResolutionBadge.Length>0?$"({tech.ResolutionBadge})":tech.Resolution,primaryAudio==null?null:$"{primaryAudio.Format} {primaryAudio.Channels}"}.Where(x=>!string.IsNullOrWhiteSpace(x)));
            var summaryText=Text(summary,14,color:Gray);ToolTipService.SetToolTip(summaryText,UiStrings.Content("音轨概览；完整音轨和字幕信息见下方详情"));file.Children.Add(summaryText);
            file.Children.Add(Text(string.Join("    ",new[]{tech.BitRate>0?$"{tech.BitRate/1000000.0:0.0} Mbps":null,tech.FrameRate>0?$"{tech.FrameRate:0.###} fps":null,tech.Hdr,tech.BitDepth>0?$"{tech.BitDepth}-bit":null}.Where(x=>!string.IsNullOrWhiteSpace(x))),14,color:Gray));
            var infoButton=Action(UiStrings.Format($"媒体信息 · {tech.Audio.Count} 条音轨 · {tech.Subtitles.Count} 条字幕"),AwaitUiAction(()=>ShowTechnicalAsync(item)),color:Gray,background:"#FAFAFA");infoButton.Padding=new Thickness(0,5,0,5);infoButton.HorizontalAlignment=HorizontalAlignment.Left;file.Children.Add(infoButton);
        }
        else file.Children.Add(Text($"{item.FileSize/1073741824.0:0.00} GB",14,color:Gray));
        content.Children.Add(file);
        canvas.Children.Add(content);detailScroll=new ScrollViewer {Content=canvas,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};page.Children.Add(detailScroll);
        detailHeader=new Grid {Height=98,VerticalAlignment=VerticalAlignment.Top,Padding=new Thickness(18,42,18,12)};
        var back=Button(UiIcons.DrawDetailAction("back",26,Ink),GoBack,"返回媒体库");back.Width=back.Height=44;back.HorizontalContentAlignment=HorizontalAlignment.Center;back.VerticalContentAlignment=VerticalAlignment.Center;UiTheme.ApplyGlass(back,22);glassControls.Add(back);back.HorizontalAlignment=HorizontalAlignment.Left;detailHeader.Children.Add(back);
        var moreButton=Button(UiIcons.DrawDetailAction("more",26,Ink),()=>ShowDetailMenu(item),"影片更多选项");moreButton.Width=moreButton.Height=44;UiTheme.ApplyGlass(moreButton,22);glassControls.Add(moreButton);moreButton.HorizontalAlignment=HorizontalAlignment.Right;detailHeader.Children.Add(moreButton);page.Children.Add(detailHeader);pageHost.Children.Add(page);
        RestoreDetailGlass(page,hero,detailScroll,art,glassControls);
        cachedDetailPage=page;cachedDetailId=item.Id;detailAppearance=(UiTheme.Dark,Orange);
        var pageScroll=detailScroll;detailRenderedItem=item;rebindDetailGlass=()=>RestoreDetailGlass(page,hero,pageScroll,art,glassControls);
        QueueMediaPreparation(item);
        refreshCachedDetail=current=>
        {
            var watchedChanged=item.Watched!=current.Watched;item=current;
            playLabel.Text=item.PositionSeconds>0?UiStrings.Format($"继续 {TimeSpan.FromSeconds(item.PositionSeconds):hh\\:mm\\:ss}"):UiStrings.Get("播放");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(play,item.PositionSeconds>0?UiStrings.Get("继续播放"):UiStrings.Get("播放"));
            playContent.Children.Clear();playContent.ColumnDefinitions.Clear();Grid.SetColumnSpan(playLabel,1);
            if(item.PositionSeconds>0&&item.DurationSeconds>0)
            {
                var fraction=Math.Clamp(item.PositionSeconds/item.DurationSeconds.Value,0,1);
                playContent.ColumnDefinitions.Add(new(){Width=new(fraction,GridUnitType.Star)});playContent.ColumnDefinitions.Add(new(){Width=new(1-fraction,GridUnitType.Star)});
                playContent.Children.Add(new Border{Background=UiTheme.Raw(UiTheme.Dark?"#28FFFFFF":"#18000000"),CornerRadius=new(27,0,0,27),Margin=new(1)});Grid.SetColumnSpan(playLabel,2);
            }
            playContent.Children.Add(playLabel);
            if(watchedChanged&&watchedButton!=null){watchedButton.Content=UiIcons.DrawDetailAction(item.Watched?"eyeSlash":"eye",28,Ink);Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(watchedButton,item.Watched?UiStrings.Get("标记未观看"):UiStrings.Get("标记已观看"));}
            RestoreDetailGlass(page,hero,detailScroll!,art,glassControls);
        };
        if(offset>0)RestoreScrollOnce(pageScroll,null,offset);
        StartupTrace.RecordDuration("detail-page-built",buildClock.Elapsed.TotalMilliseconds);
    }
    private static void RestoreScrollOnce(ScrollViewer view,double? horizontal,double? vertical)
    {
        void Restore(object sender,RoutedEventArgs args)
        {
            view.Loaded-=Restore;
            view.ChangeView(horizontal,vertical,null,true);
        }
        view.Loaded+=Restore;
    }
    private void RestoreDetailGlass(Grid page,Grid hero,ScrollViewer scroll,Image art,List<Control> controls)
    {
        if(closingPlayer||buildingScene){_ = RestoreDetailGlassAfterTransitionAsync(page,hero,scroll,art,controls);return;}
        BindDetailGlass(page,hero,scroll,art,controls);
    }
    private async Task RestoreDetailGlassAfterTransitionAsync(Grid page,Grid hero,ScrollViewer scroll,Image art,List<Control> controls)
    {
        // SwitchScene / ClosePlayer set sceneSlide after building the page.
        // Do not queue RenderTargetBitmap GPU readbacks during that transition.
        await Task.Yield();await sceneSlide;
        if(shutdownRunning||playerOverlay!=null||!ReferenceEquals(cachedDetailPage,page)||!pageHost.Children.Contains(page))return;
        BindDetailGlass(page,hero,scroll,art,controls);
    }
    private void BindDetailGlass(Grid page,Grid hero,ScrollViewer scroll,Image art,List<Control> controls)
    {
        detailGlass??=new DetailGlassBackdrop(page,hero,scroll,art,controls);detailGlass.Refresh();
        // Dynamic menus are outside pageHost. Capture the page below them,
        // including its text, instead of leaving them on a blur-only fallback.
        libraryGlass??=new LibraryGlassBackdrop(pageHost,[]){CaptureDeferred=()=>!sceneSlide.IsCompleted||closingPlayer};
        foreach(var (host,brush) in UiTheme.LoadedGlassHosts)libraryGlass.Add(host,brush);
    }
    private static int AudioQuality(string format)=>format.Contains("Atmos")?6:format.Contains("DTS:X")?5:format.Contains("TrueHD")||format.Contains("DTS-HD")?4:format.Contains("PCM")||format.Contains("FLAC")?3:format.Contains("DTS")?2:1;
    private async Task ShowTechnicalAsync(MediaItem item)
    {
        if(item.Technical is not { } tech)return;
        var text=UiStrings.Format($"{tech.VideoCodec} · {tech.Resolution} · {tech.BitDepth}-bit\n{tech.FrameRate:0.###} fps · {tech.BitRate/1000000.0:0.0} Mbps\n{tech.Hdr} · {tech.ColorSpace}\n\n音轨\n")+
            string.Join("\n",tech.Audio.Select((x,i)=>$"{i+1}. {x.Format} {x.Channels} · {x.Language} {x.Title}"))+UiStrings.Get("\n\n字幕\n")+
            (tech.Subtitles.Count==0?UiStrings.Get("无内嵌字幕"):string.Join("\n",tech.Subtitles.Select((x,i)=>$"{i+1}. {x.Format} · {x.Language} {x.Title}")));
        await NoticeAsync("媒体信息",text);
    }
    private void BuildEpisodes(MediaItem current,StackPanel target,double episodeOffset=0)
    {
        var episodes=items.Where(x=>x.Kind==MediaKind.Episode&&x.Title.Equals(current.Title,StringComparison.OrdinalIgnoreCase)).OrderBy(x=>x.Season).ThenBy(x=>x.Episode).ToList();
        var section=new StackPanel{Spacing=14};var selector=new ComboBox {ItemsSource=episodes.Select(x=>x.Season??1).Distinct().Select(x=>UiStrings.Format($"第 {x} 季")).ToList(),SelectedItem=UiStrings.Format($"第 {selectedSeason} 季"),Background=Brush("#FAFAFA"),BorderThickness=new Thickness(0),FontSize=20,FontWeight=Microsoft.UI.Text.FontWeights.Normal,Margin=new Thickness(42,0,0,0)};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(selector,UiStrings.Get("选择季"));section.Children.Add(selector);
        var row=Row(20);row.Margin=new Thickness(42,0,42,0);
        var episodeScroll=new ScrollViewer{Name="DetailEpisodes",Content=row,HorizontalScrollMode=ScrollMode.Enabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollMode=ScrollMode.Disabled,Padding=new Thickness(0,4,0,8)};
        void Render() {
            row.Children.Clear();
            foreach(var episode in episodes.Where(x=>(x.Season??1)==selectedSeason)) {
                var width=Math.Clamp(PageWidth*.24,260,390);var visual=new StackPanel{Width=width,Spacing=8};
                // The picture and marker share one rounded clip. Selection is
                // drawn over it, so selecting never insets or resizes the art.
                var image=new Grid{Name="EpisodeArtwork",Height=width*.5625,CornerRadius=new(17),Background=Brush("#EEEEEF")};
                var selectedEpisode=episode.Id==current.Id;var inset=selectedEpisode?3:0;image.Background=Brush(selectedEpisode?Orange:"#EEEEEF");
                if(selectedEpisode)image.Children.Add(new Border{Name="EpisodeSelectionOutline",Background=Brush(Orange),IsHitTestVisible=false});
                var picture=new Grid{CornerRadius=new(17-inset),Margin=new(inset),Background=Brush("#EEEEEF")};
                var episodeArt=Art(episode,true,preferences.GetToggle("隐藏剧透",false)&&!episode.Watched,true);episodeArt.Margin=new(-inset);
                picture.Children.Add(episodeArt);image.Children.Add(picture);
                if(!episode.Watched&&preferences.GetChoice("观看状态指示器","开启")!="关闭")image.Children.Add(CornerMarker());
                Shadow(image,14);visual.Children.Add(image);visual.Children.Add(TextRaw($"{episode.Episode}. {episode.EpisodeTitle??episode.Title}",15,true));
                var b=Button(visual,()=>SelectDetailEpisode(episode,detailScroll?.VerticalOffset??0,episodeScroll.HorizontalOffset),UiStrings.Format($"第 {episode.Episode} 集：{episode.EpisodeTitle??episode.Title}"),"#FAFAFA",0);row.Children.Add(b);
            }
        }
        var seasons=episodes.Select(x=>x.Season??1).Distinct().ToArray();
        selector.SelectionChanged+=(_,_)=>{if(selector.SelectedIndex>=0&&selector.SelectedIndex<seasons.Length){selectedSeason=seasons[selector.SelectedIndex];Render();episodeScroll.ChangeView(0,null,null,true);}};Render();
        if(episodeOffset>0)RestoreScrollOnce(episodeScroll,episodeOffset,null);
        section.Children.Add(episodeScroll);target.Children.Add(section);
    }
    private void SelectDetailEpisode(MediaItem episode,double offset,double episodeOffset)
    {
        if(playerOverlay!=null||openingPlayer||closingPlayer||selected?.Id==episode.Id)return;
        detachedDetailPage=null;
        var current=items.FirstOrDefault(x=>x.Id==episode.Id);
        if(current==null)return;
        DrawDetail(current,offset,remember:false,episodeOffset:episodeOffset);
        StartupTrace.Mark("detail-episode-selected-in-place");
    }
    private void BuildCast(MediaItem item,StackPanel target)
    {
        var section=new StackPanel{Spacing=14,Margin=new Thickness(42,0,0,0)};section.Children.Add(Text("演职员",22,true));
        if(item.Cast.Count==0)return;
        var factory=new CastElementFactory(shell,()=>!shutdownRunning&&!openingPlayer&&!closingPlayer&&playerOverlay==null&&finishSceneSlide==null);
        refreshVisibleCastPortraits=factory.Refresh;
        var row=new ItemsRepeater{ItemsSource=item.Cast.ToArray(),ItemTemplate=factory,
            Layout=new StackLayout{Orientation=Orientation.Horizontal,Spacing=18},HorizontalCacheLength=.5,VerticalCacheLength=0};
        section.Children.Add(new ScrollViewer{Content=row,HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,HorizontalScrollMode=ScrollMode.Enabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollMode=ScrollMode.Disabled});target.Children.Add(section);
    }
    private sealed class CastElementFactory(FrameworkElement viewport,Func<bool> mayLoad) : IElementFactory
    {
        private readonly Dictionary<StackPanel,(Image image,string portrait)> portraits=[];
        public void Refresh()
        {
            if(!mayLoad()||!viewport.IsLoaded)return;
            foreach(var (person,entry) in portraits)
            {
                if(entry.image.Source!=null||!person.IsLoaded)continue;
                var point=person.TransformToVisual(viewport).TransformPoint(new(0,0));
                if(point.Y+person.ActualHeight<=0||point.Y>=viewport.ActualHeight||point.X+person.ActualWidth<=0||point.X>=viewport.ActualWidth)continue;
                entry.image.Source=ArtworkImages.Get(entry.portrait,212);
                StartupTrace.Mark("cast-portrait-visible");
            }
        }
        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var member=(CastMember)args.Data;
            var person=new StackPanel{Width=106,Spacing=7};
            if(member.Portrait!=null)
            {
                var image=new Image{Stretch=Stretch.UniformToFill};
                person.Children.Add(new Border{Width=106,Height=106,CornerRadius=new CornerRadius(18),Child=image});
                portraits[person]=(image,member.Portrait);
                person.Loaded+=(_,_)=>Refresh();
                person.EffectiveViewportChanged+=(_,_)=>Refresh();
            }
            var name=TextRaw(member.Name,14);name.TextAlignment=TextAlignment.Center;person.Children.Add(name);
            var role=TextRaw(member.Role=="导演"?UiStrings.Get("导演"):member.Role,13,color:Gray);role.TextAlignment=TextAlignment.Center;person.Children.Add(role);
            StartupTrace.Mark("cast-element-realized");return person;
        }
        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if(args.Element is StackPanel person){portraits.Remove(person);person.Children.Clear();}
        }
    }
    private void ToggleWatchlist(MediaItem item)
    { if(!preferences.Watchlist.Remove(item.Id))preferences.Watchlist.Add(item.Id);SavePreferences();if(selected?.Id==item.Id)RedrawCurrentDetail(selected); }
    private void ShowTrailer(MediaItem item) {if(item.TrailerUrl!=null)_ = Windows.System.Launcher.LaunchUriAsync(new Uri(item.TrailerUrl));else _ = NoticeAsync("预告片","暂无预告片");}
    private void ShowDetailMenu(MediaItem item)=>ShowMenu([
        ("sync","循环播放",()=>{preferences.Toggles["循环播放"]=!preferences.GetToggle("循环播放",false);SavePreferences();Notify(preferences.GetToggle("循环播放",false)?"已启用循环播放":"已关闭循环播放");}),
        ("shuffle","随机播放",()=>{var choices=items.Where(x=>x.Kind==item.Kind).ToArray();if(choices.Length>0)DrawDetail(choices[Random.Shared.Next(choices.Length)]);}),
        ("trailer","预告片",()=>ShowTrailer(item)),
        ("eye","标记为…",()=>ShowMenu([("eyeSlash","已观看",()=>_ = UpdateItemAsync(item.Id,x=>x with{Watched=true},true)),("eye","未观看",()=>_ = UpdateItemAsync(item.Id,x=>x with{Watched=false},true))])),
        ("bookmark",preferences.Watchlist.Contains(item.Id)?"移出正在观看列表":"加入到正在观看列表",()=>ToggleWatchlist(item)),
        ("playlist","播放列表",()=>_ = AssignGroupAsync(item,true)),
        ("versions","系列",()=>_ = AssignGroupAsync(item,false)),
        ("refresh","刷新元数据",()=>_ = RefreshMetadataAsync(true)),("star","评分",()=>_ = RateAsync(item)),("pencil","编辑元数据",()=>_ = EditMetadataAsync(item)),
        ("share","分享",()=>_ = ShareMediaAsync(item))
    ],300);
    private async Task RateAsync(MediaItem item,bool detail=true)
    {
        var rating=new Slider {Minimum=1,Maximum=10,StepFrequency=1,Value=preferences.Ratings.GetValueOrDefault(item.Id,7),Width=300};
        var dialog=new ContentDialog {XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("评分（本地）"),Content=UiStrings.Content(rating),PrimaryButtonText=UiStrings.Get("完成"),CloseButtonText=UiStrings.Get("取消")};
        if(await ShowGlassDialogAsync(dialog)==ContentDialogResult.Primary){preferences.Ratings[item.Id]=(int)rating.Value;SavePreferences();if(detail&&selected?.Id==item.Id)RedrawCurrentDetail(selected);else if(selected==null)DrawPage();}
    }
    private async Task EditMetadataAsync(MediaItem item,bool detail=true)
    {
        var content=new StackPanel{Spacing=14};var title=new TextBox{Header=UiStrings.Content("片名"),Text=item.Title};var overview=new TextBox{Header=UiStrings.Content("剧情简介"),Text=item.Overview,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=140};content.Children.Add(title);content.Children.Add(overview);
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("编辑元数据"),Content=UiStrings.Content(content),PrimaryButtonText=UiStrings.Get("完成"),CloseButtonText=UiStrings.Get("取消")};
        if(item.EditedTitle!=null||item.EditedOverview!=null)dialog.SecondaryButtonText=UiStrings.Get("恢复自动更新");
        var result=await ShowGlassDialogAsync(dialog);
        if(result==ContentDialogResult.Secondary)
        {
            await UpdateItemAsync(item.Id,x=>x with{EditedTitle=null,EditedOverview=null,MetadataUpdatedAt=null},detail);
            await RefreshMetadataAsync(false,preferences.GetToggle("自动下载元数据",true));
            return;
        }
        if(result!=ContentDialogResult.Primary||string.IsNullOrWhiteSpace(title.Text))return;
        // Read XAML values on the dispatcher before handing the edit to SQLite.
        var name=title.Text.Trim();var description=overview.Text;
        if(name==item.Title&&description==item.Overview)return;
        await UpdateItemAsync(item.Id,x=>x with
        {
            Title=name==item.Title?x.Title:name,EditedTitle=name==item.Title?x.EditedTitle:name,
            Overview=description==item.Overview?x.Overview:description,EditedOverview=description==item.Overview?x.EditedOverview:description
        },detail);
    }
}
