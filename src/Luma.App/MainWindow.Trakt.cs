using Luma.Infrastructure;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.Security.Credentials;
namespace Luma.App;
public sealed partial class MainWindow
{
    private static bool TraktConnected=>TraktSavedToken()!=null;
    private static TraktToken? TraktSavedToken(){var value=Credential("TraktToken");try{return value.Length>0?JsonSerializer.Deserialize<TraktToken>(value):null;}catch(JsonException){return null;}}
    private static void SaveTraktToken(TraktToken token){var vault=new PasswordVault();try{vault.Remove(vault.Retrieve("Winfuse.Metadata","TraktToken"));}catch(System.Runtime.InteropServices.COMException){}vault.Add(new("Winfuse.Metadata","TraktToken",JsonSerializer.Serialize(token)));}
    private bool traktConnecting;
    private static TraktService TraktClient(HttpClient http,TraktToken token)
    {
        var client=token.ClientId??Credential("Trakt");
        if(client.Length==0)client=TraktPkce.ClientId;
        return new(http,client,token.RedirectUri==null?Credential("TraktSecret"):"",token.RedirectUri);
    }
    private async Task ConnectTraktAsync()
    {
        if(traktConnecting)return;
        traktConnecting=true;
        try
        {
            if(TraktConnected){var connected=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("Trakt 已连接"),PrimaryButtonText=UiStrings.Get("同步观看记录"),SecondaryButtonText=UiStrings.Get("断开连接"),CloseButtonText=UiStrings.Get("取消")};var choice=await ShowGlassDialogAsync(connected);if(choice==ContentDialogResult.Primary)await SyncTraktAsync();else if(choice==ContentDialogResult.Secondary){await traktPlaybackGate.WaitAsync(lifetime.Token);try{var vault=new PasswordVault();vault.Remove(vault.Retrieve("Winfuse.Metadata","TraktToken"));ResetTraktProfile();InvalidateNavigationPages();}finally{traktPlaybackGate.Release();}DrawPage();}return;}
            var login=new TraktPkce();var code=await TraktLoginAsync(login);if(code==null)return;
            using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};
            var service=new TraktService(http,login.Client,redirectUri:login.Redirect.AbsoluteUri);
            var token=await service.ExchangeAsync(login,code,lifetime.Token);
            await traktPlaybackGate.WaitAsync(lifetime.Token);
            try{SaveTraktToken(token);ResetTraktProfile();InvalidateNavigationPages();}finally{traktPlaybackGate.Release();}
            DrawPage();Notify("Trakt 已连接");
        }
        catch(OperationCanceledException){}
        catch(Exception ex){await NoticeAsync("Trakt 连接失败",ex is HttpRequestException?"无法连接 Trakt，请检查网络或重新登录授权。":ex.Message);}
        finally{traktConnecting=false;}
    }
    private async Task SyncTraktAsync()
    {
        if(TraktSavedToken()==null){await ConnectTraktAsync();return;}
        try{Notify("正在同步 Trakt 观看记录…");TraktSyncResult result;await traktPlaybackGate.WaitAsync(lifetime.Token);
            try{if(TraktSavedToken() is not {} current)return;using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(30)};result=await TraktClient(http,current).SyncAsync(await repository.GetAllAsync(),current,lifetime.Token);SaveTraktToken(result.Token);}finally{traktPlaybackGate.Release();}
            await repository.UpdateExistingAsync(result.WatchedIds,x=>x.Watched?x:x with{Watched=true},lifetime.Token);
            await ReloadAsync();RefreshAppearance();Notify(UiStrings.Format($"Trakt 同步完成 · 取回 {result.WatchedIds.Count} 条 · 上传 {result.Uploaded} 条"));
        }catch(OperationCanceledException){}catch(Exception ex){await NoticeAsync("Trakt 同步失败",ex is HttpRequestException?"无法同步，请检查连接状态和网络。":ex.Message);}
    }
}
