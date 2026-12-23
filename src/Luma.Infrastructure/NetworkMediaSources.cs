using Luma.Core;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
namespace Luma.Infrastructure;

public record SourceCredentials(string Username="",string Password="",string Token="",string UserId="",string ClientId="",string ClientSecret="",string RefreshToken="",DateTimeOffset? ExpiresAt=null,string ConnectUserId="",string ConnectAccessKey="",string ApiHost="api.pcloud.com");
public sealed partial class NetworkMediaSources(HttpClient http,string artworkCache)
{
    private static readonly HashSet<string> Extensions=new(StringComparer.OrdinalIgnoreCase){".mkv",".mp4",".mov",".avi",".m4v",".webm",".ts",".m2ts",".wmv"};
    private static string Id(string source,string path)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source+"|"+path)));
    private static string S(JsonElement x,string key)=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var p)&&p.ValueKind!=JsonValueKind.Null?p.ToString():"";
    private static JsonElement P(JsonElement x,string key)=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var p)?p:default;
    private static IEnumerable<JsonElement> A(JsonElement x)=>x.ValueKind==JsonValueKind.Array?x.EnumerateArray():[];
    private static int? N(JsonElement x,string key)=>int.TryParse(S(x,key),out var n)?n:null;
    private static Uri Root(MediaSource source)
    {
        if(!Uri.TryCreate(source.Kind==SourceKind.Url?source.Location:source.Location.TrimEnd('/')+"/",UriKind.Absolute,out var uri)||uri.Scheme is not("https" or "http"))throw new ArgumentException("请输入完整的 http:// 或 https:// 服务器地址。");
        if(uri.UserInfo.Length>0)throw new ArgumentException("请把账号密码填写在独立字段中。");return uri;
    }
    public static IReadOnlyList<string> Headers(MediaSource source,SourceCredentials credential)=>source.Kind switch {
        SourceKind.Plex=>credential.Token.Length>0?["X-Plex-Token: "+credential.Token]:[],
        SourceKind.Jellyfin or SourceKind.Emby=>credential.Token.Length>0?["X-Emby-Token: "+credential.Token]:[],
        _=>credential.Username.Length>0?["Authorization: Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes(credential.Username+":"+credential.Password))]:[]};
    private HttpRequestMessage Request(MediaSource source,SourceCredentials c,HttpMethod method,string url)
    {
        var request=new HttpRequestMessage(method,url);
        foreach(var header in Headers(source,c)){var colon=header.IndexOf(':');request.Headers.TryAddWithoutValidation(header[..colon],header[(colon+1)..].Trim());}
        request.Headers.TryAddWithoutValidation("X-Emby-Authorization","MediaBrowser Client=\"Winfuse\", Device=\"Windows\", DeviceId=\"Winfuse-Windows\", Version=\"0.6.5\"");return request;
    }
    public async Task<SourceCredentials> AuthenticateAsync(MediaSource source,SourceCredentials credential,CancellationToken ct)
    {
        if(source.Kind==SourceKind.Cloud&&!Directory.Exists(source.Location)&&source.Location.StartsWith("cloud://",StringComparison.OrdinalIgnoreCase))return await new CloudMediaSources(http).RefreshAsync(source.Provider??"",credential,ct);
        if(source.Kind==SourceKind.Emby&&credential.ConnectAccessKey.Length>0)
        {
            using var exchange=Request(source,credential with{Token=credential.ConnectAccessKey},HttpMethod.Get,new Uri(Root(source),"Connect/Exchange?format=json&ConnectUserId="+Uri.EscapeDataString(credential.ConnectUserId)).AbsoluteUri);
            using var exchanged=await http.SendAsync(exchange,ct);exchanged.EnsureSuccessStatusCode();using var json=JsonDocument.Parse(await exchanged.Content.ReadAsStringAsync(ct));
            return credential with{Token=S(json.RootElement,"AccessToken"),UserId=S(json.RootElement,"LocalUserId")};
        }
        if(source.Kind is not(SourceKind.Jellyfin or SourceKind.Emby))return credential;
        if(credential.Token.Length>0)
        {
            if(credential.UserId.Length>0)return credential;
            using var me=Request(source,credential,HttpMethod.Get,new Uri(Root(source),"Users/Me").AbsoluteUri);
            using var found=await http.SendAsync(me,ct);found.EnsureSuccessStatusCode();using var user=JsonDocument.Parse(await found.Content.ReadAsStringAsync(ct));
            var userId=S(user.RootElement,"Id");if(userId.Length==0)throw new IOException("服务器没有返回用户编号，请使用用户账号登录。");
            return credential with{UserId=userId};
        }
        using var request=Request(source,credential,HttpMethod.Post,new Uri(Root(source),"Users/AuthenticateByName").AbsoluteUri);
        request.Content=JsonContent.Create(new{Username=credential.Username,Pw=credential.Password});using var response=await http.SendAsync(request,ct);response.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));var token=S(doc.RootElement,"AccessToken");if(token.Length==0)throw new IOException("服务器没有返回访问凭据。");
        return new("","",token,S(P(doc.RootElement,"User"),"Id"));
    }
    public async Task<ScanResult> ScanAsync(MediaSource source,SourceCredentials credential,CancellationToken ct)
    {
        if(source.Kind==SourceKind.Cloud&&source.Location.StartsWith("cloud://",StringComparison.OrdinalIgnoreCase))return await new CloudMediaSources(http).ScanAsync(source,credential,ct);
        if(source.Kind==SourceKind.Url)
        {
            var url=Root(source).AbsoluteUri;using var request=Request(source,credential,HttpMethod.Head,url);using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if(!response.IsSuccessStatusCode&&response.StatusCode!=HttpStatusCode.MethodNotAllowed)response.EnsureSuccessStatusCode();
            return new([FileItem(source,url,response.Content.Headers.ContentLength??0)],[]);
        }
        if(source.Kind is SourceKind.Jellyfin or SourceKind.Emby)return await ServerAsync(source,credential,ct);
        if(source.Kind==SourceKind.Plex)return await PlexAsync(source,credential,ct);
        if(source.Kind==SourceKind.Ftp)return await FtpAsync(source,credential,ct);
        return await WebDavAsync(source,credential,ct);
    }
    #pragma warning disable SYSLIB0014 // FTP is still a supported native FFmpeg input; do not persist credentials in URLs.
    private async Task<ScanResult> FtpAsync(MediaSource source,SourceCredentials c,CancellationToken ct)
    {
        if(!Uri.TryCreate(source.Location.TrimEnd('/')+"/",UriKind.Absolute,out var root)||root.Scheme!="ftp"||root.UserInfo.Length>0)throw new ArgumentException("请输入 ftp://服务器/目录，账号填写在独立字段中。");
        var pending=new Queue<Uri>();pending.Enqueue(root);var seen=new HashSet<string>();var media=new List<MediaItem>();
        async Task<FtpWebResponse> RequestFtp(Uri uri,string method)
        {var request=(FtpWebRequest)WebRequest.Create(uri);request.Method=method;request.Credentials=new NetworkCredential(c.Username.Length>0?c.Username:"anonymous",c.Password);request.Timeout=20000;request.ReadWriteTimeout=20000;request.UseBinary=true;request.KeepAlive=false;using var registration=ct.Register(request.Abort);return (FtpWebResponse)await request.GetResponseAsync();}
        while(pending.TryDequeue(out var folder))
        {
            ct.ThrowIfCancellationRequested();if(!seen.Add(folder.AbsoluteUri))continue;if(seen.Count>5000)throw new IOException("目录数量超过 5000，请缩小扫描范围。");
            using var list=await RequestFtp(folder,WebRequestMethods.Ftp.ListDirectory);using var reader=new StreamReader(list.GetResponseStream());var rows=(await reader.ReadToEndAsync(ct)).Split('\n',StringSplitOptions.RemoveEmptyEntries);
            foreach(var name in rows.Select(x=>x.TrimEnd('\r')).Where(x=>x is not("." or "..")))
            {
                var child=new Uri(folder,Uri.EscapeDataString(name.Split('/').Last()));if(!child.AbsolutePath.StartsWith(root.AbsolutePath,StringComparison.Ordinal))continue;
                try{using var size=await RequestFtp(child,WebRequestMethods.Ftp.GetFileSize);if(Extensions.Contains(Path.GetExtension(child.AbsolutePath)))media.Add(FileItem(source,child.AbsoluteUri,size.ContentLength));}
                catch(WebException ex) when(ex.Response is FtpWebResponse response&&response.StatusCode==FtpStatusCode.ActionNotTakenFileUnavailable){response.Dispose();pending.Enqueue(new Uri(child.AbsoluteUri.TrimEnd('/')+"/"));}
            }
        }return new(media,[]);
    }
    #pragma warning restore SYSLIB0014
    public static MediaItem FileItem(MediaSource source,string url,long length)
    {
        var uri=new Uri(url);var filename=Uri.UnescapeDataString(uri.Segments.LastOrDefault()??source.Name);var name=Path.GetFileNameWithoutExtension(filename).Replace('.',' ').Replace('_',' ');
        var episode=Regex.Match(name,@"(?i)\bS(?<s>\d{1,2})E(?<e>\d{1,3})\b");var year=Regex.Match(name,@"\b(19\d{2}|20\d{2})\b");
        var cut=episode.Success?episode.Index:year.Success?year.Index:name.Length;var title=name[..cut].Trim(' ','-','(','[');
        return new(){Id=Id(source.Id,url),SourceId=source.Id,Path=url,Title=title.Length>0?title:source.Name,Year=year.Success?int.Parse(year.Value):null,Kind=episode.Success?MediaKind.Episode:MediaKind.Movie,Season=episode.Success?int.Parse(episode.Groups["s"].Value):null,Episode=episode.Success?int.Parse(episode.Groups["e"].Value):null,FileSize=length};
    }
    public static IReadOnlyList<(string Url,bool Directory,long Size)> ParseDav(string xml,Uri root,Uri folder)
    {
        using var reader=System.Xml.XmlReader.Create(new StringReader(xml),new(){DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=20_000_000});var doc=XDocument.Load(reader);XNamespace ns="DAV:";var rows=new List<(string,bool,long)>();
        foreach(var row in doc.Descendants(ns+"response"))
        {
            var href=row.Element(ns+"href")?.Value;if(href==null||!Uri.TryCreate(folder,href,out var uri)||uri.GetLeftPart(UriPartial.Authority)!=root.GetLeftPart(UriPartial.Authority)||!uri.AbsolutePath.StartsWith(root.AbsolutePath,StringComparison.Ordinal)||uri.UserInfo.Length>0)continue;
            var prop=row.Elements(ns+"propstat").FirstOrDefault(x=>(x.Element(ns+"status")?.Value??"").Contains(" 200 "))?.Element(ns+"prop");if(prop==null)continue;
            rows.Add((uri.AbsoluteUri,prop.Element(ns+"resourcetype")?.Element(ns+"collection")!=null,long.TryParse(prop.Element(ns+"getcontentlength")?.Value,out var size)?size:0));
        }return rows;
    }
    private async Task<ScanResult> WebDavAsync(MediaSource source,SourceCredentials c,CancellationToken ct)
    {
        var root=Root(source);var pending=new Queue<Uri>();pending.Enqueue(root);var seen=new HashSet<string>();var media=new List<MediaItem>();
        while(pending.TryDequeue(out var folder))
        {
            if(!seen.Add(folder.AbsoluteUri.TrimEnd('/')))continue;if(seen.Count>5000)throw new IOException("目录数量超过 5000，请选择更具体的影片目录。");
            using var request=Request(source,c,new HttpMethod("PROPFIND"),folder.AbsoluteUri);request.Headers.Add("Depth","1");request.Content=new StringContent("<d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/><d:getcontentlength/></d:prop></d:propfind>",Encoding.UTF8,"application/xml");
            using var response=await http.SendAsync(request,ct);response.EnsureSuccessStatusCode();
            foreach(var row in ParseDav(await response.Content.ReadAsStringAsync(ct),root,folder))
            {if(row.Directory)pending.Enqueue(new Uri(row.Url.TrimEnd('/')+"/"));else if(Extensions.Contains(Path.GetExtension(new Uri(row.Url).AbsolutePath)))media.Add(FileItem(source,row.Url,row.Size));}
        }return new(media.DistinctBy(x=>x.Id).ToArray(),[]);
    }
    private async Task<JsonElement> Json(MediaSource source,SourceCredentials c,string path,CancellationToken ct)
    {using var request=Request(source,c,HttpMethod.Get,new Uri(Root(source),path).AbsoluteUri);using var response=await http.SendAsync(request,ct);response.EnsureSuccessStatusCode();using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));return doc.RootElement.Clone();}
    private async Task<string?> Image(MediaSource source,SourceCredentials c,string path,CancellationToken ct)
    {
        var url=new Uri(Root(source),path).AbsoluteUri;var local=Path.Combine(artworkCache,Id(source.Id,url)+".jpg");if(File.Exists(local))return local;
        try{Directory.CreateDirectory(artworkCache);using var request=Request(source,c,HttpMethod.Get,url);using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);if(!response.IsSuccessStatusCode)return null;
            var bytes=await response.Content.ReadAsByteArrayAsync(ct);if(bytes.Length>15_000_000)return null;await File.WriteAllBytesAsync(local+".tmp",bytes,ct);File.Move(local+".tmp",local,true);return local;}
        catch(HttpRequestException){return null;}
    }
    private async Task<ScanResult> ServerAsync(MediaSource source,SourceCredentials c,CancellationToken ct)
    {
        var media=new List<MediaItem>();var start=0;
        while(true)
        {
            var prefix=c.UserId.Length>0?$"Users/{Uri.EscapeDataString(c.UserId)}/Items":"Items";
            var page=await Json(source,c,$"{prefix}?Recursive=true&IncludeItemTypes=Movie,Episode&Fields=Overview,ProviderIds,MediaSources&StartIndex={start}&Limit=200",ct);
            var values=A(P(page,"Items")).ToArray();if(values.Length==0)break;
            foreach(var x in values)
            {
                var id=S(x,"Id");var episode=S(x,"Type")=="Episode";var providers=P(x,"ProviderIds");var posterId=episode&&S(x,"SeriesId").Length>0?S(x,"SeriesId"):id;
                var matched=providers.ValueKind==JsonValueKind.Object&&providers.EnumerateObject().Any(p=>!string.IsNullOrWhiteSpace(p.Value.ToString()))||S(x,"Overview").Length>0;
                var path=new Uri(Root(source),$"Videos/{id}/stream?static=true").AbsoluteUri;
                media.Add(new(){Id=Id(source.Id,id),SourceId=source.Id,RemoteId=id,Path=path,Title=episode?S(x,"SeriesName"):S(x,"Name"),Kind=episode?MediaKind.Episode:MediaKind.Movie,EpisodeTitle=episode?S(x,"Name"):null,Season=N(x,"ParentIndexNumber"),Episode=N(x,"IndexNumber"),Year=N(x,"ProductionYear"),Overview=S(x,"Overview"),Certification=S(x,"OfficialRating"),
                    DurationSeconds=double.TryParse(S(x,"RunTimeTicks"),out var ticks)?ticks/10_000_000:null,TmdbId=N(providers,"Tmdb"),ImdbId=S(providers,"Imdb") is {Length:>0} imdb?imdb:null,Poster=await Image(source,c,$"Items/{posterId}/Images/Primary?maxWidth=500",ct),Backdrop=await Image(source,c,$"Items/{posterId}/Images/Backdrop/0?maxWidth=1280",ct),MetadataSource=matched?source.Provider??source.Kind.ToString():null,
                    Ratings=[]});
            }
            start+=values.Length;if(start>=(N(page,"TotalRecordCount")??start)||values.Length<200)break;
        }return new(media,[]);
    }
    private async Task<XDocument> Xml(MediaSource source,SourceCredentials c,string path,CancellationToken ct)
    {
        using var request=Request(source,c,HttpMethod.Get,new Uri(Root(source),path).AbsoluteUri);using var response=await http.SendAsync(request,ct);response.EnsureSuccessStatusCode();using var stream=await response.Content.ReadAsStreamAsync(ct);
        using var reader=System.Xml.XmlReader.Create(stream,new(){Async=true,DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=30_000_000});return await XDocument.LoadAsync(reader,LoadOptions.None,ct);
    }
    private async Task<ScanResult> PlexAsync(MediaSource source,SourceCredentials c,CancellationToken ct)
    {
        var media=new List<MediaItem>();var sections=await Xml(source,c,"library/sections",ct);
        foreach(var section in sections.Descendants("Directory").Where(x=>(string?)x.Attribute("type") is "movie" or "show"))
        {
            var type=(string?)section.Attribute("type")=="show"?4:1;var start=0;
            while(true)
            {
                var page=await Xml(source,c,$"library/sections/{(string?)section.Attribute("key")}/all?type={type}&X-Plex-Container-Start={start}&X-Plex-Container-Size=200",ct);var videos=page.Descendants("Video").ToArray();if(videos.Length==0)break;
                foreach(var x in videos)
                {
                    string V(string key)=>(string?)x.Attribute(key)??"";int? Num(string key)=>int.TryParse(V(key),out var n)?n:null;
                    var part=x.Descendants("Part").FirstOrDefault();var key=(string?)part?.Attribute("key");if(key==null)continue;var isEpisode=V("type")=="episode";var path=new Uri(Root(source),key.TrimStart('/')).AbsoluteUri;
                    var guids=x.Elements("Guid").Select(g=>(string?)g.Attribute("id")??"").Append(V("guid")).Append(V("grandparentGuid"));
                    var matched=V("summary").Length>0||guids.Any(g=>new[]{"plex://movie/","plex://show/","plex://episode/","com.plexapp.agents.themoviedb://","com.plexapp.agents.thetvdb://","imdb://","tmdb://","tvdb://"}.Any(prefix=>g.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)));
                    media.Add(new(){Id=Id(source.Id,V("ratingKey")),SourceId=source.Id,RemoteId=V("ratingKey"),Path=path,Title=isEpisode?V("grandparentTitle"):V("title"),EpisodeTitle=isEpisode?V("title"):null,Kind=isEpisode?MediaKind.Episode:MediaKind.Movie,Season=Num("parentIndex"),Episode=Num("index"),Year=Num("year"),Overview=V("summary"),Certification=V("contentRating"),DurationSeconds=double.TryParse(V("duration"),out var ms)?ms/1000:null,FileSize=long.TryParse((string?)part?.Attribute("size"),out var size)?size:0,Poster=V(isEpisode?"grandparentThumb":"thumb") is {Length:>0} poster?await Image(source,c,poster.TrimStart('/'),ct):null,Backdrop=V("art") is {Length:>0} art?await Image(source,c,art.TrimStart('/'),ct):null,MetadataSource=matched?"Plex":null});
                }
                start+=videos.Length;if(videos.Length<200||start>=(int.TryParse((string?)page.Root?.Attribute("totalSize"),out var total)?total:start))break;
            }
        }return new(media,[]);
    }
}
