using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml.Controls;
namespace Luma.App;
public sealed partial class MainWindow
{
    private async Task ChooseCloudConnectionAsync(string provider)
    {
        if(!CloudMediaSources.Supports(provider)){await ConnectSourceAsync(provider,SourceKind.Cloud);return;}
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("添加 ")+UiStrings.Get(provider),PrimaryButtonText=UiStrings.Get("原生账号连接"),SecondaryButtonText=UiStrings.Get("同步文件夹或 WebDAV"),CloseButtonText=UiStrings.Get("取消")};
        var choice=await ShowGlassDialogAsync(dialog);if(choice==ContentDialogResult.Primary)await ConnectCloudNativeAsync(provider);else if(choice==ContentDialogResult.Secondary)await ConnectSourceAsync(provider,SourceKind.Cloud);
    }
    private async Task ConnectCloudNativeAsync(string provider)
    {
        var saved=SourceSecret("cloud-app-"+provider);
        var content=new StackPanel{Spacing=12,Width=420};var name=new TextBox{Header=UiStrings.Content("名称"),Text=provider};var folder=new TextBox{Header=UiStrings.Content("影片目录 ID 或路径（留空为根目录）")};
        var client=new TextBox{Header=UiStrings.Content("Client ID / App Key"),Text=saved.ClientId};var secret=new PasswordBox{Header=UiStrings.Content("Client Secret（公共客户端可留空）"),Password=saved.ClientSecret};var token=new PasswordBox{Header=UiStrings.Content("已有 Access Token（可选）")};
        var region=new ComboBox{Header=UiStrings.Content("pCloud 数据区域"),ItemsSource=UiStrings.Choices(new[]{"美国","欧洲"}),SelectedIndex=saved.ApiHost=="eapi.pcloud.com"?1:0};
        content.Children.Add(name);content.Children.Add(folder);content.Children.Add(Text(provider=="123 云盘"?"使用 123 云盘开放平台应用凭据连接。": UiStrings.Get("浏览器授权使用你注册的网盘应用。回调地址：")+CloudOAuth.RedirectUri,13,color:Gray));content.Children.Add(client);content.Children.Add(secret);content.Children.Add(token);if(provider=="pCloud")content.Children.Add(region);
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get(provider)+UiStrings.Get(" 原生连接"),Content=UiStrings.Content(content),PrimaryButtonText=UiStrings.Get("登录并读取"),CloseButtonText=UiStrings.Get("取消")};
        if(await ShowGlassDialogAsync(dialog)!=ContentDialogResult.Primary)return;
        var credentials=new SourceCredentials(Token:token.Password.Trim(),ClientId:client.Text.Trim(),ClientSecret:secret.Password.Trim(),ApiHost:region.SelectedIndex==1?"eapi.pcloud.com":"api.pcloud.com");
        if(credentials.ClientId.Length==0&&credentials.Token.Length==0){Notify("请填写应用 Client ID，或已有访问凭据");return;}
        try
        {
            using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(30)};
            if(provider=="123 云盘"&&credentials.Token.Length==0)credentials=await new CloudMediaSources(http).Authorize123Async(credentials,lifetime.Token);
            else if(credentials.Token.Length==0)
            {
                using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                var oauth=new CloudOAuth(http);var pending=oauth.AuthorizeAsync(provider,credentials,async uri=>{await Windows.System.Launcher.LaunchUriAsync(uri);},cancel.Token);
                var waiting=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("等待 ")+UiStrings.Get(provider)+UiStrings.Get(" 授权"),Content=UiStrings.Content("请在浏览器中登录并授权，完成后会自动读取网盘。"),CloseButtonText=UiStrings.Get("取消")};var visible=ShowGlassDialogAsync(waiting);
                if(await Task.WhenAny(pending,visible)!=pending){cancel.Cancel();try{await pending;}catch(OperationCanceledException){}return;}
                try{credentials=await pending;}finally{HideGlassDialog(waiting);await visible;}
            }
            SaveSourceSecret("cloud-app-"+provider,credentials with{Token="",RefreshToken="",ExpiresAt=null});
            var source=new MediaSource(Guid.NewGuid().ToString("N"),string.IsNullOrWhiteSpace(name.Text)?provider:name.Text.Trim(),SourceKind.Cloud,"cloud://native/"+Uri.EscapeDataString(folder.Text.Trim()),provider);
            await ScanSourceAsync(source,credentials);
        }
        catch(Exception ex){await NoticeAsync("网盘连接失败",ex is HttpRequestException?"无法连接网盘，请检查网络和授权。":ex.Message);}
    }
}
