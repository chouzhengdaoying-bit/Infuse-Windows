using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml.Controls;
namespace Luma.App;
public sealed partial class MainWindow
{
    private async Task ChoosePlexConnectionAsync()
    {
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("添加 Plex"),PrimaryButtonText=UiStrings.Get("登录 Plex 账号"),SecondaryButtonText=UiStrings.Get("手动添加服务器"),CloseButtonText=UiStrings.Get("取消")};
        var choice=await ShowGlassDialogAsync(dialog);if(choice==ContentDialogResult.Primary)await ConnectPlexAccountAsync();else if(choice==ContentDialogResult.Secondary)await ConnectSourceAsync("Plex",SourceKind.Plex);
    }
    private async Task ConnectPlexAccountAsync()
    {
        try
        {
            using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};var service=new MediaServerDiscovery(http);using var login=await service.BeginPlexAsync(lifetime.Token);
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var content=new StackPanel{Spacing=12};content.Children.Add(Text("在浏览器中登录 Plex 并允许 Winfuse 访问你的服务器。",15));content.Children.Add(Action("打开 Plex 登录页面",()=>_ = Windows.System.Launcher.LaunchUriAsync(new Uri(login.AuthorizationUrl))));
            var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("登录 Plex"),Content=UiStrings.Content(content),CloseButtonText=UiStrings.Get("取消")};
            var pending=service.CompletePlexAsync(login,cancel.Token);var visible=ShowGlassDialogAsync(dialog);
            if(await Task.WhenAny(pending,visible)!=pending){cancel.Cancel();try{await pending;}catch(OperationCanceledException){}return;}
            IReadOnlyList<DiscoveredServer> discovered;try{discovered=await pending;}finally{HideGlassDialog(dialog);await visible;}
            await ChooseDiscoveredServerAsync("Plex",SourceKind.Plex,discovered);
        }
        catch(Exception ex){await NoticeAsync("Plex 连接失败",ex is HttpRequestException?"无法连接 Plex，请检查网络或重新授权。":ex.Message);}
    }
    private async Task ConnectEmbyAccountAsync()
    {
        var fields=new StackPanel{Spacing=12};var username=new TextBox{Header=UiStrings.Content("Emby Connect 用户名或邮箱")};var password=new PasswordBox{Header=UiStrings.Content("密码")};fields.Children.Add(username);fields.Children.Add(password);
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("登录 Emby Connect"),Content=UiStrings.Content(fields),PrimaryButtonText=UiStrings.Get("登录"),CloseButtonText=UiStrings.Get("取消")};
        if(await ShowGlassDialogAsync(dialog)!=ContentDialogResult.Primary)return;
        try{using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};var service=new MediaServerDiscovery(http);var discovered=await service.EmbyServersAsync(username.Text.Trim(),password.Password,lifetime.Token);password.Password="";await ChooseDiscoveredServerAsync("Emby",SourceKind.Emby,discovered);}
        catch(Exception ex){password.Password="";await NoticeAsync("Emby Connect 连接失败",ex is HttpRequestException?"登录失败，请检查账号、密码和网络。":ex.Message);}
    }
    private async Task ChooseDiscoveredServerAsync(string provider,SourceKind kind,IReadOnlyList<DiscoveredServer> servers)
    {
        if(servers.Count==0){await NoticeAsync(provider,"账号中没有可用的媒体服务器。");return;}
        var list=new ListView{ItemsSource=servers.Select(x=>x.Name).ToArray(),SelectedIndex=0,MaxHeight=350};
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("选择 ")+UiStrings.Get(provider)+UiStrings.Get(" 服务器"),Content=UiStrings.Content(list),PrimaryButtonText=UiStrings.Get("连接并读取"),CloseButtonText=UiStrings.Get("取消")};
        if(await ShowGlassDialogAsync(dialog)!=ContentDialogResult.Primary||list.SelectedIndex<0)return;
        var server=servers[list.SelectedIndex];string? available=null;
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(4)};
        foreach(var url in server.Addresses)
        {
            try{using var request=new HttpRequestMessage(HttpMethod.Get,new Uri(new Uri(url.TrimEnd('/')+"/"),kind==SourceKind.Plex?"identity":"System/Info/Public"));using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,lifetime.Token);if(response.IsSuccessStatusCode){available=url;break;}}
            catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException){}
        }
        if(available==null){await NoticeAsync("服务器不可达","已找到服务器，但本地地址和远程地址都无法连接。");return;}
        var existing=sources.FirstOrDefault(x=>x.Kind==kind&&x.Location.TrimEnd('/')==available.TrimEnd('/'));
        await ScanSourceAsync(new(existing?.Id??Guid.NewGuid().ToString("N"),server.Name,kind,available,provider),server.Credentials);
    }
}
