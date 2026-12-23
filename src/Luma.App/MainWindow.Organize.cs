using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json;
using Windows.Storage.Pickers;
namespace Luma.App;
public sealed partial class MainWindow
{
    private string? CollectionOf(MediaItem item)=>preferences.Collections.GetValueOrDefault(item.Id)??(preferences.GetToggle("使用 TMDB 电影系列",true)?item.Collection:null);
    private IReadOnlyList<MediaItem> Versions(MediaItem item)=>item.Kind!=MediaKind.Movie?[item]:items.Where(x=>x.Kind==MediaKind.Movie&&((item.TmdbId!=null&&x.TmdbId==item.TmdbId)||(x.OriginalTitle??x.Title)==(item.OriginalTitle??item.Title)&&x.Year==item.Year)).OrderByDescending(x=>x.Technical?.Height??0).ThenByDescending(x=>x.FileSize).ToArray();
    private void DrawNamedGroups(bool playlists)
    {
        var body=PageBody(playlists?"播放列表":"系列",IconButton("back",GoBack,"返回"));var grid=CatalogGrid();
        var groups=playlists?preferences.Playlists.Select(x=>(Name:x.Key,Media:(IReadOnlyList<MediaItem>)items.Where(i=>x.Value.Contains(i.Id)).ToArray())).ToArray():items.Where(x=>!string.IsNullOrEmpty(CollectionOf(x))).GroupBy(x=>CollectionOf(x)!).Select(x=>(Name:x.Key,Media:(IReadOnlyList<MediaItem>)x.ToArray())).ToArray();
        foreach(var group in groups.Where(x=>x.Media.Count>0))
        {
            var stack=new StackPanel{Width=155,Spacing=8};stack.Children.Add(Rounded(Art(group.Media[0]),17));((Border)stack.Children[0]).Height=232;stack.Children.Add(TextRaw(group.Name,15));stack.Children.Add(Text(UiStrings.Format($"{group.Media.Count} 个影片"),13,color:Gray));
            var button=Button(stack,()=>DrawNamedItems(group.Name,group.Media),group.Name,"#FAFAFA",0);button.Margin=new Thickness(0,0,22,22);grid.Items.Add(button);
        }
        body.Children.Add(grid);if(grid.Items.Count==0)body.Children.Add(Text(playlists?"在影片详情的菜单中添加播放列表。":"在影片详情的菜单中创建系列，或刷新 TMDB 元数据。",15,color:Gray));
    }
    private void DrawNamedItems(string name,IReadOnlyList<MediaItem> media)
    {
        pageHost.Children.Clear();var body=PageBody(name,IconButton("back",DrawPage,"返回"),true);var grid=CatalogGrid();foreach(var item in Sorted(media)){var card=Card(item);card.Margin=new Thickness(0,0,22,22);grid.Items.Add(card);}body.Children.Add(grid);
    }
    private async Task AssignGroupAsync(MediaItem item,bool playlist)
    {
        var content=new StackPanel{Spacing=12,Width=360};var names=playlist?preferences.Playlists.Keys.ToArray():preferences.Collections.Values.Concat(items.Select(x=>x.Collection).Where(x=>x!=null).Cast<string>()).Distinct().ToArray();
        var box=new AutoSuggestBox{Header=UiStrings.Content(playlist?"播放列表名称":"系列名称"),ItemsSource=names,Text=playlist?"":CollectionOf(item)??""};box.SuggestionChosen+=(_,e)=>box.Text=e.SelectedItem.ToString();content.Children.Add(box);
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=playlist?UiStrings.Get("加入播放列表"):UiStrings.Get("加入系列"),Content=UiStrings.Content(content),PrimaryButtonText=UiStrings.Get("完成"),SecondaryButtonText=UiStrings.Get("移出"),CloseButtonText=UiStrings.Get("取消")};var result=await ShowGlassDialogAsync(dialog);
        if(result==ContentDialogResult.Primary&&!string.IsNullOrWhiteSpace(box.Text))
        {var name=box.Text.Trim();if(playlist){if(!preferences.Playlists.TryGetValue(name,out var list))preferences.Playlists[name]=list=[];if(!list.Contains(item.Id))list.Add(item.Id);}else preferences.Collections[item.Id]=name;}
        else if(result==ContentDialogResult.Secondary){if(playlist)foreach(var list in preferences.Playlists.Values)list.Remove(item.Id);else preferences.Collections[item.Id]="";}
        else return;SavePreferences();Notify(playlist?"播放列表已更新":"系列已更新");
    }
    private async Task ShowVersionsAsync(MediaItem item)
    {
        var versions=Versions(item);var list=new ListView{ItemsSource=versions.Select(x=>$"{Path.GetFileName(x.Path)}\n{x.Technical?.ResolutionBadge} · {x.FileSize/1073741824.0:0.00} GB").ToArray(),SelectedIndex=versions.ToList().FindIndex(x=>x.Id==item.Id),MaxHeight=350};
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("选择影片版本"),Content=UiStrings.Content(list),PrimaryButtonText=UiStrings.Get("选择"),CloseButtonText=UiStrings.Get("取消")};if(await ShowGlassDialogAsync(dialog)==ContentDialogResult.Primary&&list.SelectedIndex>=0)OpenDetail(versions[list.SelectedIndex]);
    }
    private record LibraryBackup(int Version,IReadOnlyList<MediaItem> Media,IReadOnlyList<MediaSource> Sources,UiPreferences Preferences);
    private async Task ExportBackupAsync()
    {
        try{var picker=new FileSavePicker{SuggestedFileName="Winfuse-backup"};picker.FileTypeChoices.Add("Winfuse 备份",new List<string>{".json"});WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var file=await picker.PickSaveFileAsync();if(file==null)return;
            var backup=new LibraryBackup(1,await repository.GetAllAsync(),await repository.GetSourcesAsync(),preferences);await File.WriteAllTextAsync(file.Path,JsonSerializer.Serialize(backup,new JsonSerializerOptions{WriteIndented=true}));Notify("媒体库、观看进度和偏好已备份");
        }catch(Exception ex){ShowError(ex);}
    }
    private async Task ImportBackupAsync()
    {
        try{var picker=new FileOpenPicker();picker.FileTypeFilter.Add(".json");WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var file=await picker.PickSingleFileAsync();if(file==null)return;if(new FileInfo(file.Path).Length>50_000_000)throw new IOException("备份文件超过大小限制。");
            var backup=JsonSerializer.Deserialize<LibraryBackup>(await File.ReadAllTextAsync(file.Path));if(backup==null||backup.Version!=1||backup.Media.Count>100000||backup.Sources.Count>1000)throw new IOException("这不是有效的 Winfuse 备份。");
            await repository.UpsertAsync(backup.Media.Where(x=>!x.IsDemo));foreach(var source in backup.Sources)await repository.SaveSourceAsync(source);
            preferences.InterfaceLanguage=backup.Preferences.InterfaceLanguage;ApplyInterfaceLanguage();preferences.HomeSections=backup.Preferences.HomeSections;preferences.SectionNames=backup.Preferences.SectionNames;preferences.Toggles=backup.Preferences.Toggles;preferences.Choices=backup.Preferences.Choices;preferences.Playlists=backup.Preferences.Playlists;preferences.Collections=backup.Preferences.Collections;preferences.Watchlist=backup.Preferences.Watchlist;preferences.Ratings=backup.Preferences.Ratings;preferences.RatingSourceOrder=RatingSources.Normalize(backup.Preferences.RatingSourceOrder);SavePreferences();ApplyTheme();ApplyAccent();await ReloadAsync();DrawPage();Notify("备份已合并到媒体库，来源账号需在本机重新连接");
        }catch(Exception ex){ShowError(ex);}
    }
}
