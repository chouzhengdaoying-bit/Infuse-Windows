using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
namespace Luma.App;
public sealed partial class MainWindow
{
    private async Task ShowTransferAsync()
    {
        var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","Imports");
        try
        {
            await using var server=new BrowserTransferServer(directory,UiStrings.Get(BrowserTransferServer.DefaultPage),UiStrings.Diagnostic);await server.StartAsync(lifetime.Token);
            var content=new StackPanel{Spacing=14,Width=440};content.Children.Add(Text("在同一网络的设备浏览器中打开这个地址。保持本窗口开启，传输完成后扫描到媒体库。",15));
            var address=new TextBox{Text=server.NetworkUrl,IsReadOnly=true,TextWrapping=TextWrapping.Wrap};content.Children.Add(address);
            var actions=Row();actions.Children.Add(Action("复制地址",()=>{var data=new DataPackage();data.SetText(server.NetworkUrl);Clipboard.SetContent(data);}));actions.Children.Add(Action("在本机浏览器打开",()=>_ = Windows.System.Launcher.LaunchUriAsync(new Uri(server.LocalUrl))));content.Children.Add(actions);
            var status=Text("等待接收文件",14);content.Children.Add(status);var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};timer.Tick+=(_,_)=>status.Text=UiStrings.Format($"已接收 {server.Received} 个文件");timer.Start();
            var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("浏览器传输"),Content=UiStrings.Content(content),PrimaryButtonText=UiStrings.Get("完成并扫描"),CloseButtonText=UiStrings.English?"Close":"关闭"};
            try{var result=await ShowGlassDialogAsync(dialog);await server.DisposeAsync();if(result==ContentDialogResult.Primary||server.Received>0)await ScanAsync(directory);}finally{timer.Stop();}
        }
        catch(Exception ex){await NoticeAsync("浏览器传输",ex.Message);}
    }
}
