using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
namespace Luma.App;
public sealed partial class MainWindow
{
    private async Task DownloadMediaAsync(MediaItem item)
    {
        try
        {
            var source=sources.FirstOrDefault(x=>x.Id==item.SourceId);var remote=Uri.TryCreate(item.Path,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https" or "ftp" or "cloud" or "nfs";
            var filename=remote?Uri.UnescapeDataString(uri!.Segments.Last()):Path.GetFileName(item.Path);var ext=Path.GetExtension(filename);if(ext.Length==0||ext.Length>8)ext=".mkv";
            var picker=new FileSavePicker{SuggestedFileName=remote?item.Title:Path.GetFileNameWithoutExtension(filename)};picker.FileTypeChoices.Add("视频文件",new List<string>{ext});WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var target=await picker.PickSaveFileAsync();if(target==null)return;
            if(!remote&&string.Equals(Path.GetFullPath(item.Path),target.Path,StringComparison.OrdinalIgnoreCase)){Notify("请选择另一个保存位置");return;}
            Notify("正在保存影片副本…");var temporary=target.Path+".winfuse-part";
            var downloadItem=item;var secret=source==null?new SourceCredentials():SourceSecret(source.Id);IReadOnlyList<string> headers=source==null?[]:NetworkMediaSources.Headers(source,secret);
            if(source?.Kind==SourceKind.Cloud&&source.Location.StartsWith("cloud://",StringComparison.OrdinalIgnoreCase))
            {
                using var lookup=new HttpClient{Timeout=TimeSpan.FromSeconds(30)};var cloud=new CloudMediaSources(lookup);secret=await cloud.RefreshAsync(source.Provider??"",secret,lifetime.Token);SaveSourceSecret(source.Id,secret);
                var prepared=await cloud.ResolveAsync(source,item,secret,lifetime.Token);downloadItem=prepared.Media;headers=prepared.Headers;uri=new(downloadItem.Path);
            }
            try
            {
                await using(var output=new FileStream(temporary,FileMode.Create,FileAccess.Write,FileShare.None,1024*1024,true))
                {
                    if(!remote){await using var input=new FileStream(item.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,1024*1024,true);await input.CopyToAsync(output,lifetime.Token);}
                    else if(uri!.Scheme=="nfs"&&source!=null)
                    {await Task.Run(async()=>{using var fs=NfsMediaSource.Connect(source,secret);using var input=fs.OpenFile(item.RemoteId??throw new IOException("请先刷新 NFS 来源。"),FileMode.Open,FileAccess.Read);await input.CopyToAsync(output,lifetime.Token);},lifetime.Token);}
                    else if(uri.Scheme=="ftp")
                    {
#pragma warning disable SYSLIB0014
                        var request=(System.Net.FtpWebRequest)System.Net.WebRequest.Create(uri);request.Method=System.Net.WebRequestMethods.Ftp.DownloadFile;request.Credentials=new System.Net.NetworkCredential(secret.Username.Length>0?secret.Username:"anonymous",secret.Password);request.UseBinary=true;request.KeepAlive=false;
                        using var registration=lifetime.Token.Register(request.Abort);using var response=(System.Net.FtpWebResponse)await request.GetResponseAsync();await using var input=response.GetResponseStream();await input.CopyToAsync(output,lifetime.Token);
#pragma warning restore SYSLIB0014
                    }
                    else
                    {
                        using var http=new HttpClient{Timeout=Timeout.InfiniteTimeSpan};using var request=new HttpRequestMessage(HttpMethod.Get,downloadItem.Path);
                        foreach(var header in headers){var colon=header.IndexOf(':');request.Headers.TryAddWithoutValidation(header[..colon],header[(colon+1)..].Trim());}
                        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,lifetime.Token);response.EnsureSuccessStatusCode();await using var input=await response.Content.ReadAsStreamAsync(lifetime.Token);await input.CopyToAsync(output,lifetime.Token);
                    }
                }
                File.Move(temporary,target.Path,true);Notify("影片副本已保存");
            }
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        catch(Exception ex){ShowError(ex);}
    }
    private async Task OpenDistributionAsync(){var folder=await Windows.Storage.StorageFolder.GetFolderFromPathAsync(AppContext.BaseDirectory);await Windows.System.Launcher.LaunchFolderAsync(folder);}
    private async Task OpenCommandLineFileAsync()
    {
        var path=await Task.Run(()=>Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(x=>File.Exists(x)||BluRayMedia.Root(x)!=null),lifetime.Token).WaitAsync(lifetime.Token);if(path==null)return;
        await OpenLocalFileAsync(path);
    }
    private async Task OpenLocalFileAsync(string path)
    {
        var file=await Task.Run(()=>
        {
            var disc=BluRayMedia.Root(path);var full=disc??Path.GetFullPath(path);long size=0;
            try{if(File.Exists(full))size=new FileInfo(full).Length;}catch(IOException){}catch(UnauthorizedAccessException){}
            double? duration=null;
            if(BluRayMedia.IsImage(full))duration=BluRayMedia.MainTitleDuration(full);
            return (Full:full,Disc:disc!=null,Size:size,Duration:duration);
        },lifetime.Token).WaitAsync(lifetime.Token);
        if(BluRayMedia.IsImage(file.Full)&&file.Duration==null)
        {
            Notify("未找到可播放的蓝光影片。");
            return;
        }
        var full=file.Full;
        var item=items.FirstOrDefault(x=>string.Equals(x.Path,full,StringComparison.OrdinalIgnoreCase));
        if(file.Disc&&item?.HasMetadata!=true)
        {
            var scan=await new LocalMediaScanner().ScanAsync(new("opened-files","打开的文件",SourceKind.Local,full),null,lifetime.Token);
            item=scan.Items.FirstOrDefault()??item;
        }
        if(item==null)
        {
            var id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full.ToUpperInvariant())));
            item=new(){Id=id,Title=Path.GetFileNameWithoutExtension(full),Path=full,SourceId="opened-files",FileSize=file.Size,DurationSeconds=file.Duration};
        }
        if(!StartupTrace.LocalQa)
        {
            var current=await repository.OpenLocalItemAsync(item,file.Disc,lifetime.Token);
            // A SQLite read reconstructs list-valued fields. Record equality
            // would walk and recheck the entire library on every direct open.
            if(!items.Any(x=>x.Id==current.Id))await ReloadAsync();
            else
            {
                items=items.Select(x=>x.Id==current.Id?current:x).ToArray();
                InvalidateNavigationPages();
            }
            item=current;
        }
        await OpenPlayerAsync(item);
    }
}
