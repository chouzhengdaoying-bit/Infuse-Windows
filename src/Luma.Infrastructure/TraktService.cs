using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Luma.Core;
namespace Luma.Infrastructure;
public record TraktToken(string AccessToken,string RefreshToken,DateTimeOffset ExpiresAt,string? ClientId=null,string? RedirectUri=null);
public record TraktDevice(string DeviceCode,string UserCode,string VerificationUrl,int ExpiresIn,int Interval);
public record TraktSyncResult(IReadOnlyList<string> WatchedIds,int Uploaded,TraktToken Token);
public record TraktProfile(string Username,string Name,string? Avatar,TraktToken Token);
public sealed class TraktService(HttpClient http,string clientId,string clientSecret="",string? redirectUri=null)
{
    private readonly Dictionary<string,JsonElement> episodeIds=new();
    public async Task<TraktProfile> ProfileAsync(TraktToken token,CancellationToken ct)
    {
        token=await RefreshAsync(token,ct);
        using var response=await Request("users/settings",null,ct,token.AccessToken);
        var user=P(await Json(response,ct),"user");
        var username=S(user,"username");if(username.Length==0)throw new IOException("Trakt 没有返回账号资料。");
        var avatar=S(P(P(user,"images"),"avatar"),"full");
        return new(username,S(user,"name"),Uri.TryCreate(avatar,UriKind.Absolute,out var uri)&&uri.Scheme==Uri.UriSchemeHttps?uri.AbsoluteUri:null,token);
    }
    public async Task<TraktToken> RefreshAsync(TraktToken token,CancellationToken ct)
    {
        if(token.ExpiresAt>DateTimeOffset.UtcNow.AddMinutes(1))return token;
        var body=new Dictionary<string,string>{["refresh_token"]=token.RefreshToken,["client_id"]=clientId,["grant_type"]="refresh_token",["redirect_uri"]=redirectUri??"urn:ietf:wg:oauth:2.0:oob"};
        if(redirectUri==null&&clientSecret.Length>0)body["client_secret"]=clientSecret;
        using var response=await Request("oauth/token",body,ct);
        return Token(await Json(response,ct));
    }
    public async Task<TraktToken> ExchangeAsync(TraktPkce login,string code,CancellationToken ct)
    {
        if(login.Client!=clientId||login.Redirect.AbsoluteUri!=redirectUri)throw new ArgumentException("Trakt 登录配置不匹配。");
        using var response=await Request("oauth/token",new{client_id=clientId,code,code_verifier=login.Verifier,redirect_uri=redirectUri,grant_type="authorization_code"},ct);
        return Token(await Json(response,ct));
    }
    public async Task<TraktToken> ScrobbleAsync(MediaItem item,TraktToken token,string action,double progress,CancellationToken ct)
    {
        if(action is not("start" or "pause" or "stop"))throw new ArgumentException("Invalid scrobble action",nameof(action));
        if(!double.IsFinite(progress))throw new ArgumentException("Invalid progress",nameof(progress));
        if(item.TmdbId==null&&string.IsNullOrWhiteSpace(item.ImdbId))return token;
        token=await RefreshAsync(token,ct);
        object ids=new Dictionary<string,object?> { [item.TmdbId.HasValue?"tmdb":"imdb"]=item.TmdbId.HasValue?item.TmdbId.Value:item.ImdbId };
        if(item.Kind==MediaKind.Episode)
        {
            if(item.Season==null||item.Episode==null)return token;
            var key=$"{item.TmdbId}|{item.ImdbId}|{item.Season}|{item.Episode}";
            if(!episodeIds.TryGetValue(key,out var episode))
            {
                var provider=item.TmdbId.HasValue?"tmdb":"imdb";var identifier=item.TmdbId.HasValue?item.TmdbId.ToString():item.ImdbId;
                using var search=await Request($"search/{provider}/{Uri.EscapeDataString(identifier!)}?type=show",null,ct,token.AccessToken);
                var match=A(await Json(search,ct)).Select(x=>P(P(x,"show"),"ids")).FirstOrDefault();var showId=S(match,"trakt");
                if(showId.Length==0)return token;
                using var detail=await Request($"shows/{showId}/seasons/{item.Season}/episodes/{item.Episode}",null,ct,token.AccessToken);
                episode=P(await Json(detail,ct),"ids");if(episode.ValueKind!=JsonValueKind.Object)throw new IOException("Trakt 没有返回这一集的编号。");episodeIds[key]=episode;
            }
            ids=episode;
        }
        var payload=new Dictionary<string,object?>{[item.Kind==MediaKind.Episode?"episode":"movie"]=new{ids},["progress"]=Math.Clamp(progress,0,100),["app_version"]="0.6.13"};
        using var result=await Request("scrobble/"+action,payload,ct,token.AccessToken);
        // A completed item can already have been recorded during this session.
        if(result.StatusCode!=HttpStatusCode.Conflict)result.EnsureSuccessStatusCode();return token;
    }
    private static string S(JsonElement x,string key)=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var p)?p.ToString():"";
    private static JsonElement P(JsonElement x,string key)=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var p)?p:default;
    private static IEnumerable<JsonElement> A(JsonElement x)=>x.ValueKind==JsonValueKind.Array?x.EnumerateArray():[];
    private async Task<HttpResponseMessage> Request(string path,object? body,CancellationToken ct,string? token=null)
    {var request=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,(path.StartsWith("oauth/",StringComparison.Ordinal)?"https://auth.trakt.tv/":"https://api.trakt.tv/")+path);request.Headers.UserAgent.ParseAdd("Winfuse/0.6.13");request.Headers.Accept.ParseAdd("application/json");request.Headers.Add("trakt-api-version","2");request.Headers.Add("trakt-api-key",clientId);if(token!=null)request.Headers.Authorization=new("Bearer",token);if(body!=null)request.Content=JsonContent.Create(body);try{return await http.SendAsync(request,ct);}finally{request.Dispose();}}
    private static async Task<JsonElement> Json(HttpResponseMessage response,CancellationToken ct)
    {
        if(!response.IsSuccessStatusCode)
        {
            var reason="请求未成功";
            if(response.Content.Headers.ContentType?.MediaType=="application/json")
            {
                try{using var body=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));reason=S(body.RootElement,"error") switch
                    {"invalid_grant"=>"授权码或登录会话已失效，请重新连接", "invalid_client"=>"应用标识未被接受", "invalid_request"=>"授权请求参数未被接受", "access_denied"=>"账号未授予访问权限", "unsupported_grant_type"=>"授权方式未被接受",_=>"服务拒绝了请求"};}
                catch(JsonException){}
            }
            else if(response.StatusCode==HttpStatusCode.Forbidden)reason="服务访问被拒绝，请检查网络代理或服务限制";
            else if((int)response.StatusCode==429)reason="请求过于频繁，请稍后重试";
            throw new IOException($"Trakt：{reason}（HTTP {(int)response.StatusCode}）。");
        }
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));return doc.RootElement.Clone();
    }
    public async Task<TraktDevice> DeviceAsync(CancellationToken ct)
    {using var response=await Request("oauth/device/code",new{client_id=clientId},ct);var j=await Json(response,ct);return new(S(j,"device_code"),S(j,"user_code"),S(j,"verification_url"),int.Parse(S(j,"expires_in")),int.Parse(S(j,"interval")));}
    private TraktToken Token(JsonElement j)
    {
        var access=S(j,"access_token");var refresh=S(j,"refresh_token");
        if(access.Length==0||refresh.Length==0||!j.TryGetProperty("created_at",out var created)||!created.TryGetInt64(out var timestamp)||!j.TryGetProperty("expires_in",out var expires)||!expires.TryGetDouble(out var seconds)||!double.IsFinite(seconds)||seconds<=0)
            throw new IOException("Trakt 返回的登录凭据不完整，请重新连接。");
        return new(access,refresh,DateTimeOffset.FromUnixTimeSeconds(timestamp).AddSeconds(seconds),clientId,redirectUri);
    }
    public async Task<TraktToken> AuthorizeAsync(TraktDevice device,CancellationToken ct)
    {
        var until=DateTimeOffset.UtcNow.AddSeconds(device.ExpiresIn);var interval=Math.Max(5,device.Interval);
        while(DateTimeOffset.UtcNow<until){await Task.Delay(TimeSpan.FromSeconds(interval),ct);using var response=await Request("oauth/device/token",new{code=device.DeviceCode,client_id=clientId,client_secret=clientSecret},ct);
            if(response.IsSuccessStatusCode)return Token(await Json(response,ct));if(response.StatusCode==(HttpStatusCode)429){interval+=5;continue;}if(response.StatusCode==HttpStatusCode.BadRequest)continue;throw new IOException("Trakt 授权已被拒绝或过期。");}
        throw new TimeoutException("Trakt 授权已过期，请重新连接。");
    }
    public async Task<TraktSyncResult> SyncAsync(IReadOnlyList<MediaItem> media,TraktToken token,CancellationToken ct)
    {
        token=await RefreshAsync(token,ct);
        using var movieResponse=await Request("sync/watched/movies",null,ct,token.AccessToken);var movies=await Json(movieResponse,ct);
        using var showResponse=await Request("sync/watched/shows",null,ct,token.AccessToken);var shows=await Json(showResponse,ct);
        var movieIds=A(movies).Select(x=>S(P(P(x,"movie"),"ids"),"tmdb")).ToHashSet();var imdbIds=A(movies).Select(x=>S(P(P(x,"movie"),"ids"),"imdb")).ToHashSet();var episodes=new HashSet<string>();
        foreach(var show in A(shows)){var id=S(P(P(show,"show"),"ids"),"tmdb");foreach(var season in A(P(show,"seasons")))foreach(var episode in A(P(season,"episodes")))episodes.Add(id+"/"+S(season,"number")+"/"+S(episode,"number"));}
        bool Remote(MediaItem x)=>x.Kind==MediaKind.Movie?(x.TmdbId!=null&&movieIds.Contains(x.TmdbId.ToString()!)||x.ImdbId!=null&&imdbIds.Contains(x.ImdbId)):x.TmdbId!=null&&episodes.Contains($"{x.TmdbId}/{x.Season}/{x.Episode}");
        var watched=media.Where(Remote).Select(x=>x.Id).ToArray();var upload=media.Where(x=>x.Watched&&!Remote(x)&&x.TmdbId!=null).ToArray();
        if(upload.Length>0)
        {
            var payload=new{movies=upload.Where(x=>x.Kind==MediaKind.Movie).Select(x=>new{ids=new{tmdb=x.TmdbId}}).ToArray(),shows=upload.Where(x=>x.Kind==MediaKind.Episode).GroupBy(x=>x.TmdbId).Select(g=>new{ids=new{tmdb=g.Key},seasons=g.GroupBy(x=>x.Season).Select(s=>new{number=s.Key,episodes=s.Select(x=>new{number=x.Episode}).ToArray()}).ToArray()}).ToArray()};
            using var response=await Request("sync/history",payload,ct,token.AccessToken);response.EnsureSuccessStatusCode();
        }
        return new(watched,upload.Length,token);
    }
}
