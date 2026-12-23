using Luma.Infrastructure;
using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials;

namespace Luma.App;

public sealed partial class MainWindow
{
    private CancellationTokenSource? subtitleSearchCancellation;
    private OpenSubtitlesService? subtitleService;
    private readonly HttpClient subtitleApi = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    private readonly HttpClient subtitleFiles = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly (string Code,string Name)[] SubtitleLanguages = [("original","原始语言"),("zh-cn","简体中文"),("zh-tw","繁体中文"),("en","英语"),("ja","日语"),("ko","韩语"),("fr","法语"),("de","德语"),("es","西班牙语")];
    private static string SubtitleSecret(string name)
    {
        try { var entry=new PasswordVault().Retrieve("Winfuse.Subtitles",name);entry.RetrievePassword();return entry.Password; }
        catch(System.Runtime.InteropServices.COMException){return name=="ApiKey"?AppServiceKeys.Get("OpenSubtitles"):"";}
    }
    private OpenSubtitlesService SubtitleService => subtitleService ??= new(subtitleApi,subtitleFiles,new(SubtitleSecret("ApiKey"),SubtitleSecret("Username"),SubtitleSecret("Password")));
    private void CancelSubtitleSearch(){subtitleSearchCancellation?.Cancel();subtitleSearchCancellation?.Dispose();subtitleSearchCancellation=null;}

    private async Task ConfigureSubtitlesAsync()
    {
        var fields=new StackPanel{Spacing=12,Width=400};
        fields.Children.Add(Text("字幕搜索已集成。可登录自己的 OpenSubtitles.com 账号使用对应的下载额度。",14));
        var username=new TextBox{Header=UiStrings.Content("用户名"),Text=SubtitleSecret("Username"),FontFamily=UiTheme.TextFont};fields.Children.Add(username);
        var password=new PasswordBox{Header=UiStrings.Content("密码"),Password=SubtitleSecret("Password"),FontFamily=UiTheme.TextFont};fields.Children.Add(password);
        var website=Action("打开 OpenSubtitles.com",()=>_ = Windows.System.Launcher.LaunchUriAsync(new Uri("https://www.opensubtitles.com/en/consumers")));fields.Children.Add(website);
        var dialog=new ContentDialog{Title=UiStrings.Get("OpenSubtitles 账号"),XamlRoot=shell.XamlRoot,RequestedTheme=playerOverlay!=null?ElementTheme.Dark:shell.RequestedTheme,FontFamily=UiTheme.TextFont,Content=UiStrings.Content(fields),PrimaryButtonText=UiStrings.Get("保存"),CloseButtonText=UiStrings.Get("取消")};
        if(await ShowGlassDialogAsync(dialog)!=ContentDialogResult.Primary)return;
        var vault=new PasswordVault();foreach(var pair in new[]{("Username",username.Text.Trim()),("Password",password.Password)})
        {
            try{vault.Remove(vault.Retrieve("Winfuse.Subtitles",pair.Item1));}catch(System.Runtime.InteropServices.COMException){}
            if(pair.Item2.Length>0)vault.Add(new("Winfuse.Subtitles",pair.Item1,pair.Item2));
        }
        subtitleService=null;
    }

