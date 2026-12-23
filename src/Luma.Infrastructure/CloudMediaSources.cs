using Luma.Core;
using System.Net.Http.Json;
using System.Text.Json;
namespace Luma.Infrastructure;
public sealed partial class CloudMediaSources(HttpClient http,HttpClient? contentHttp=null)
{
    private static readonly HttpClient redirectHttp=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(30)};
    public static readonly string[] NativeProviders=["Google Drive","Dropbox","OneDrive","Box","pCloud","Yandex.Disk","阿里云盘","123 云盘","百度网盘"];
    public static bool Supports(string provider)=>NativeProviders.Contains(provider);
    private static string S(JsonElement j,string key)=>j.ValueKind==JsonValueKind.Object&&j.TryGetProperty(key,out var v)?v.ToString():"";
    private static JsonElement P(JsonElement j,string key)=>j.ValueKind==JsonValueKind.Object&&j.TryGetProperty(key,out var v)?v:default;
    private static IEnumerable<JsonElement> A(JsonElement j)=>j.ValueKind==JsonValueKind.Array?j.EnumerateArray():[];
    private static long N(JsonElement j,string key)=>long.TryParse(S(j,key),out var n)?n:0;
    private static bool Video(string name)=>new[]{".mkv",".mp4",".mov",".avi",".m4v",".webm",".ts",".m2ts",".wmv"}.Contains(Path.GetExtension(name).ToLowerInvariant());
    internal static (string Auth,string Token,string Scope,bool Pkce) OAuth(string provider)=>provider switch{
        "Google Drive"=>("https://accounts.google.com/o/oauth2/v2/auth","https://oauth2.googleapis.com/token","https://www.googleapis.com/auth/drive.readonly",true),
        "Dropbox"=>("https://www.dropbox.com/oauth2/authorize","https://api.dropboxapi.com/oauth2/token","files.metadata.read files.content.read",true),
        "OneDrive"=>("https://login.microsoftonline.com/common/oauth2/v2.0/authorize","https://login.microsoftonline.com/common/oauth2/v2.0/token","offline_access Files.Read",true),
        "Box"=>("https://account.box.com/api/oauth2/authorize","https://api.box.com/oauth2/token","",false),
        "pCloud"=>("https://my.pcloud.com/oauth2/authorize","https://api.pcloud.com/oauth2_token","",false),
        "Yandex.Disk"=>("https://oauth.yandex.com/authorize","https://oauth.yandex.com/token","cloud_api:disk.read",false),
        "阿里云盘"=>("https://openapi.alipan.com/oauth/authorize","https://openapi.alipan.com/oauth/access_token","user:base,file:all:read",false),
        "百度网盘"=>("https://openapi.baidu.com/oauth/2.0/authorize","https://openapi.baidu.com/oauth/2.0/token","basic,netdisk",false),
        _=>throw new NotSupportedException("这个网盘尚未接入原生 API。")};
    private async Task<JsonElement> Json(string provider,SourceCredentials c,string url,CancellationToken ct,object? body=null)
    {
        if(provider=="pCloud"){if(c.ApiHost is not("api.pcloud.com" or "eapi.pcloud.com"))throw new IOException("pCloud API 区域无效。");url=url.Replace("https://api.pcloud.com/","https://"+c.ApiHost+"/",StringComparison.Ordinal);url+=(url.Contains('?')?'&':'?')+"access_token="+Uri.EscapeDataString(c.Token);}
        using var r=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,url);
        r.Headers.Authorization=new(provider=="Yandex.Disk"?"OAuth":"Bearer",c.Token);if(body!=null)r.Content=JsonContent.Create(body);
        using var response=await http.SendAsync(r,ct);if(!response.IsSuccessStatusCode)throw new IOException($"{provider} API 请求失败（{(int)response.StatusCode}），请检查授权和权限。");
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));var j=doc.RootElement;
        if(provider=="pCloud"&&N(j,"result")!=0)throw new IOException("pCloud 返回错误："+S(j,"error"));return j.Clone();
    }
    public async Task<SourceCredentials> RefreshAsync(string provider,SourceCredentials c,CancellationToken ct)
    {
        if(c.Token.Length>0&&(c.ExpiresAt==null||c.ExpiresAt>DateTimeOffset.UtcNow.AddMinutes(2)))return c;
        if(provider=="123 云盘")return await Authorize123Async(c,ct);
        if(c.RefreshToken.Length==0||c.ClientId.Length==0)throw new IOException("网盘授权已过期，请重新登录。");
        var fields=new Dictionary<string,string>{["client_id"]=c.ClientId,["grant_type"]="refresh_token",["refresh_token"]=c.RefreshToken};if(c.ClientSecret.Length>0)fields["client_secret"]=c.ClientSecret;
        return await ExchangeAsync(provider,c,fields,ct);
    }
    internal async Task<SourceCredentials> ExchangeAsync(string provider,SourceCredentials c,Dictionary<string,string> fields,CancellationToken ct)
    {
        var endpoint=OAuth(provider).Token;
        if(provider=="pCloud"){if(c.ApiHost is not("api.pcloud.com" or "eapi.pcloud.com"))throw new IOException("pCloud API 区域无效。");endpoint=endpoint.Replace("https://api.pcloud.com/","https://"+c.ApiHost+"/",StringComparison.Ordinal);}
        using var r=new HttpRequestMessage(provider=="pCloud"?HttpMethod.Get:HttpMethod.Post,provider=="pCloud"?endpoint+"?"+string.Join('&',fields.Select(x=>Uri.EscapeDataString(x.Key)+"="+Uri.EscapeDataString(x.Value))):endpoint);
        if(provider!="pCloud")r.Content=provider=="阿里云盘"?JsonContent.Create(fields):new FormUrlEncodedContent(fields);
        using var response=await http.SendAsync(r,ct);if(!response.IsSuccessStatusCode)throw new IOException($"{provider} 授权失败（{(int)response.StatusCode}）。请检查应用配置和授权回调地址。");
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));var j=doc.RootElement;var access=S(j,"access_token");if(access.Length==0)throw new IOException("网盘没有返回访问凭据。");
        return c with{Token=access,RefreshToken=S(j,"refresh_token") is {Length:>0} refresh?refresh:c.RefreshToken,ExpiresAt=N(j,"expires_in")>0?DateTimeOffset.UtcNow.AddSeconds(N(j,"expires_in")):null};
    }
    public async Task<ScanResult> ScanAsync(MediaSource source,SourceCredentials c,CancellationToken ct)
    {
        if(IsDomestic(source.Provider))return await ScanDomesticAsync(source,c,ct);
        var provider=source.Provider??"";if(!Supports(provider))throw new NotSupportedException("尚未接入这个网盘的原生 API。");
        var root=Uri.UnescapeDataString(new Uri(source.Location).AbsolutePath.Trim('/'));if(root.Length==0)root=provider switch{"Google Drive"=>"root","Box" or "pCloud"=>"0","Yandex.Disk"=>"disk:/",_=>""};
        var pending=new Queue<string>();pending.Enqueue(root);var seen=new HashSet<string>();var files=new List<MediaItem>();
        void Add(string id,string name,long size)
        {
            if(!Video(name))return;
            var stable=$"cloud://{source.Id}/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(name)}";
            files.Add(NetworkMediaSources.FileItem(source,stable,size) with{RemoteId=id});
        }
        while(pending.TryDequeue(out var folder))
        {
            ct.ThrowIfCancellationRequested();if(!seen.Add(folder))continue;if(seen.Count>5000)throw new IOException("网盘目录超过 5000，请选择更具体的目录。");
            string cursor="";var offset=0;var pages=0;var cursors=new HashSet<string>();
            do
            {
                if(++pages>5000)throw new IOException("网盘分页超过 5000，请缩小扫描范围。");
                JsonElement j;IEnumerable<JsonElement> rows;
                switch(provider)
                {
                    case "Google Drive":
                        j=await Json(provider,c,"https://www.googleapis.com/drive/v3/files?q="+Uri.EscapeDataString("'"+folder.Replace("'","\\'")+"' in parents and trashed = false")+"&pageSize=1000&fields=nextPageToken,files(id,name,mimeType,size)&supportsAllDrives=true&includeItemsFromAllDrives=true"+(cursor.Length>0?"&pageToken="+Uri.EscapeDataString(cursor):""),ct);
                        rows=A(P(j,"files"));foreach(var f in rows){if(S(f,"mimeType")=="application/vnd.google-apps.folder")pending.Enqueue(S(f,"id"));else Add(S(f,"id"),S(f,"name"),N(f,"size"));}cursor=S(j,"nextPageToken");break;
                    case "Dropbox":
                        j=await Json(provider,c,"https://api.dropboxapi.com/2/files/"+(cursor.Length==0?"list_folder":"list_folder/continue"),ct,cursor.Length==0?new{path=folder,recursive=true,include_deleted=false}:new{cursor});
                        foreach(var f in A(P(j,"entries")))if(S(f,".tag")=="file")Add(S(f,"id"),S(f,"name"),N(f,"size"));cursor=S(j,"has_more")=="True"?S(j,"cursor"):"";break;
                    case "OneDrive":
                        var url=cursor.Length>0?cursor:"https://graph.microsoft.com/v1.0/me/drive/"+(folder.Length==0?"root":"items/"+Uri.EscapeDataString(folder))+"/children?$top=200";
                        if(!Uri.TryCreate(url,UriKind.Absolute,out var page)||page.Scheme!="https"||page.Host!="graph.microsoft.com"||page.UserInfo.Length>0)throw new IOException("OneDrive 返回的分页地址无效。");
                        j=await Json(provider,c,url,ct);foreach(var f in A(P(j,"value"))){if(P(f,"folder").ValueKind==JsonValueKind.Object)pending.Enqueue(S(f,"id"));else Add(S(f,"id"),S(f,"name"),N(f,"size"));}cursor=S(j,"@odata.nextLink");break;
                    case "Box":
                        j=await Json(provider,c,$"https://api.box.com/2.0/folders/{Uri.EscapeDataString(folder)}/items?limit=1000&offset={offset}&fields=id,type,name,size",ct);var box=A(P(j,"entries")).ToArray();foreach(var f in box){if(S(f,"type")=="folder")pending.Enqueue(S(f,"id"));else if(S(f,"type")=="file")Add(S(f,"id"),S(f,"name"),N(f,"size"));}offset+=box.Length;cursor=box.Length>0&&offset<N(j,"total_count")?"next":"";break;
                    case "pCloud":
                        j=await Json(provider,c,"https://api.pcloud.com/listfolder?folderid="+Uri.EscapeDataString(folder),ct);foreach(var f in A(P(P(j,"metadata"),"contents"))){if(S(f,"isfolder")=="True")pending.Enqueue(S(f,"folderid"));else Add(S(f,"fileid"),S(f,"name"),N(f,"size"));}cursor="";break;
                    default:
                        j=await Json(provider,c,$"https://cloud-api.yandex.net/v1/disk/resources?path={Uri.EscapeDataString(folder)}&limit=1000&offset={offset}",ct);var embedded=P(j,"_embedded");var disk=A(P(embedded,"items")).ToArray();foreach(var f in disk){if(S(f,"type")=="dir")pending.Enqueue(S(f,"path"));else Add(S(f,"path"),S(f,"name"),N(f,"size"));}offset+=disk.Length;cursor=disk.Length>0&&offset<N(embedded,"total")?"next":"";break;
                }
                if(provider is "Google Drive" or "Dropbox" or "OneDrive"&&cursor.Length>0&&!cursors.Add(cursor))throw new IOException("网盘返回了重复的分页标记。");
            }while(cursor.Length>0);
        }
        return new(files.DistinctBy(x=>x.Id).ToArray(),[]);
    }
    public async Task<PreparedPlayback> ResolveAsync(MediaSource source,MediaItem item,SourceCredentials c,CancellationToken ct)
    {
        if(IsDomestic(source.Provider))return await ResolveDomesticAsync(source,item,c,ct);
        var provider=source.Provider??"";var id=item.RemoteId??throw new IOException("请刷新网盘来源，读取文件编号。");string url;IReadOnlyList<string> headers=[];JsonElement j;
        switch(provider)
        {
            case "Google Drive":url=$"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(id)}?alt=media";headers=["Authorization: Bearer "+c.Token];break;
            case "Dropbox":j=await Json(provider,c,"https://api.dropboxapi.com/2/files/get_temporary_link",ct,new{path=id});url=S(j,"link");break;
            case "OneDrive":j=await Json(provider,c,$"https://graph.microsoft.com/v1.0/me/drive/items/{Uri.EscapeDataString(id)}?%24select=id,%40microsoft.graph.downloadUrl",ct);url=S(j,"@microsoft.graph.downloadUrl");break;
            case "Box":
                using(var request=new HttpRequestMessage(HttpMethod.Get,$"https://api.box.com/2.0/files/{Uri.EscapeDataString(id)}/content"))
                {request.Headers.Authorization=new("Bearer",c.Token);using var response=await (contentHttp??redirectHttp).SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);url=response.Headers.Location?.AbsoluteUri??throw new IOException("Box 文件尚未准备好，请稍后重试。");}break;
            case "pCloud":j=await Json(provider,c,"https://api.pcloud.com/getfilelink?fileid="+Uri.EscapeDataString(id),ct);var host=A(P(j,"hosts")).FirstOrDefault().ToString();url="https://"+host+S(j,"path");break;
            case "Yandex.Disk":j=await Json(provider,c,"https://cloud-api.yandex.net/v1/disk/resources/download?path="+Uri.EscapeDataString(id),ct);url=S(j,"href");break;
            default:throw new NotSupportedException("这个网盘尚未接入原生播放。");
        }
        if(!Uri.TryCreate(url,UriKind.Absolute,out var parsed)||parsed.Scheme!="https"||parsed.UserInfo.Length>0)throw new IOException("网盘没有返回有效的 HTTPS 播放地址。");
        return new(item with{Path=url},headers);
    }
}
