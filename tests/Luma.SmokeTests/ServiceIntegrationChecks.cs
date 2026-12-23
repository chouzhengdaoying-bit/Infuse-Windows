using Luma.Core;
using Luma.Infrastructure;
using System.Net;
using System.Text;
using System.Text.Json;
using NSec.Cryptography;

internal static class ServiceIntegrationChecks
{
    internal static HttpResponseMessage Json(string body)=>new(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/json")};
    internal static Dictionary<string,string> Query(string value)=>value.TrimStart('?').Split('&').Select(x=>x.Split('=',2)).Where(x=>x.Length==2).ToDictionary(x=>WebUtility.UrlDecode(x[0]),x=>WebUtility.UrlDecode(x[1]));
    private static byte[] B64(string value)=>Convert.FromBase64String(value.Replace('-','+').Replace('_','/').PadRight((value.Length+3)/4*4,'='));
    public static async Task RunAsync(Action<bool,string> check,string root)
    {
        JsonElement jwk=default;bool jwtVerified=false;
        using var discoveryHttp=new HttpClient(new Fixture((r,body)=>
        {
            var path=r.RequestUri!.AbsolutePath;HttpResponseMessage response;
            if(path.EndsWith("/pins")){using var d=JsonDocument.Parse(body);jwk=d.RootElement.GetProperty("jwk").Clone();if(!d.RootElement.GetProperty("strong").GetBoolean())throw new Exception("Weak PIN");response=Json("{\"id\":123,\"code\":\"fixture-code\"}");}
            else if(path.EndsWith("/pins/123"))
            {
                var jwt=Query(r.RequestUri.Query)["deviceJWT"].Split('.');using var header=JsonDocument.Parse(B64(jwt[0]));using var claims=JsonDocument.Parse(B64(jwt[1]));
                var pub=PublicKey.Import(SignatureAlgorithm.Ed25519,B64(jwk.GetProperty("x").GetString()!),KeyBlobFormat.RawPublicKey);
                jwtVerified=header.RootElement.GetProperty("kid").GetString()==jwk.GetProperty("kid").GetString()&&claims.RootElement.GetProperty("aud").GetString()=="plex.tv"&&SignatureAlgorithm.Ed25519.Verify(pub,Encoding.UTF8.GetBytes(jwt[0]+"."+jwt[1]),B64(jwt[2]));
                response=Json("{\"authToken\":\"account-fixture\"}");
            }
            else if(path.EndsWith("/resources")){if(r.Headers.GetValues("X-Plex-Token").Single()!="account-fixture")throw new Exception("Account token missing");response=Json("""[{"name":"NAS","clientIdentifier":"nas","provides":"server","accessToken":"server-fixture","connections":[{"uri":"https://relay.test","relay":true,"local":false},{"uri":"https://remote.test","relay":false,"local":false},{"uri":"http://192.0.2.1:32400","relay":false,"local":true},{"uri":"https://user:password@bad.test","local":true}]},{"name":"Player","provides":"player","connections":[]}]""");}
            else if(path.EndsWith("/user/authenticate")){using var d=JsonDocument.Parse(body);if(d.RootElement.GetProperty("nameOrEmail").GetString()!="fixture-user"||!r.Headers.Contains("X-Application"))throw new Exception("Connect authentication invalid");response=Json("{\"ConnectUserId\":\"connect-user\",\"ConnectAccessToken\":\"connect-token\"}");}
            else if(path.EndsWith("/servers")){if(!r.Headers.Contains("X-Connect-UserToken"))throw new Exception("Connect header missing");response=Json("""[{"Name":"Emby NAS","SystemId":"e","LocalAddress":"http://192.0.2.2:8096","Url":"https://emby.test","AccessKey":"exchange-key"}]""");}
            else throw new Exception("Unexpected discovery endpoint");
            return Task.FromResult(response);
        }));
        var discovery=new MediaServerDiscovery(discoveryHttp);using(var login=await discovery.BeginPlexAsync(default))
        {
            var servers=await discovery.CompletePlexAsync(login,default);
            check(jwtVerified&&login.AuthorizationUrl.Contains("fixture-code"),"Plex PIN uses an actual Ed25519 signed device JWT");
            check(servers.Count==1&&servers[0].Addresses[0]=="http://192.0.2.1:32400"&&servers[0].Addresses.Count==3&&servers[0].Credentials.Token=="server-fixture","Plex discovery prefers local connections and keeps server-specific tokens");
        }
        var emby=await discovery.EmbyServersAsync("fixture-user","fixture-password",default);
        check(emby.Count==1&&emby[0].Credentials.ConnectUserId=="connect-user"&&emby[0].Credentials.ConnectAccessKey=="exchange-key","Emby Connect discovers servers with exchange credentials");
        bool transcoding=false,stopped=false,profile=false;string? transcodeOverride=null;
        using var serverHttp=new HttpClient(new Fixture((r,body)=>
        {
            var path=r.RequestUri!.AbsolutePath;HttpResponseMessage response;
            if(path.EndsWith("Connect/Exchange")){if(r.Headers.GetValues("X-Emby-Token").Single()!="exchange-key")throw new Exception("Wrong exchange token");response=Json("{\"AccessToken\":\"local-token\",\"LocalUserId\":\"local-user\"}");}
            else if(path.EndsWith("Users/Me"))response=Json("{\"Id\":\"local-user\"}");
            else if(path.EndsWith("PlaybackInfo"))
            {
                using var d=JsonDocument.Parse(body);var j=d.RootElement;profile=j.GetProperty("userId").GetString()=="local-user"&&j.GetProperty("deviceProfile").GetProperty("maxStreamingBitrate").GetInt32()==8_000_000;transcoding=!j.GetProperty("enableDirectPlay").GetBoolean();
                response=transcodeOverride!=null?Json(JsonSerializer.Serialize(new{PlaySessionId="session1",MediaSources=new[]{new{Id="m1",SupportsTranscoding=true,TranscodingUrl=transcodeOverride}}})):Json(transcoding?"""{"PlaySessionId":"session1","MediaSources":[{"Id":"m1","SupportsDirectPlay":false,"SupportsTranscoding":true,"TranscodingUrl":"Videos/e1/master.m3u8?playSessionId=session1"}]}""":"""{"PlaySessionId":"session1","MediaSources":[{"Id":"m1","SupportsDirectPlay":true}]}""");
            }
            else if(path.EndsWith("ActiveEncodings")){stopped=r.Method==HttpMethod.Delete&&r.RequestUri.Query.Contains("session1");response=Json("{}");}
            else if(path.Contains("/transcode/universal/stop")){stopped=true;response=Json("{}");}
            else throw new Exception("Unexpected server endpoint");return Task.FromResult(response);
        }));
        var network=new NetworkMediaSources(serverHttp,"");var source=new MediaSource("e","Emby",SourceKind.Emby,"https://emby.test/server/");var credential=await network.AuthenticateAsync(source,emby[0].Credentials,default);
        check(credential.Token=="local-token"&&credential.UserId=="local-user"&&credential.ConnectAccessKey=="exchange-key","Emby Connect exchanges credentials for local playback");
        var user=await network.AuthenticateAsync(source,new(Token:"local-token"),default);check(user.UserId=="local-user","token login resolves the user ID for playback negotiation");
        var item=new MediaItem{Id="remote",Title="Remote",Path="https://emby.test/server/file.mkv",SourceId=source.Id,RemoteId="e1"};
        var direct=await network.PreparePlaybackAsync(source,item,credential,"自动",8_000_000,default);
        check(profile&&!transcoding&&direct.Media.Path.Contains("server/Videos/e1/stream")&&direct.StopUrl==null&&!direct.Media.Path.Contains("local-token"),"automatic server playback negotiates direct play without persisting tokens");
        var converted=await network.PreparePlaybackAsync(source,item,credential,"转码",8_000_000,default);await network.StopPlaybackAsync(source,converted,credential,default);
        check(transcoding&&converted.Media.Path.Contains("server/Videos/e1/master.m3u8")&&converted.SessionId=="session1"&&stopped,"server HLS respects bitrate/profile and cleans up its exact session");
        transcodeOverride="/server/Videos/e1/master.m3u8";var rooted=await network.PreparePlaybackAsync(source,item,credential,"转码",8_000_000,default);
        check(new Uri(rooted.Media.Path).AbsolutePath=="/server/Videos/e1/master.m3u8","server HLS keeps a rooted virtual-directory path without duplication");
        transcodeOverride="https://unrelated.test/master.m3u8";try{await network.PreparePlaybackAsync(source,item,credential,"转码",8_000_000,default);throw new Exception("Cross-server URL accepted");}catch(IOException){check(true,"server playback rejects unrelated transcode URLs before supplying credentials");}transcodeOverride=null;
        stopped=false;var plexSource=source with{Kind=SourceKind.Plex};var plex=await network.PreparePlaybackAsync(plexSource,item,new(Token:"plex-token"),"转码",8_000_000,default);await network.StopPlaybackAsync(plexSource,plex,new(Token:"plex-token"),default);
        check(plex.Media.Path.Contains("start.m3u8")&&plex.Media.Path.Contains("maxVideoBitrate=8000")&&stopped,"Plex explicit HLS transcode creates and cleans up an isolated session");

        int searches=0,details=0,reports=0;bool episodeId=false,progressClamp=false,refreshed=false;
        using var traktHttp=new HttpClient(new Fixture((r,body)=>
        {
            var path=r.RequestUri!.AbsolutePath;HttpResponseMessage response;
            if(path=="/oauth/token"){refreshed=true;response=Json("{\"access_token\":\"new-token\",\"refresh_token\":\"new-refresh\",\"created_at\":"+DateTimeOffset.UtcNow.ToUnixTimeSeconds()+",\"expires_in\":3600}");}
            else
            {
                if(r.Headers.Authorization?.Parameter!="new-token"||!r.Headers.Contains("trakt-api-key"))throw new Exception("Trakt authentication missing");
                if(path=="/search/tmdb/42"){searches++;response=Json("""[{"show":{"ids":{"trakt":100,"tmdb":42}}}]""");}
                else if(path=="/shows/100/seasons/2/episodes/3"){details++;response=Json("""{"ids":{"trakt":12345,"tmdb":54321}}""");}
                else if(path.StartsWith("/scrobble/")){reports++;using var d=JsonDocument.Parse(body);episodeId=d.RootElement.GetProperty("episode").GetProperty("ids").GetProperty("tmdb").GetInt32()==54321;progressClamp|=d.RootElement.GetProperty("progress").GetDouble()==100;response=reports==3?new(HttpStatusCode.Conflict):Json("{}");}
                else throw new Exception("Unexpected Trakt endpoint");
            }
            return Task.FromResult(response);
        }));
        var trakt=new TraktService(traktHttp,"fixture-client","fixture-secret");var token=new TraktToken("expired","refresh",DateTimeOffset.UtcNow.AddMinutes(-1));var episode=item with{Kind=MediaKind.Episode,TmdbId=42,Season=2,Episode=3};
        foreach(var action in new[]{"start","pause","stop"})token=await trakt.ScrobbleAsync(episode,token,action,101,default);
        check(refreshed&&token.AccessToken=="new-token"&&reports==3&&progressClamp,"Trakt refreshes tokens, reports start/pause/stop and accepts a duplicate stop");
        check(episodeId&&searches==1&&details==1,"Trakt uses the episode identity instead of the series ID and caches its mapping");
        await trakt.ScrobbleAsync(item,token,"start",0,default);check(reports==3,"unmatched media does not scrobble an invented identity");
        await CloudIntegrationChecks.RunAsync(check);

        var data=Enumerable.Range(0,1024).Select(i=>(byte)i).ToArray();await using var gateway=new NfsPlaybackGateway((s,m,c)=>new MemoryStream(data,false));
        var nfsSource=new MediaSource("nfs","NAS",SourceKind.Nfs,"nfs://nas/export");var local=await gateway.RegisterAsync(nfsSource,item with{RemoteId="Film.mkv"},new(),default);using var client=new HttpClient();
        using var range=new HttpRequestMessage(HttpMethod.Get,local.Path);range.Headers.Range=new(100,199);using var partial=await client.SendAsync(range);
        check(new Uri(local.Path).Host=="127.0.0.1"&&partial.StatusCode==HttpStatusCode.PartialContent&&(await partial.Content.ReadAsByteArrayAsync()).SequenceEqual(data[100..200]),"NFS localhost gateway serves precise byte ranges for seeking");
        using var head=new HttpRequestMessage(HttpMethod.Head,local.Path);using var header=await client.SendAsync(head);check(header.Content.Headers.ContentLength==1024&&(await header.Content.ReadAsByteArrayAsync()).Length==0,"NFS gateway HEAD returns size without a media body");
        gateway.Clear();using var expired=await client.GetAsync(local.Path);check(expired.StatusCode==HttpStatusCode.NotFound,"closed NFS sessions revoke private playback URLs");
        try{NfsMediaSource.Address(nfsSource with{Location="nfs://user:password@nas/export"});throw new Exception("NFS embedded password accepted");}catch(ArgumentException){check(true,"NFS keeps credentials outside source URLs");}
    }
    internal sealed class Fixture(Func<HttpRequestMessage,string,Task<HttpResponseMessage>> respond):HttpMessageHandler
    {protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)=>await respond(r,r.Content==null?"":await r.Content.ReadAsStringAsync(ct));}
}
