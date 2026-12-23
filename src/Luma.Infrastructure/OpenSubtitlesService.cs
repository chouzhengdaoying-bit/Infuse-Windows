using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Luma.Core;

namespace Luma.Infrastructure;

public sealed record SubtitleCredentials(string ApiKey, string Username = "", string Password = "");
public sealed record SubtitleResult(long FileId, string FileName, string Release, string Language, int Downloads, bool HearingImpaired);

public sealed class OpenSubtitlesService(HttpClient api, HttpClient files, SubtitleCredentials credentials)
{
    private const int MaxSubtitleBytes = 16 * 1024 * 1024;
    private Uri endpoint = new("https://api.opensubtitles.com/api/v1/");
    private string? token;
    private DateTimeOffset tokenTime;

    public async Task<IReadOnlyList<SubtitleResult>> SearchAsync(MediaItem item, string language, CancellationToken ct)
    {
        RequireKey();
        var query = new Dictionary<string,string> { ["languages"] = language, ["order_by"] = "download_count", ["order_direction"] = "desc" };
        if(item.Kind == MediaKind.Movie && item.ImdbId is {Length:>2} imdb && long.TryParse(imdb.Replace("tt", ""),out var imdbNumber)) query["imdb_id"] = imdbNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        else if(item.Kind == MediaKind.Movie && item.TmdbId is >0) query["tmdb_id"] = item.TmdbId.Value.ToString();
        else query["query"] = item.OriginalTitle ?? item.Title;
        if(item.Kind == MediaKind.Episode)
        {
            query["type"] = "episode";
            if(item.Season is >0)query["season_number"] = item.Season.Value.ToString();
            if(item.Episode is >0)query["episode_number"] = item.Episode.Value.ToString();
        }
        try
        {
            if(File.Exists(item.Path) && await ComputeMovieHashAsync(item.Path, ct) is { } hash) query["moviehash"] = hash;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            // A disconnected share must not prevent lookup using the public title/ID.
        }
        for(int attempt=0;attempt<2;attempt++)
        {
            var uri = "subtitles?" + string.Join('&', query.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
            using var response = await SendApiAsync(HttpMethod.Get,uri,null,ct);EnsureSuccess(response);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken:ct);
            var results = new List<SubtitleResult>();
            if(json.RootElement.TryGetProperty("data", out var data) && data.ValueKind==JsonValueKind.Array)
            foreach(var entry in data.EnumerateArray())
            {
                if(!entry.TryGetProperty("attributes", out var a) || !a.TryGetProperty("files", out var entries) || entries.ValueKind != JsonValueKind.Array) continue;
                foreach(var file in entries.EnumerateArray())
                {
                    if(!file.TryGetProperty("file_id", out var id) || !id.TryGetInt64(out var fileId) || fileId <= 0)continue;
                    var name = Text(file, "file_name"); if(name.Length == 0) name = Text(a, "release");
                    results.Add(new(fileId, name, Text(a,"release"), Text(a,"language"), a.TryGetProperty("download_count",out var downloads)&&downloads.TryGetInt32(out var count)?count:0, a.TryGetProperty("hearing_impaired",out var hi)&&hi.ValueKind==JsonValueKind.True));
                }
            }
            if(results.Count>0||!query.Remove("moviehash"))return results.DistinctBy(result=>result.FileId).Take(100).ToList();
        }
        return [];
    }

