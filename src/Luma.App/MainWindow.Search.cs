using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Luma.App;

public sealed partial class MainWindow
{
    private sealed record SearchBrowseSelection(string Category,string? Value,string Title);
    private SearchBrowseSelection? searchBrowse;
    private ScrollViewer? searchScroll;
    private double searchOffset;

    private void DrawSearch()
    {
        var root=new Grid{Background=Brush("#FAFAFA")};
        var categories=new StackPanel{Margin=new(42,0,0,0)};
        foreach(var entry in LibrarySearchPolicy.Categories)
            categories.Children.Add(SearchRow(UiStrings.Get(entry.Label),()=>OpenSearchBrowse(new(entry.Key,null,UiStrings.Get(entry.Label)))));
        var results=new StackPanel{Spacing=18};
        var content=new StackPanel{Margin=new(24,190,24,118)};content.Children.Add(categories);content.Children.Add(results);
        var scroller=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        searchScroll=scroller;root.Children.Add(scroller);libraryGlassSource=scroller;
        var large=Text("搜索",36);large.FontWeight=Microsoft.UI.Text.FontWeights.Bold;large.Margin=new(24,46,24,0);large.VerticalAlignment=VerticalAlignment.Top;large.IsHitTestVisible=false;root.Children.Add(large);
        var cover=new Border{Height=64,Background=Brush("#FAFAFA"),VerticalAlignment=VerticalAlignment.Top,Opacity=0,IsHitTestVisible=false};root.Children.Add(cover);
        var compact=Text("搜索",20);compact.FontWeight=Microsoft.UI.Text.FontWeights.Bold;compact.HorizontalAlignment=HorizontalAlignment.Center;compact.VerticalAlignment=VerticalAlignment.Top;compact.Margin=new(0,22,0,0);compact.Opacity=0;compact.IsHitTestVisible=false;root.Children.Add(compact);
        var glass=UiTheme.Glass(.24);
        var bar=new Border{Height=50,CornerRadius=new(25),Background=glass,Margin=new(24,110,24,0),VerticalAlignment=VerticalAlignment.Top};
        var layers=new Grid();var flat=new Border{Background=Brush("#EEEEEF"),CornerRadius=new(25),IsHitTestVisible=false};layers.Children.Add(flat);
        var rim=new Border{CornerRadius=new(25),Opacity=0,IsHitTestVisible=false};UiTheme.GlassRim(rim,.32);layers.Children.Add(rim);
        var field=new Grid{ColumnSpacing=9,Padding=new(18,0,14,0)};field.ColumnDefinitions.Add(new(){Width=GridLength.Auto});field.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});
        var icon=UiIcons.DrawNavigation("search",24,Ink,true);icon.VerticalAlignment=VerticalAlignment.Center;icon.IsHitTestVisible=false;field.Children.Add(icon);
        var box=new TextBox{Text=query,PlaceholderText=UiStrings.Get("搜索"),FontFamily=UiTheme.TextFont,FontSize=18,FontWeight=Microsoft.UI.Text.FontWeights.Bold,
            Background=UiTheme.Raw("#00000000"),BorderThickness=new(0),CornerRadius=new(0),Padding=new(0,8,0,8),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Stretch};
        foreach(var resource in new[]{"TextControlBackgroundFocused","TextControlBackgroundPointerOver","TextControlBorderBrushFocused","TextControlBorderBrushPointerOver","TextControlBorderBrush"})
            box.Resources[resource]=UiTheme.Raw("#00000000");
        AutomationProperties.SetName(box,UiStrings.Get("搜索媒体"));Grid.SetColumn(box,1);field.Children.Add(box);layers.Children.Add(field);bar.Child=layers;root.Children.Add(bar);pageHost.Children.Add(root);
        if(glass is PlayerGlassBrush material)bar.SizeChanged+=(_,_)=>material.SetGeometry(bar.ActualWidth,bar.ActualHeight,25);
        bar.Loaded+=(_,_)=>UiTheme.TrackGlass(bar,glass,false);
        // The capsule's empty padding and magnifier focus the same search field.
        bar.PointerPressed+=(_,_)=>box.Focus(FocusState.Pointer);
        void CollapseHeader()
        {
            var progress=Math.Clamp(scroller.VerticalOffset/64,0,1);
            large.Opacity=1-progress;large.Translation=new(0,(float)(-32*progress),0);
            compact.Opacity=cover.Opacity=progress;bar.Margin=new(24,110-52*progress,24,0);
            flat.Opacity=1-progress;rim.Opacity=progress;
            if(route=="Search")searchOffset=scroller.VerticalOffset;
        }
        scroller.ViewChanged+=(_,_)=>CollapseHeader();
        scroller.Loaded+=(_,_)=>{if(route=="Search")scroller.ChangeView(null,searchOffset,null,true);CollapseHeader();};
        var debounce=DispatcherQueue.CreateTimer();debounce.Interval=TimeSpan.FromMilliseconds(130);debounce.IsRepeating=false;
        void Render()
        {
            var empty=string.IsNullOrWhiteSpace(box.Text);categories.Visibility=empty?Visibility.Visible:Visibility.Collapsed;results.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
            results.Children.Clear();if(empty)return;
            var found=SeriesItems(items.Where(x=>LibrarySearchPolicy.MatchesText(x,box.Text))).OrderBy(x=>x.Title).ToArray();
            results.Children.Add(Text(found.Length==1?UiStrings.Get("1 个结果"):UiStrings.Format($"{found.Length} 个结果"),15,color:Gray));
            if(found.Length>0)results.Children.Add(MediaCards(found));else results.Children.Add(Text("没有匹配的影片",18,color:Gray));
        }
        void Debounced(Microsoft.UI.Dispatching.DispatcherQueueTimer sender,object args)=>Render();
        root.Unloaded+=(_,_)=>{debounce.Stop();debounce.Tick-=Debounced;};
        root.Loaded+=(_,_)=>{debounce.Tick-=Debounced;debounce.Tick+=Debounced;Render();};
        box.TextChanged+=(_,_)=>{query=box.Text;debounce.Stop();scroller.ChangeView(null,0,null,true);if(string.IsNullOrWhiteSpace(query))Render();else if(root.IsLoaded)debounce.Start();};Render();
    }

    private Button SearchRow(string title,Action action,string? detail=null)
    {
        var content=new Grid{Padding=new(0,17,24,17),MinHeight=72,BorderBrush=Brush("#D3D3D6"),BorderThickness=new(0,0,0,1)};
        content.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});content.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var label=TextRaw(title,20);label.FontWeight=Microsoft.UI.Text.FontWeights.Bold;label.VerticalAlignment=VerticalAlignment.Center;content.Children.Add(label);
        if(detail!=null){var count=TextRaw(detail,15,color:Gray);count.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(count,1);content.Children.Add(count);}
        var button=Button(content,action,title,"#FAFAFA",0);button.Background=UiTheme.Raw("#00000000");button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        return button;
    }
    private void OpenSearchBrowse(SearchBrowseSelection selection)
    {
        RememberNavigation();CacheNavigationPage();
        SwitchScene(()=>{searchBrowse=selection;route="SearchBrowse";selected=null;currentSourceId=null;CloseOverlay();DrawPage();},true);
    }
    private double? SearchRating(MediaItem item)=>preferences.Ratings.TryGetValue(item.Id,out var personal)?personal:LibrarySearchPolicy.Rating(item);
    private string SearchGroupValue(MediaItem item,string category)=>category switch
    {
        "Ratings"=>SearchRating(item) is {} rating?Math.Clamp((int)Math.Floor(rating),0,9).ToString():"?",
        "ReleaseDates"=>LibrarySearchPolicy.ReleaseYear(item)?.ToString()??"?",
        "Certifications"=>string.IsNullOrWhiteSpace(item.Certification)?"?":item.Certification,
        _=>"?"
    };
    private IEnumerable<MediaItem> SearchBrowseMedia(SearchBrowseSelection choice)
    {
        var source=items.AsEnumerable();
        return choice.Category switch
        {
            "Playlists"=>source.Where(x=>preferences.Playlists.GetValueOrDefault(choice.Value??"")?.Contains(x.Id)==true),
            "Collections"=>source.Where(x=>CollectionOf(x)==choice.Value),
            "Genres"=>source.Where(x=>LibrarySearchPolicy.Genres(x).Contains(choice.Value,StringComparer.OrdinalIgnoreCase)),
            "Ratings" or "ReleaseDates" or "Certifications"=>source.Where(x=>SearchGroupValue(x,choice.Category)==choice.Value),
            "Miniseries"=>source.Where(LibrarySearchPolicy.IsMiniseries),
            "Concerts"=>source.Where(LibrarySearchPolicy.IsConcert),
            "ShortVideos"=>source.Where(LibrarySearchPolicy.IsShort),
            "FeatureFilms"=>source.Where(x=>x.HasMetadata&&x.Kind==MediaKind.Movie&&!LibrarySearchPolicy.IsConcert(x)&&!LibrarySearchPolicy.IsShort(x)),
            _=>Filter(choice.Category)
        };
    }
    private void DrawSearchBrowse()
    {
        var choice=searchBrowse??new("Movies",null,UiStrings.Get("所有电影"));
        var body=PageBody(choice.Title,IconButton("back",GoBack,"返回"),true);
        if(choice.Value==null&&choice.Category is "Playlists" or "Collections" or "Genres" or "Ratings" or "ReleaseDates" or "Certifications")
        {
            IEnumerable<string> keys=choice.Category switch
            {
                "Playlists"=>preferences.Playlists.Keys,
                "Collections"=>items.Select(CollectionOf).Where(x=>!string.IsNullOrWhiteSpace(x)).Cast<string>().Distinct(),
                "Genres"=>items.SelectMany(LibrarySearchPolicy.Genres).Distinct(StringComparer.OrdinalIgnoreCase),
                _=>items.Select(x=>SearchGroupValue(x,choice.Category)).Distinct()
            };
            keys=choice.Category is "Ratings" or "ReleaseDates"?keys.OrderByDescending(x=>x=="?"?-1:int.Parse(x)):keys.OrderBy(x=>x);
            var rows=new StackPanel{Margin=new(42,0,0,0)};
            foreach(var key in keys)
            {
                var title=key=="?"?UiStrings.Get(choice.Category=="ReleaseDates"?"发行日期未知":choice.Category=="Certifications"?"未分级":"暂无评分"):
                    choice.Category=="Ratings"?$"{key}–{int.Parse(key)+1} / 10":key;
                var leaf=choice with{Value=key,Title=title};var count=SeriesItems(SearchBrowseMedia(leaf)).Count();
                rows.Children.Add(SearchRow(title,()=>OpenSearchBrowse(leaf),count.ToString()));
            }
            body.Children.Add(rows);if(rows.Children.Count==0)body.Children.Add(Text("暂无影片",18,color:Gray));return;
        }
        var media=SeriesItems(SearchBrowseMedia(choice));
        media=choice.Category=="Recent"?media.OrderByDescending(x=>x.AddedAt):Sorted(media);
        var list=media.ToArray();if(list.Length==0)body.Children.Add(Text("暂无影片",18,color:Gray));else body.Children.Add(MediaCards(list));
    }
    private ItemsRepeater MediaCards(IEnumerable<MediaItem> media)
    {
        var width=Math.Clamp(PageWidth*.103,122,168);
        return new ItemsRepeater{ItemsSource=media.ToArray(),ItemTemplate=new SearchCardFactory(this),
            Layout=new UniformGridLayout{MinItemWidth=width,MinItemHeight=width*1.5+64,MinColumnSpacing=22,MinRowSpacing=24},VerticalCacheLength=.5};
    }
    private sealed class SearchCardFactory(MainWindow owner):IElementFactory
    {
        public UIElement GetElement(ElementFactoryGetArgs args)=>owner.Card((MediaItem)args.Data);
        public void RecycleElement(ElementFactoryRecycleArgs args){if(args.Element is Button button)button.Content=null;}
    }
}