    private void ShowSubtitleSearch()
    {
        finishPlayerPageTransition?.Invoke();CancelSubtitleSearch();ClosePlayerMenu();if(playerOverlay==null||selected==null)return;
        var previous=playerAdvanced;playerAdvancedBack=()=>ShowPlayerAdvanced("字幕",true);advancedTab="字幕";playerDialog=true;if(playerChrome!=null)playerChrome.Visibility=Visibility.Collapsed;
        var page=new Grid{Name="SubtitleSearch",Background=UiTheme.Raw("#000000"),RequestedTheme=ElementTheme.Dark};playerAdvanced=page;
        page.RowDefinitions.Add(new(){Height=new(86)});page.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        var underlay=AdvancedUnderlay(page);
        var header=new Grid();var back=PlayerGlass(PlayerIcon("back",()=>ShowPlayerAdvanced("字幕",true),"返回字幕选项",54,29));back.HorizontalAlignment=HorizontalAlignment.Left;back.VerticalAlignment=VerticalAlignment.Center;back.Margin=new(30,0,0,0);page.Children.Add(back);
        var title=PlayerText("OpenSubtitles",25);title.HorizontalAlignment=HorizontalAlignment.Center;title.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(title);underlay.Children.Add(header);
        var rows=new StackPanel{Margin=new(0,0,0,115)};
        var fileName=Path.GetFileName(selected.Path);if(Uri.TryCreate(selected.Path,UriKind.Absolute,out var mediaUri)&&!mediaUri.IsFile)fileName=Uri.UnescapeDataString(Path.GetFileName(mediaUri.AbsolutePath));
        var file=PlayerTextRaw(fileName,22,"#939399");file.TextTrimming=TextTrimming.CharacterEllipsis;file.MaxLines=1;file.HorizontalAlignment=HorizontalAlignment.Center;
        rows.Children.Add(new Border{MinHeight=98,Padding=new(36,22,36,22),BorderBrush=UiTheme.Raw("#29292D"),BorderThickness=new(0,0,0,1),Child=file});
        const double inset=36;var language=preferences.GetChoice("在线字幕语言","original");var searchLanguage=PlaybackLanguages.Online(language,selected.OriginalLanguage);
        var languageName=SubtitleLanguages.FirstOrDefault(x=>x.Code==language).Name??language;languageName=UiStrings.Get(languageName);
        if(language=="original")languageName+="（"+UiStrings.Get(SubtitleLanguages.FirstOrDefault(x=>x.Code==searchLanguage).Name??searchLanguage)+"）";
        var languageRow=new Grid{MinHeight=76,Padding=new(inset,16,inset,16),ColumnSpacing=15,BorderBrush=UiTheme.Raw("#353539"),BorderThickness=new(0,0,0,1)};languageRow.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});languageRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});languageRow.ColumnDefinitions.Add(new(){Width=new(16)});
        var label=PlayerText("语言",22);label.VerticalAlignment=VerticalAlignment.Center;languageRow.Children.Add(label);var value=PlayerText(languageName,21,"#939399");value.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(value,1);languageRow.Children.Add(value);var arrow=UiIcons.DrawPlayback("chevron",17,"#727277");arrow.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(arrow,2);languageRow.Children.Add(arrow);
        var choose=Button(languageRow,()=>ShowPlayerMenu("语言",SubtitleLanguages.Select(option=>(option.Name,option.Code==language?"check":"",(Action)(()=>{preferences.Choices["在线字幕语言"]=option.Code;SavePreferences();ShowSubtitleSearch();})))),"选择在线字幕语言","#00000000",0);choose.HorizontalAlignment=HorizontalAlignment.Stretch;choose.HorizontalContentAlignment=HorizontalAlignment.Stretch;rows.Children.Add(choose);
        var results=new StackPanel{Margin=new(inset,24,inset,0)};var caption=PlayerText("可用字幕",16,"#727277");caption.Margin=new(0,8,0,14);results.Children.Add(caption);var status=PlayerText("正在查找字幕…",18,"#939399");results.Children.Add(status);rows.Children.Add(results);
        var scroll=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Grid.SetRow(scroll,1);underlay.Children.Add(scroll);var dock=BuildPlayerTabs("字幕");dock.Name="PlayerSettingsTabs";Grid.SetRow(dock,1);page.Children.Add(dock);
        PresentPlayerPage(page,previous,previous?.Name!="PlayerSelectionPage",previous?.Name!="SubtitleSearch");
        if(StartupTrace.LocalQa){status.Text="Local UI regression; network search is not submitted.";return;}
        if(SubtitleSecret("ApiKey").Length==0)
        {
            status.Text=UiStrings.Get("此构建未包含在线字幕服务配置，请使用正式发布版。");
            results.Children.Add(SubtitleSearchButton("载入本地字幕文件…",null,AwaitUiAction(()=>LoadPlayerSubtitleAsync())));return;
        }
        subtitleSearchCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);_ = SearchSubtitlesAsync(page,results,status,searchLanguage,subtitleSearchCancellation.Token);
    }

    private Button SubtitleSearchButton(string name,string? detail,Action action)
    {
        var content=new StackPanel{Spacing=3,Padding=new(0,14,0,16),MinHeight=72};content.Children.Add(PlayerText(name,22));if(detail!=null)content.Children.Add(PlayerText(detail,18,"#939399"));
        var button=Button(content,action,name,"#00000000",0);button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;button.BorderBrush=UiTheme.Raw("#353539");button.BorderThickness=new(0,0,0,1);return button;
    }
    private async Task SearchSubtitlesAsync(Grid page,StackPanel results,TextBlock status,string language,CancellationToken ct)
    {
        try
        {
            var found=await SubtitleService.SearchAsync(selected!,language,ct);ct.ThrowIfCancellationRequested();if(!ReferenceEquals(page,playerAdvanced))return;
            if(found.Count==0){status.Text=UiStrings.Get("没有找到该语言的字幕。");results.Children.Add(SubtitleSearchButton("重新查找",null,ShowSubtitleSearch));}
            else{results.Children.Remove(status);foreach(var result in found){var current=result;var detail=UiStrings.Format($"{result.Downloads:N0} 次下载")+(result.HearingImpaired?" · 听障字幕":"");results.Children.Add(SubtitleSearchButton(result.FileName,detail,()=>_ = DownloadSubtitleAsync(current,page,results,ct)));}}
            results.Children.Add(SubtitleSearchButton("载入本地字幕文件…",null,AwaitUiAction(()=>LoadPlayerSubtitleAsync())));
        }
        catch(OperationCanceledException){if(!ct.IsCancellationRequested&&ReferenceEquals(page,playerAdvanced))SubtitleSearchFailure(results,status,"字幕查找超时，请重试。");}
        catch(Exception ex) when(ex is HttpRequestException or IOException or System.Text.Json.JsonException or InvalidOperationException){if(ReferenceEquals(page,playerAdvanced))SubtitleSearchFailure(results,status,ex is HttpRequestException or InvalidOperationException?ex.Message:"字幕服务暂时无法返回结果。");}
    }
    private void SubtitleSearchFailure(StackPanel results,TextBlock status,string message)
    {
        status.Text=UiStrings.Get(message);results.Children.Add(SubtitleSearchButton("重试",null,ShowSubtitleSearch));results.Children.Add(SubtitleSearchButton("字幕账号",null,AwaitUiAction(async()=>{await ConfigureSubtitlesAsync();ShowSubtitleSearch();})));results.Children.Add(SubtitleSearchButton("载入本地字幕文件…",null,AwaitUiAction(()=>LoadPlayerSubtitleAsync())));
    }
    private async Task DownloadSubtitleAsync(SubtitleResult result,Grid page,StackPanel results,CancellationToken ct)
    {
        if(!ReferenceEquals(page,playerAdvanced)||!results.IsHitTestVisible)return;results.IsHitTestVisible=false;
        var status=PlayerText("正在下载字幕…",16,"#939399");results.Children.Insert(1,status);
        try
        {
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","subtitles");var path=await SubtitleService.DownloadAsync(result,folder,ct);ct.ThrowIfCancellationRequested();if(!ReferenceEquals(page,playerAdvanced))return;await Engine.AddSubtitleAsync(path,result.FileName,result.Language);ShowPlayerAdvanced("字幕",true);
        }
        catch(OperationCanceledException){if(!ct.IsCancellationRequested)status.Text=UiStrings.Get("字幕下载超时，请重试。");}
        catch(Exception ex) when(ex is HttpRequestException or IOException or InvalidOperationException or System.Text.Json.JsonException){status.Text=ex is HttpRequestException?UiStrings.Diagnostic(ex.Message):UiStrings.Get("字幕下载或载入失败，请重试。");}
        finally{results.IsHitTestVisible=true;}
    }
}
