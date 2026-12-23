using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;
using static ServiceIntegrationChecks;

internal static class DomesticCloudChecks
{
    public static async Task RunAsync(Action<bool,string> check)
    {
        foreach(var provider in new[]{"阿里云盘","123 云盘","百度网盘"})
        {
            int lists=0;using var http=new HttpClient(new Fixture((r,body)=>
            {
                var path=r.RequestUri!.AbsolutePath;var query=Query(r.RequestUri.Query);
                if(provider=="百度网盘"){if(query.GetValueOrDefault("access_token")!="cloud-fixture")throw new Exception("Missing Baidu token");}
                else if(r.Headers.Authorization?.Parameter!="cloud-fixture")throw new Exception("Missing cloud bearer");
                if(provider=="123 云盘"&&!r.Headers.TryGetValues("Platform",out var platform))throw new Exception("Missing 123 platform header");
                string json;
                if(path.EndsWith("getDriveInfo"))json="""{"default_drive_id":"drive"}""";
                else if(path.EndsWith("getDownloadUrl")){using var doc=JsonDocument.Parse(body);if(doc.RootElement.GetProperty("drive_id").GetString()!="drive")throw new Exception("Lost drive identity");json="""{"url":"https://cdn.test/film.mkv"}""";}
                else if(path.EndsWith("download_info"))json="""{"code":0,"data":{"downloadUrl":"https://cdn.test/film.mkv"}}""";
                else if(path.EndsWith("multimedia"))json="""{"errno":0,"list":[{"dlink":"https://d.pcs.baidu.com/file/film.mkv"}]}""";
                else
                {
                    lists++;
                    if(provider=="阿里云盘")
                    {
                        using var doc=JsonDocument.Parse(body);var folder=doc.RootElement.GetProperty("parent_file_id").GetString();var marker=doc.RootElement.GetProperty("marker").GetString();
                        json=folder=="child"?"""{"items":[{"file_id":"2","name":"Other.2023.mp4","type":"file","size":200}]}""":marker=="next"?"""{"items":[{"file_id":"txt","name":"note.txt","type":"file"}]}""":"""{"next_marker":"next","items":[{"file_id":"1","name":"Film.2024.mkv","type":"file","size":100},{"file_id":"child","name":"folder","type":"folder"}]}""";
                    }
                    else if(provider=="123 云盘")json=query.GetValueOrDefault("parentFileId")=="8"?"""{"code":0,"data":{"lastFileId":-1,"fileList":[{"fileId":2,"filename":"Other.2023.mp4","type":0,"size":200}]}}""":query.ContainsKey("lastFileId")?"""{"code":0,"data":{"lastFileId":-1,"fileList":[{"fileId":3,"filename":"Trash.mkv","type":0,"trashed":1}]}}""":"""{"code":0,"data":{"lastFileId":8,"fileList":[{"fileId":1,"filename":"Film.2024.mkv","type":0,"size":100},{"fileId":8,"filename":"folder","type":1}]}}""";
                    else json=query.GetValueOrDefault("dir")=="/child"?"""{"errno":0,"list":[{"fs_id":2,"server_filename":"Other.2023.mp4","path":"/child/Other.2023.mp4","isdir":0,"size":200}]}""":"""{"errno":0,"list":[{"fs_id":1,"server_filename":"Film.2024.mkv","isdir":0,"size":100},{"fs_id":8,"server_filename":"folder","path":"/child","isdir":1}]}""";
                }
                return Task.FromResult(Json(json));
            }));
            var cloud=new CloudMediaSources(http);var source=new MediaSource("domestic","Cloud",SourceKind.Cloud,"cloud://native/",provider);var credential=new SourceCredentials(Token:"cloud-fixture");
            var files=await cloud.ScanAsync(source,credential,default);var again=await cloud.ScanAsync(source,credential,default);
            check(files.Items.Count==2&&files.Items.Select(x=>x.Id).SequenceEqual(again.Items.Select(x=>x.Id))&&files.Items.All(x=>!x.HasMetadata&&!x.Path.Contains(credential.Token)),provider+" recursive API scan, pagination, stable media identity and Other classification");
            var playback=await cloud.ResolveAsync(source,files.Items[0],credential,default);
            check(playback.Media.Path.StartsWith("https://")&&(provider=="百度网盘"?playback.Headers.Contains("User-Agent: pan.baidu.com")&&playback.Media.Path.Contains("access_token="):playback.Headers.Count==0),provider+" resolves a fresh playback URL with provider download requirements");
        }
        using var tokens=new HttpClient(new Fixture((r,body)=>
        {
            if(r.RequestUri!.Host=="open-api.123pan.com")
            {
                using var doc=JsonDocument.Parse(body);if(doc.RootElement.GetProperty("clientID").GetString()!="client")throw new Exception("123 app credentials missing");
                return Task.FromResult(Json("""{"code":0,"data":{"accessToken":"fresh","expiredAt":"2099-03-22T19:52:23+08:00"}}"""));
            }
            if(r.RequestUri.Host=="openapi.alipan.com")
            {
                if(r.Content?.Headers.ContentType?.MediaType!="application/json")throw new Exception("Ali OAuth must send JSON");
                using var doc=JsonDocument.Parse(body);if(doc.RootElement.GetProperty("grant_type").GetString()!="refresh_token")throw new Exception("Ali refresh grant missing");
            }
            else if(Query(body).GetValueOrDefault("grant_type")!="refresh_token")throw new Exception("Baidu refresh grant missing");
            return Task.FromResult(Json("""{"access_token":"fresh","expires_in":3600,"refresh_token":"renewed"}"""));
        }));
        var service=new CloudMediaSources(tokens);
        var c=new SourceCredentials(Token:"expired",ClientId:"client",ClientSecret:"secret",RefreshToken:"refresh",ExpiresAt:DateTimeOffset.UtcNow.AddDays(-1));
        foreach(var provider in new[]{"123 云盘","阿里云盘","百度网盘"})
        {
            var refreshed=await service.RefreshAsync(provider,c,default);
            check(refreshed.Token=="fresh"&&refreshed.ExpiresAt>DateTimeOffset.UtcNow,provider+" renews expired access credentials using its supported grant");
        }
        using var denied=new HttpClient(new Fixture((r,b)=>Task.FromResult(Json("""{"code":403,"data":{}}"""))));
        try{await new CloudMediaSources(denied).ScanAsync(new("x","Cloud",SourceKind.Cloud,"cloud://native/","123 云盘"),c,default);throw new Exception("API denial accepted");}catch(IOException){check(true,"cloud permission errors remain errors instead of an empty successful scan");}
        using var foreign=new HttpClient(new Fixture((r,b)=>Task.FromResult(Json("""{"errno":0,"list":[{"dlink":"https://foreign.example/file.mkv"}]}"""))));
        try{await new CloudMediaSources(foreign).ResolveAsync(new("x","Cloud",SourceKind.Cloud,"cloud://native/","百度网盘"),new(){Id="file",Title="Fixture",Path="cloud://x/1/Film.mkv",RemoteId="1"},c,default);throw new Exception("Foreign token-bearing URL accepted");}catch(IOException){check(true,"Baidu download credentials cannot be attached to a foreign host");}
    }
}