    public async Task<string> DownloadAsync(SubtitleResult result, string directory, CancellationToken ct)
    {
        RequireKey();
        if(result.FileId <= 0)throw new ArgumentException("无效的字幕文件。");
        if(credentials.Username.Length > 0 && credentials.Password.Length > 0) await LoginAsync(ct);
        using var response = await SendApiAsync(HttpMethod.Post,"download",new { file_id = result.FileId, sub_format = "srt" },ct); EnsureSuccess(response);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken:ct);
        if(!Uri.TryCreate(Text(json.RootElement,"link"),UriKind.Absolute,out var link) || link.Scheme != "https" || !string.IsNullOrEmpty(link.UserInfo) || !(link.Host.Equals("opensubtitles.com",StringComparison.OrdinalIgnoreCase)||link.Host.EndsWith(".opensubtitles.com",StringComparison.OrdinalIgnoreCase))) throw new IOException("字幕服务返回了无效的下载地址。");
        // The signed file link is downloaded with a separate client: never forward
        // API keys or login tokens to the CDN or to redirects.
        using var download = await files.GetAsync(link,HttpCompletionOption.ResponseHeadersRead,ct); download.EnsureSuccessStatusCode();
        if(download.Content.Headers.ContentLength > MaxSubtitleBytes)throw new IOException("字幕文件过大。");
        await using var stream = await download.Content.ReadAsStreamAsync(ct);using var content = new MemoryStream();var buffer = new byte[8192];
        int read;while((read = await stream.ReadAsync(buffer,ct))>0){if(content.Length+read>MaxSubtitleBytes)throw new IOException("字幕文件过大。");await content.WriteAsync(buffer.AsMemory(0,read),ct);}
        if(content.Length == 0)throw new IOException("下载的字幕文件为空。");
        var bytes=content.ToArray();var prefix=System.Text.Encoding.UTF8.GetString(bytes.AsSpan(0,Math.Min(bytes.Length,256))).TrimStart();
        if(prefix.StartsWith("<!doctype html",StringComparison.OrdinalIgnoreCase)||prefix.StartsWith("<html",StringComparison.OrdinalIgnoreCase))throw new IOException("字幕服务返回了网页，请检查账号额度。");
        Directory.CreateDirectory(directory);var path=Path.Combine(directory,$"opensubtitles-{result.FileId}.srt");await File.WriteAllBytesAsync(path,bytes,ct);return path;
    }

    private async Task LoginAsync(CancellationToken ct)
    {
        if(token != null && DateTimeOffset.UtcNow-tokenTime < TimeSpan.FromHours(11))return;
        using var response=await SendApiAsync(HttpMethod.Post,"login",new{username=credentials.Username,password=credentials.Password},ct);EnsureSuccess(response);
        using var json=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct),cancellationToken:ct);
        token=Text(json.RootElement,"token");if(token.Length==0)throw new IOException("OpenSubtitles 登录失败。");tokenTime=DateTimeOffset.UtcNow;
        var host=Text(json.RootElement,"base_url");if(host is "api.opensubtitles.com" or "vip-api.opensubtitles.com")endpoint=new("https://"+host+"/api/v1/");
    }
    private async Task<HttpResponseMessage> SendApiAsync(HttpMethod method,string path,object? body,CancellationToken ct)
    {
        var target=new Uri(endpoint,path);
        for(int redirects=0;redirects<=3;redirects++)
        {
            using var request=Request(method,target);
            if(body!=null)request.Content=JsonContent.Create(body);
            var response=await api.SendAsync(request,ct);
            var status=(int)response.StatusCode;
            var redirect=status is 307 or 308 || method==HttpMethod.Get && status is 301 or 302;
            if(!redirect || response.Headers.Location==null)return response;
            var next=new Uri(target,response.Headers.Location);response.Dispose();
            if(next.Scheme!="https" || !next.IsDefaultPort || next.UserInfo.Length>0 || next.Host is not ("api.opensubtitles.com" or "vip-api.opensubtitles.com") || !next.AbsolutePath.StartsWith("/api/v1/",StringComparison.Ordinal))throw new IOException("字幕服务返回了无效的 API 地址。");
            target=next;
        }
        throw new IOException("字幕服务重定向过多，请稍后重试。");
    }
    private HttpRequestMessage Request(HttpMethod method,Uri target)
    {
        var request=new HttpRequestMessage(method,target);request.Headers.Add("Api-Key",credentials.ApiKey.Trim());request.Headers.UserAgent.ParseAdd("Winfuse/0.6.0");request.Headers.Accept.Add(new("application/json"));
        if(token!=null)request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);return request;
    }
    private void RequireKey(){if(string.IsNullOrWhiteSpace(credentials.ApiKey))throw new InvalidOperationException("此构建未包含在线字幕服务配置，请使用正式发布版。");}
    private static string Text(JsonElement value,string name)=>value.TryGetProperty(name,out var field)&&field.ValueKind==JsonValueKind.String?field.GetString()??"":"";
    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if(response.IsSuccessStatusCode)return;
        throw new HttpRequestException(response.StatusCode switch{HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden=>"OpenSubtitles 拒绝了请求，请重试或重新登录字幕账号。",HttpStatusCode.TooManyRequests=>"OpenSubtitles 请求过多或下载额度已用尽，请稍后重试。",HttpStatusCode.NotAcceptable=>"这个字幕文件暂时无法下载。",_=>$"OpenSubtitles 暂时无法访问（{(int)response.StatusCode}）。"},null,response.StatusCode);
    }

    public static async Task<string?> ComputeMovieHashAsync(string path,CancellationToken ct)
    {
        await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,65536,true);if(stream.Length<131072)return null;
        ulong hash=(ulong)stream.Length;var bytes=new byte[65536];await stream.ReadExactlyAsync(bytes,ct);hash=AddBlock(hash,bytes);stream.Seek(-65536,SeekOrigin.End);await stream.ReadExactlyAsync(bytes,ct);hash=AddBlock(hash,bytes);return hash.ToString("x16");
    }
    private static ulong AddBlock(ulong hash,byte[] bytes){unchecked{for(int i=0;i<bytes.Length;i+=8)hash+=BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(i,8));return hash;}}
}
