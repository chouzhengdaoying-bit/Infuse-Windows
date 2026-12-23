using Luma.Core;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace Luma.Infrastructure;
public sealed partial class CloudMediaSources
{
    private static bool IsDomestic(string? provider)=>provider is "阿里云盘" or "123 云盘" or "百度网盘";
    private async Task<JsonElement> DomesticJson(string provider,SourceCredentials c,string url,CancellationToken ct,object? body=null,bool tokenRequest=false)
    {
        // Sequential enumeration respects the conservative list API rate limit.
        await Task.Delay(provider=="123 云盘"?350:200,ct);
        if(provider=="百度网盘")url+=(url.Contains('?')?'&':'?')+"access_token="+Uri.EscapeDataString(c.Token);
        using var request=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,url);
        if(!tokenRequest&&provider!="百度网盘")request.Headers.Authorization=new("Bearer",c.Token);
        if(provider=="123 云盘")request.Headers.Add("Platform","open_platform");
        if(provider=="百度网盘")request.Headers.TryAddWithoutValidation("User-Agent","pan.baidu.com");
        if(body!=null)request.Content=JsonContent.Create(body);
        using var response=await http.SendAsync(request,ct);
        if(!response.IsSuccessStatusCode)throw new IOException($"{provider} 请求失败（{(int)response.StatusCode}）。请检查授权和账户权限。");
        using var document=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));var root=document.RootElement;
        var code=S(root,provider=="百度网盘"?"errno":"code");
        if(code.Length>0&&code!="0")throw new IOException($"{provider} 返回错误（{code}）。请检查访问权限或重新授权。");
        return (provider=="123 云盘"?P(root,"data"):root).Clone();
    }
    public async Task<SourceCredentials> Authorize123Async(SourceCredentials c,CancellationToken ct)
    {
        if(c.ClientId.Length==0||c.ClientSecret.Length==0)throw new IOException("请填写 123 云盘开放平台的 Client ID 和 Client Secret。");
        var j=await DomesticJson("123 云盘",c,"https://open-api.123pan.com/api/v1/access_token",ct,new{clientID=c.ClientId,clientSecret=c.ClientSecret},tokenRequest:true);
        var token=S(j,"accessToken");if(token.Length==0)throw new IOException("123 云盘没有返回访问凭据。");
        var expiry=DateTimeOffset.TryParse(S(j,"expiredAt"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var parsed)?parsed:DateTimeOffset.UtcNow.AddHours(1);
        return c with{Token=token,ExpiresAt=expiry};
    }
    private async Task<string> AliDrive(SourceCredentials c,CancellationToken ct)
    {
        var j=await DomesticJson("阿里云盘",c,"https://openapi.alipan.com/adrive/v1.0/user/getDriveInfo",ct,new{});
        var drive=S(j,"default_drive_id");if(drive.Length==0)drive=S(j,"resource_drive_id");
        if(drive.Length==0)throw new IOException("阿里云盘没有返回可读取的资源盘。");return drive;
    }
    private async Task<ScanResult> ScanDomesticAsync(MediaSource source,SourceCredentials c,CancellationToken ct)
    {
        var provider=source.Provider!;var folder=Uri.UnescapeDataString(new Uri(source.Location).AbsolutePath.Trim('/'));
        if(folder.Length==0)folder=provider=="阿里云盘"?"root":provider=="123 云盘"?"0":"/";
        if(provider=="百度网盘"&&!folder.StartsWith('/'))folder="/"+folder;
        if(provider=="123 云盘"&&!long.TryParse(folder,out _))throw new IOException("123 云盘的目录 ID 应为数字。");
        var drive=provider=="阿里云盘"?await AliDrive(c,ct):"";
        var pending=new Queue<string>();pending.Enqueue(folder);var visited=new HashSet<string>();var items=new List<MediaItem>();
        while(pending.TryDequeue(out var parent))
        {
            ct.ThrowIfCancellationRequested();if(!visited.Add(parent))continue;
            if(visited.Count>5000)throw new IOException("网盘目录超过 5000，请选择更具体的目录。");
            var cursor="";var offset=0;var cursors=new HashSet<string>();var pages=0;
            do
            {
                if(++pages>5000)throw new IOException("网盘分页超过 5000，请缩小扫描范围。");
                JsonElement j;IEnumerable<JsonElement> files;
                if(provider=="阿里云盘")
                {
                    j=await DomesticJson(provider,c,"https://openapi.alipan.com/adrive/v1.0/openFile/list",ct,new{drive_id=drive,parent_file_id=parent,limit=100,marker=cursor,order_by="name",order_direction="ASC"});files=A(P(j,"items"));cursor=S(j,"next_marker");
                }
                else if(provider=="123 云盘")
                {
                    j=await DomesticJson(provider,c,"https://open-api.123pan.com/api/v2/file/list?parentFileId="+Uri.EscapeDataString(parent)+"&limit=100"+(cursor.Length>0?"&lastFileId="+Uri.EscapeDataString(cursor):""),ct);files=A(P(j,"fileList"));var next=S(j,"lastFileId");cursor=next is "" or "-1"?"":next;
                }
                else
                {
                    j=await DomesticJson(provider,c,"https://pan.baidu.com/rest/2.0/xpan/file?method=list&dir="+Uri.EscapeDataString(parent)+"&start="+offset+"&limit=100&order=name",ct);var rows=A(P(j,"list")).ToArray();files=rows;offset+=rows.Length;cursor=rows.Length==100?offset.ToString(CultureInfo.InvariantCulture):"";
                }
                foreach(var file in files)
                {
                    string id,name;bool directory;long size;
                    if(provider=="阿里云盘"){id=S(file,"file_id");name=S(file,"name");directory=S(file,"type")=="folder";size=N(file,"size");}
                    else if(provider=="123 云盘"){if(N(file,"trashed")!=0)continue;id=S(file,"fileId");name=S(file,"filename");directory=N(file,"type")==1;size=N(file,"size");}
                    else{id=S(file,"fs_id");name=S(file,"server_filename");directory=N(file,"isdir")==1;size=N(file,"size");}
                    if(id.Length==0)throw new IOException(provider+" 返回了无效的文件编号。");
                    if(directory){var child=provider=="百度网盘"?S(file,"path"):id;if(child.Length==0)throw new IOException("网盘目录缺少路径。");pending.Enqueue(child);continue;}
                    if(!Video(name))continue;
                    var remote=provider=="阿里云盘"?drive+"/"+id:id;
                    var stable=$"cloud://{source.Id}/{Uri.EscapeDataString(remote)}/{Uri.EscapeDataString(name)}";
                    items.Add(NetworkMediaSources.FileItem(source,stable,size) with{RemoteId=remote});
                }
                if(cursor.Length>0&&!cursors.Add(cursor))throw new IOException("网盘返回了重复的分页标记。");
            }while(cursor.Length>0);
        }
        return new(items.DistinctBy(x=>x.Id).ToArray(),[]);
    }
    private async Task<PreparedPlayback> ResolveDomesticAsync(MediaSource source,MediaItem item,SourceCredentials c,CancellationToken ct)
    {
        var provider=source.Provider!;var id=item.RemoteId??throw new IOException("请刷新来源以读取文件编号。");string url;IReadOnlyList<string> headers=[];
        if(provider=="阿里云盘")
        {
            var parts=id.Split('/',2);if(parts.Length!=2)throw new IOException("请刷新阿里云盘来源以读取资源盘编号。");
            var j=await DomesticJson(provider,c,"https://openapi.alipan.com/adrive/v1.0/openFile/getDownloadUrl",ct,new{drive_id=parts[0],file_id=parts[1],expire_sec=14400});url=S(j,"url");
        }
        else if(provider=="123 云盘")
        {
            var j=await DomesticJson(provider,c,"https://open-api.123pan.com/api/v1/file/download_info?fileId="+Uri.EscapeDataString(id),ct);url=S(j,"downloadUrl");
        }
        else
        {
            if(!long.TryParse(id,out var fileId))throw new IOException("百度网盘文件编号无效。");
            var j=await DomesticJson(provider,c,"https://pan.baidu.com/rest/2.0/xpan/multimedia?method=filemetas&dlink=1&fsids="+Uri.EscapeDataString("["+fileId+"]"),ct);url=S(A(P(j,"list")).FirstOrDefault(),"dlink");
            if(!Uri.TryCreate(url,UriKind.Absolute,out var link)||link.UserInfo.Length>0||!(link.Host.EndsWith(".baidu.com",StringComparison.OrdinalIgnoreCase)||link.Host.EndsWith(".baidupcs.com",StringComparison.OrdinalIgnoreCase)))throw new IOException("百度网盘返回了非百度下载地址。");
            if(link.Scheme=="http")url=new UriBuilder(link){Scheme="https",Port=-1}.Uri.AbsoluteUri;
            url+=(url.Contains('?')?'&':'?')+"access_token="+Uri.EscapeDataString(c.Token);headers=["User-Agent: pan.baidu.com"];
        }
        if(!Uri.TryCreate(url,UriKind.Absolute,out var parsed)||parsed.Scheme!="https"||parsed.UserInfo.Length>0)throw new IOException(provider+" 没有返回可用的 HTTPS 播放地址。请检查账户下载权限。");
        return new(item with{Path=url},headers);
    }
}
