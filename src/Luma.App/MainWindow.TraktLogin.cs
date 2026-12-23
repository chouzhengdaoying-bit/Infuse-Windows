using Luma.Infrastructure;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
namespace Luma.App;
public sealed partial class MainWindow
{
    private async Task<string?> TraktLoginAsync(TraktPkce login)
    {
        var browser=new WebView2{Width=Math.Clamp(PageWidth-160,360,760),Height=480};
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("连接 Trakt"),Content=UiStrings.Content(browser),CloseButtonText=UiStrings.Get("取消")};
        dialog.Resources["ContentDialogMaxWidth"]=840d;
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        cancel.CancelAfter(TimeSpan.FromMinutes(10));
        var received=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ended=false,initializing=false;
        browser.Loaded+=async(_,_)=>
        {
            if(ended||initializing)return;
            initializing=true;
            try
            {
                var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Winfuse","TraktBrowser");
                var environment=await CoreWebView2Environment.CreateWithOptionsAsync("",folder,null);
                if(ended)return;
                await browser.EnsureCoreWebView2Async(environment);
                if(ended)return;
                var core=browser.CoreWebView2;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.IsPasswordAutosaveEnabled=false;
                core.Settings.IsGeneralAutofillEnabled=false;
                core.Settings.IsWebMessageEnabled=false;
                core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
                core.NavigationStarting+=(_,e)=>
                {
                    if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri)||uri.Scheme!="https"){e.Cancel=true;return;}
                    if(!login.IsCallback(uri))return;
                    e.Cancel=true; // Consume locally before sending the code to the hosting server.
                    try{received.TrySetResult(login.Complete(uri));}catch(Exception ex){received.TrySetException(ex);}
                };
                core.NewWindowRequested+=(_,e)=>
                {
                    e.Handled=true;
                    if(Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri)&&uri.Scheme=="https")core.Navigate(uri.AbsoluteUri);
                };
                core.ProcessFailed+=(_,_)=>received.TrySetException(new IOException("登录页面已停止响应，请重新连接 Trakt。"));
                core.Navigate(login.AuthorizationUri.AbsoluteUri);
            }
            catch(Exception ex){if(!ended)received.TrySetException(new IOException("无法打开 Trakt 登录页面，请检查 Microsoft Edge WebView2 Runtime。",ex));}
        };
        Task? shown=null;
        try
        {
            shown=ShowGlassDialogAsync(dialog);
            var result=received.Task.WaitAsync(cancel.Token);
            if(await Task.WhenAny(result,shown)==shown)return null;
            return await result;
        }
        finally
        {
            ended=true;cancel.Cancel();
            if(shown!=null&&!shown.IsCompleted){HideGlassDialog(dialog);await shown;}
            browser.Close();
        }
    }
}
