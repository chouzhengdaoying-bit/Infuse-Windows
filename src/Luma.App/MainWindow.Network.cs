using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using System.Text.Json;
using Windows.Security.Credentials;
namespace Luma.App;
public sealed partial class MainWindow
{
    private static SourceCredentials SourceSecret(string id)
    {try{var c=new PasswordVault().Retrieve("Winfuse.Sources",id);c.RetrievePassword();return JsonSerializer.Deserialize<SourceCredentials>(c.Password)??new();}catch(COMException){return new();}}
    private static void SaveSourceSecret(string id,SourceCredentials value)
    {var vault=new PasswordVault();try{vault.Remove(vault.Retrieve("Winfuse.Sources",id));}catch(COMException){}vault.Add(new("Winfuse.Sources",id,JsonSerializer.Serialize(value)));}
    private async Task ScanSourceAsync(MediaSource source,SourceCredentials? secret=null,bool navigate=true)
    {
        if(scanCancellation!=null){Notify("已有扫描正在进行");return;}scanCancellation=new();var ct=scanCancellation.Token;
        try
        {
            Notify("正在连接和读取影片…");var credential=secret??SourceSecret(source.Id);ScanResult result;
            if(source.Kind==SourceKind.Nfs&&source.Location.StartsWith("nfs://",StringComparison.OrdinalIgnoreCase))result=await new NfsMediaSource().ScanAsync(source,credential,ct);
            else if(source.Kind is SourceKind.Local or SourceKind.Smb or SourceKind.Nfs||source.Kind==SourceKind.Cloud&&await Task.Run(()=>Directory.Exists(source.Location),ct).WaitAsync(ct))
            {
                if(source.Kind==SourceKind.Smb&&credential.Username.Length>0)
                {
                    var parts=source.Location.TrimStart('\\').Split('\\');if(parts.Length<2)throw new ArgumentException("SMB 地址应为 \\\\服务器\\共享目录。");
                    var status=await Task.Run(()=>{var resource=new NetResource{Type=1,RemoteName="\\\\"+parts[0]+"\\"+parts[1]};return WNetAddConnection2(ref resource,credential.Password,credential.Username,0);},ct).WaitAsync(ct);
                    if(status!=0)throw new System.ComponentModel.Win32Exception(status,"无法连接 SMB 共享");
                }
                result=await new LocalMediaScanner().ScanAsync(source,null,ct).WaitAsync(ct);
            }
            else
            {
                using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(30)};var connector=new NetworkMediaSources(http,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","server-artwork"));
                credential=await connector.AuthenticateAsync(source,credential,ct);result=await connector.ScanAsync(source,credential,ct);
            }
            var cached=await repository.GetAllAsync(ct);var existing=cached.ToDictionary(x=>x.Id);var discs=await Task.Run(()=>result.Items.Where(x=>BluRayMedia.Root(x.Path)!=null).ToArray(),ct).WaitAsync(ct);
            var merged=result.Items.Select(x=>
            {
                if(existing.TryGetValue(x.Id,out var old))return old with{Unavailable=false,Title=!old.HasMetadata&&discs.Contains(x)?x.Title:old.Title,Year=old.Year??x.Year,FileSize=x.FileSize,Path=x.Path,SourceId=x.SourceId,RemoteId=x.RemoteId,Technical=old.FileSize==x.FileSize?old.Technical:null};
                if(!discs.Contains(x))return x;
                var fragments=items.Where(old=>BluRayMedia.ContainsFragment(x,old)).ToArray();var main=fragments.OrderByDescending(old=>old.FileSize).FirstOrDefault();
                return main==null?x:x with{Favorite=fragments.Any(old=>old.Favorite),Watched=main.Watched,PositionSeconds=main.PositionSeconds,DurationSeconds=main.DurationSeconds};
            }).ToArray();
            await repository.UpsertAsync(merged.Concat(MediaAvailability.Reconcile(cached,source,result)),ct);await repository.ReplaceDiscFragmentsAsync(discs,ct);await repository.SaveSourceAsync(source,ct);SaveSourceSecret(source.Id,credential);await ReloadAsync();
            if(preferences.GetToggle("自动下载元数据",true))_ = RefreshMetadataAsync();if(navigate)Navigate("Files");Notify(UiStrings.Format($"读取完成 · {result.Items.Count} 个视频"));
            if(result.Warnings.Count>0)await NoticeAsync("部分目录未读取",string.Join("\n",result.Warnings.Take(6)));
        }
        catch(OperationCanceledException){Notify("读取已取消");}
        catch(Exception ex){await NoticeAsync("来源连接失败",ex is HttpRequestException?"无法读取服务器，请检查地址、网络和账号。"+ex.Message:ex.Message);}
        finally{scanCancellation.Dispose();scanCancellation=null;}
    }
    private async Task ConnectSourceAsync(string protocol,SourceKind kind)
    {
        var content=new StackPanel{Spacing=12,Width=430};var name=new TextBox{Header=UiStrings.Content("名称"),Text=protocol+UiStrings.Get(" 共享")};
        var address=new TextBox{Header=UiStrings.Content("地址"),PlaceholderText=kind==SourceKind.Smb?"\\\\NAS\\Movies":kind==SourceKind.Nfs?UiStrings.Get("nfs://NAS/导出目录"):UiStrings.Get("https://服务器/")};
        var user=new TextBox{Header=UiStrings.Content("用户名")};var password=new PasswordBox{Header=UiStrings.Content(kind==SourceKind.Plex?"Plex 访问 Token":"密码")};
        var mode=new ComboBox{Header=UiStrings.Content("连接方式"),ItemsSource=UiStrings.Choices(new[]{"本地同步文件夹","WebDAV"}),SelectedIndex=0};
        var nfsVersion=new ComboBox{Header=UiStrings.Content("NFS 版本"),ItemsSource=new[]{"NFSv3","NFSv4"},SelectedIndex=0};
        content.Children.Add(name);if(kind==SourceKind.Cloud)content.Children.Add(mode);content.Children.Add(address);
        if(kind is not SourceKind.Url){if(kind!=SourceKind.Plex)content.Children.Add(user);content.Children.Add(password);}
        if(kind==SourceKind.Nfs){user.Header=UiStrings.Content("UID（默认 65534）");password.Header=UiStrings.Content("GID（默认 65534）");content.Children.Add(nfsVersion);}
        if(kind is SourceKind.Nfs or SourceKind.Cloud)
        {
            content.Children.Add(Action("选择文件夹",AwaitUiAction(async()=>{var picker=new Windows.Storage.Pickers.FolderPicker();picker.FileTypeFilter.Add("*");WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var folder=await picker.PickSingleFolderAsync();if(folder!=null)address.Text=folder.Path;})));
            content.Children.Add(Text(kind==SourceKind.Nfs?"直接连接 NFS；也可选择 Windows 已挂载的目录。":"连接网盘的本地同步目录或 WebDAV 地址。",13,color:Gray));
        }
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("添加 ")+UiStrings.Get(protocol),Content=UiStrings.Content(content),PrimaryButtonText=UiStrings.Get("连接并读取"),CloseButtonText=UiStrings.Get("取消")};
        if(await ShowGlassDialogAsync(dialog)!=ContentDialogResult.Primary)return;
        if(string.IsNullOrWhiteSpace(name.Text)||string.IsNullOrWhiteSpace(address.Text)){Notify("请填写名称和地址");return;}
        var location=address.Text.Trim();if(kind==SourceKind.Smb&&location.StartsWith("smb://",StringComparison.OrdinalIgnoreCase))location="\\\\"+location[6..].Replace('/','\\');
        if(kind==SourceKind.Cloud&&mode.SelectedIndex==0)location=Path.GetFullPath(location);
        if(kind==SourceKind.Nfs&&Uri.TryCreate(location,UriKind.Absolute,out var nfsUri)&&nfsUri.Scheme=="nfs")location=new UriBuilder(nfsUri){Query="version="+(nfsVersion.SelectedIndex==1?"4":"3")}.Uri.AbsoluteUri;
        var source=new MediaSource(Guid.NewGuid().ToString("N"),name.Text.Trim(),kind,location,protocol);
        await ScanSourceAsync(source,kind==SourceKind.Plex?new(Token:password.Password):new(user.Text.Trim(),password.Password));
    }
    private async Task RemoveSourceAsync(MediaSource source)
    {
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("移除文件来源"),Content=UiStrings.Format($"从媒体库移除“{source.Name}”及其影片记录。影片文件会保留。"),PrimaryButtonText=UiStrings.Get("移除来源"),CloseButtonText=UiStrings.Get("取消")};
        if(await ShowGlassDialogAsync(dialog)!=ContentDialogResult.Primary)return;await repository.RemoveSourceAsync(source.Id);try{var vault=new PasswordVault();vault.Remove(vault.Retrieve("Winfuse.Sources",source.Id));}catch(COMException){}
        await ReloadAsync();Navigate("Files");
    }
    private MediaItem ResolvePlayback(MediaItem item)
    {
        if(preparedSourcePlayback?.Media.Id==item.Id)return preparedSourcePlayback.Media;
        var source=sources.FirstOrDefault(x=>x.Id==item.SourceId);if(source?.Kind!=SourceKind.Ftp)return item;var c=SourceSecret(source.Id);
        var uri=new UriBuilder(item.Path){UserName=c.Username.Length>0?c.Username:"anonymous",Password=c.Password};return item with{Path=uri.Uri.AbsoluteUri};
    }
    private IReadOnlyList<string>? PlaybackHeaders(MediaItem item)
    {if(preparedSourcePlayback?.Media.Id==item.Id)return preparedSourcePlayback.Headers;var source=sources.FirstOrDefault(x=>x.Id==item.SourceId);return source!=null?NetworkMediaSources.Headers(source,SourceSecret(source.Id)):null;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct NetResource{public int Scope,Type,DisplayType,Usage;public string? LocalName,RemoteName,Comment,Provider;}
    [DllImport("mpr.dll",CharSet=CharSet.Unicode)]private static extern int WNetAddConnection2(ref NetResource resource,string password,string username,int flags);
}
