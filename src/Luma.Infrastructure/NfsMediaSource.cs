using DiscUtils.Nfs;
using Luma.Core;
namespace Luma.Infrastructure;
public sealed class NfsMediaSource
{
    public static Uri Address(MediaSource source)
    {
        if(!Uri.TryCreate(source.Location,UriKind.Absolute,out var uri)||uri.Scheme!="nfs"||uri.UserInfo.Length>0||uri.AbsolutePath=="/")throw new ArgumentException("请输入 nfs://服务器/导出目录。");
        return uri;
    }
    public static int Version(MediaSource source)
    {
        var values=Address(source).Query.TrimStart('?').Split('&').Where(x=>x.StartsWith("version=",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(values.Length==0)return 3;
        if(values.Length!=1||!int.TryParse(values[0][8..],out var version)||version is not (3 or 4))throw new ArgumentException("NFS 版本应为 3 或 4。");
        return version;
    }
    public static IReadOnlyNfsFileSystem Connect(MediaSource source,SourceCredentials credential)
    {
        var uri=Address(source);
        var uid=int.TryParse(credential.Username,out var u)?u:65534;var gid=int.TryParse(credential.Password,out var g)?g:65534;
        if(uid<0||gid<0)throw new ArgumentException("UID 和 GID 不能为负数。");
        return Version(source)==4?new NfsV4FileSystem(uri,uid,gid):new NfsV3FileSystem(new(uri.Host,new RpcUnixCredential(uid,gid),Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/')));
    }
    public Task<ScanResult> ScanAsync(MediaSource source,SourceCredentials credential,CancellationToken ct)=>Task.Run(()=>
    {
        using var fs=Connect(source,credential);var pending=new Queue<string>();pending.Enqueue("");var seen=new HashSet<string>();var items=new List<MediaItem>();var warnings=new List<string>();
        while(pending.TryDequeue(out var folder))
        {
            ct.ThrowIfCancellationRequested();if(!seen.Add(folder))continue;if(seen.Count>5000)throw new IOException("NFS 目录超过 5000，请缩小扫描范围。");
            try
            {
                if(fs.FileExists(Path.Combine(folder,".nomedia")))continue;
                foreach(var child in fs.GetDirectories(folder))pending.Enqueue(child);
                foreach(var file in fs.GetFiles(folder))
                {
                    ct.ThrowIfCancellationRequested();if(!new[]{".mkv",".mp4",".avi",".mov",".m4v",".ts",".m2ts",".webm",".wmv"}.Contains(Path.GetExtension(file).ToLowerInvariant()))continue;
                    var baseUri=Address(source);var builder=new UriBuilder(baseUri){Path=Uri.UnescapeDataString(baseUri.AbsolutePath).TrimEnd('/')+"/"+string.Join('/',file.TrimStart('\\','/').Split('\\','/'))};var uri=builder.Uri.AbsoluteUri;
                    items.Add(NetworkMediaSources.FileItem(source,uri,fs.GetFileLength(file)) with{RemoteId=file});
                }
            }
            catch(IOException ex){if(folder.Length==0)throw;warnings.Add(folder+": "+ex.Message);}
        }
        return new ScanResult(items,warnings);
    },ct);
}
