using Luma.Core;
using Luma.Infrastructure;
using System.Net;
using static ServiceIntegrationChecks;

internal static class CloudIntegrationChecks
{
    public static async Task RunAsync(Action<bool,string> check)
    {
        foreach(var provider in new[]{"Google Drive","Dropbox","OneDrive","Box","pCloud","Yandex.Disk"})
        {
            using var cloudHttp=new HttpClient(new Fixture((r,body)=>
            {
                if(r.Headers.Authorization?.Parameter!="cloud-fixture"&&provider!="pCloud")throw new Exception("Cloud authorization missing");
                var path=r.RequestUri!.AbsolutePath;var q=Query(r.RequestUri.Query);string json;
                if(path.EndsWith("/get_temporary_link"))json="""{"link":"https://cdn.test/file.mkv"}""";
                else if(path.EndsWith("/getfilelink"))json="""{"result":0,"hosts":["cdn.test"],"path":"/file.mkv"}""";
                else if(path.EndsWith("/download"))json="""{"href":"https://cdn.test/file.mkv"}""";
                else if(path.EndsWith("/content")){var redirect=new HttpResponseMessage(HttpStatusCode.Found);redirect.Headers.Location=new("https://cdn.test/file.mkv");return Task.FromResult(redirect);}
                else if(path.Contains("/drive/items/"))json="""{"@microsoft.graph.downloadUrl":"https://cdn.test/file.mkv"}""";
                else json=provider switch{
                    "Google Drive"=>q.ContainsKey("pageToken")?"""{"files":[{"id":"f2","name":"Other.2023.mp4","mimeType":"video/mp4","size":"200"}]}""":"""{"nextPageToken":"second","files":[{"id":"f1","name":"Film.2024.mkv","mimeType":"video/x-matroska","size":"100"},{"id":"txt","name":"notes.txt","mimeType":"text/plain"}]}""",
                    "Dropbox"=>path.EndsWith("/continue")?"""{"has_more":false,"entries":[{".tag":"file","id":"f2","name":"Other.2023.mp4","size":200}]}""":"""{"has_more":true,"cursor":"second","entries":[{".tag":"file","id":"f1","name":"Film.2024.mkv","size":100}]}""",
                    "OneDrive"=>q.ContainsKey("page")?"""{"value":[{"id":"f2","name":"Other.2023.mp4","size":200}]}""":"""{"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/drive/root/children?page=2","value":[{"id":"f1","name":"Film.2024.mkv","size":100}]}""",
                    "Box"=>q.GetValueOrDefault("offset")=="1"?"""{"total_count":2,"entries":[{"type":"file","id":"f2","name":"Other.2023.mp4","size":200}]}""":"""{"total_count":2,"entries":[{"type":"file","id":"f1","name":"Film.2024.mkv","size":100}]}""",
                    "pCloud"=>"""{"result":0,"metadata":{"contents":[{"isfolder":false,"fileid":1,"name":"Film.2024.mkv","size":100},{"isfolder":false,"fileid":2,"name":"Other.2023.mp4","size":200}]}}""",
                    _=>q.GetValueOrDefault("offset")=="1"?"""{"_embedded":{"total":2,"items":[{"type":"file","path":"disk:/Other.2023.mp4","name":"Other.2023.mp4","size":200}]}}""":"""{"_embedded":{"total":2,"items":[{"type":"file","path":"disk:/Film.2024.mkv","name":"Film.2024.mkv","size":100}]}}"""};
                return Task.FromResult(Json(json));
            }));
            var cloud=new CloudMediaSources(cloudHttp,cloudHttp);var source=new MediaSource("cloud","Cloud",SourceKind.Cloud,"cloud://native/",provider);var credential=new SourceCredentials(Token:"cloud-fixture");
            var files=await cloud.ScanAsync(source,credential,default);var again=await cloud.ScanAsync(source,credential,default);
            check(files.Items.Count==2&&files.Items.Select(x=>x.Id).SequenceEqual(again.Items.Select(x=>x.Id))&&files.Items.All(x=>x.Path.StartsWith("cloud://")&&!x.Path.Contains(credential.Token)&&!x.HasMetadata),provider+" native API pagination, stable IDs, Other classification and no persisted tokens");
            var playback=await cloud.ResolveAsync(source,files.Items[0],credential,default);
            check(playback.Media.Path.StartsWith("https://")&&(provider=="Google Drive"?playback.Headers.Count==1:playback.Headers.Count==0),provider+" resolves playback at open time; CDN URLs have no account headers");
        }
        bool pkce=false;using var oauthHttp=new HttpClient(new Fixture((r,body)=>{var form=Query(body);pkce=form.ContainsKey("code_verifier")&&form["grant_type"]=="authorization_code"&&form["code"]=="fixture-code";return Task.FromResult(Json("""{"access_token":"oauth-fixture","refresh_token":"refresh","expires_in":3600}"""));}));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));Task? callback=null;
        var authorized=await new CloudOAuth(oauthHttp).AuthorizeAsync("Google Drive",new(ClientId:"fixture-client"),url=>
        {
            var q=Query(url.Query);check(q.GetValueOrDefault("code_challenge_method")=="S256"&&q.ContainsKey("state"),"native cloud login supplies PKCE S256 and a random state");
            callback=Task.Run(async()=>{using var browser=new HttpClient();using var bad=await browser.GetAsync(CloudOAuth.RedirectUri+"?state=invalid&code=wrong");check(bad.StatusCode==HttpStatusCode.BadRequest,"OAuth rejects unrelated callbacks while keeping the valid login pending");using var good=await browser.GetAsync(CloudOAuth.RedirectUri+"?state="+q["state"]+"&code=fixture-code");good.EnsureSuccessStatusCode();});return Task.CompletedTask;
        },deadline.Token);await callback!;
        check(pkce&&authorized.Token=="oauth-fixture"&&authorized.RefreshToken=="refresh","OAuth exchanges matching callbacks with the verifier and retains refresh credentials");
        using var regionHttp=new HttpClient(new Fixture((r,b)=>{if(r.RequestUri!.Host!="eapi.pcloud.com")throw new Exception("pCloud region was lost");return Task.FromResult(Json(r.RequestUri.AbsolutePath=="/oauth2_token"?"""{"access_token":"eu-token"}""":"""{"result":0,"metadata":{"contents":[]}}"""));}));
        Task? regionCallback=null;var european=await new CloudOAuth(regionHttp).AuthorizeAsync("pCloud",new(ClientId:"fixture-client"),url=>{var state=Query(url.Query)["state"];regionCallback=Task.Run(async()=>{using var browser=new HttpClient();using var response=await browser.GetAsync(CloudOAuth.RedirectUri+"?state="+state+"&code=eu-code&hostname=eapi.pcloud.com");response.EnsureSuccessStatusCode();});return Task.CompletedTask;},deadline.Token);await regionCallback!;
        await new CloudMediaSources(regionHttp).ScanAsync(new("eu","pCloud",SourceKind.Cloud,"cloud://native/","pCloud"),european,default);
        check(european.ApiHost=="eapi.pcloud.com"&&european.Token=="eu-token","pCloud OAuth retains the European region for token exchange and file requests");
        using var refreshHttp=new HttpClient(new Fixture((r,body)=>{if(Query(body).GetValueOrDefault("grant_type")!="refresh_token")throw new Exception("Wrong grant");return Task.FromResult(Json("""{"access_token":"fresh","expires_in":3600}"""));}));
        var refreshed=await new CloudMediaSources(refreshHttp).RefreshAsync("Dropbox",new(Token:"old",ClientId:"client",RefreshToken:"retain",ExpiresAt:DateTimeOffset.UtcNow.AddHours(-1)),default);
        check(refreshed.Token=="fresh"&&refreshed.RefreshToken=="retain","cloud access tokens refresh without losing a retained refresh token");
        using var unsafeHttp=new HttpClient(new Fixture((r,b)=>Task.FromResult(Json("""{"value":[],"@odata.nextLink":"http://graph.microsoft.com/insecure"}"""))));
        try{await new CloudMediaSources(unsafeHttp).ScanAsync(new("x","Cloud",SourceKind.Cloud,"cloud://native/","OneDrive"),new(Token:"test"),default);throw new Exception("Insecure pagination accepted");}catch(IOException){check(true,"cloud pagination rejects insecure destinations before forwarding credentials");}
        await DomesticCloudChecks.RunAsync(check);
    }
}
