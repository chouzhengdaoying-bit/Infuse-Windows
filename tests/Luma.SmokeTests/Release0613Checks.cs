using Luma.Core;
using Luma.Infrastructure;
using System.Net;
using System.Text;

internal static class Release0613Checks
{
    public static async Task RunAsync(Action<bool,string> check,string root)
    {
        var csv=new List<string>{"Application,ProcessID,SwapChainAddress,TimeInSeconds,msBetweenDisplayChange,PresentMode"};
        for(int i=0;i<120;i++)csv.Add($"\"video,fixture.exe\",42,0x123,{(i/48.0).ToString(System.Globalization.CultureInfo.InvariantCulture)},20.833333,Hardware Composed: Independent Flip");
        for(int i=0;i<60;i++)csv.Add($"ui.exe,42,0x456,{(i/24.0).ToString(System.Globalization.CultureInfo.InvariantCulture)},41.666666,Composed: Flip");
        csv.Add("video.exe,42,0x123,3,NA,Hardware Composed: Independent Flip");
        var measured=DisplayFrameRateProbe.Parse(csv,42,50);
        check(measured is {} fps&&Math.Abs(fps-48)<.01&&DisplayFrameRateProbe.Parse(csv,999)==null,"display frame measurement reads v1 timestamps, quoted CSV and the independent video chain, excluding UI and invalid samples");
        check(DisplayFrameRateProbe.Parse([csv[0],csv[1]],42)==null,"insufficient display samples never invent an actual frame rate");
        var disc=Path.Combine(root,"Inception.2010.2160p.BluRay");var bdmv=Path.Combine(disc,"BDMV");Directory.CreateDirectory(Path.Combine(bdmv,"STREAM"));
        await File.WriteAllBytesAsync(Path.Combine(bdmv,"index.bdmv"),[0]);
        await File.WriteAllBytesAsync(Path.Combine(bdmv,"STREAM","00001.m2ts"),new byte[10]);await File.WriteAllBytesAsync(Path.Combine(bdmv,"STREAM","00002.m2ts"),new byte[20]);
        var source=new MediaSource("disc","fixture",SourceKind.Local,disc);
        var scan=await new LocalMediaScanner().ScanAsync(source,null,default);var item=scan.Items.Single();
        check(item.Title=="Inception"&&item.Year==2010&&item.Path==disc&&item.FileSize==30,"Blu-ray scan collapses streams into one titled film");
        var fromBdmv=await new LocalMediaScanner().ScanAsync(source with{Location=bdmv},null,default);
        check(fromBdmv.Items.Single().Id==item.Id&&BluRayMedia.PlaybackPath(disc)=="bd://longest"&&BluRayMedia.ProbePath(bdmv).EndsWith("00002.m2ts"),"disc root and BDMV selection share identity and complete-playlist playback");
        check(fromBdmv.DiscIds.SetEquals([item.Id]),"disc detection is returned from the first walk without a second filesystem probe");
        var repo=new SqliteMediaRepository(Path.Combine(root,"disc.db"));await repo.InitializeAsync();
        var fragment=item with{Id="old-clip",Path=Path.Combine(bdmv,"STREAM","00001.m2ts")};var other=fragment with{Id="other-source",SourceId="unrelated",Path=Path.Combine(root,"another.m2ts")};
        await repo.UpsertAsync([item,fragment,other]);await repo.ReplaceDiscFragmentsAsync([item]);
        var records=await repo.GetAllAsync();check(records.Count==2&&records.Any(x=>x.Id==item.Id)&&records.Any(x=>x.Id==other.Id)&&File.Exists(fragment.Path),"disc migration removes only obsolete records and preserves files and other media");
        var legacy=new SqliteMediaRepository(Path.Combine(root,"migration.db"));await legacy.InitializeAsync();
        await legacy.UpsertAsync([fragment with{Favorite=true,Watched=true,PositionSeconds=123},other]);
        await legacy.CommitScanAsync(source,fromBdmv,false);
        var migrated=await legacy.GetAllAsync();
        check(migrated.Count==2&&migrated.Any(x=>x.Id==item.Id&&x.Favorite&&x.Watched&&x.PositionSeconds==123)&&
              migrated.Any(x=>x.Id==other.Id)&&File.Exists(fragment.Path),"scan atomically merges Blu-ray fragments, progress and favorites without deleting files");
        var missing=item with{Id="missing",Path=Path.Combine(root,"deleted.mkv"),MetadataSource="fixture",Poster="https://example.org/poster.jpg",Watched=true,PositionSeconds=120};
        check(MediaAvailability.LocalExists(item)==true&&MediaAvailability.LocalExists(missing)==false&&MediaAvailability.LocalExists(missing with{Path=@"\\offline\share\film.mkv"})==null,"local deletion is distinguished from an offline share, including Blu-ray directories");
        var absent=MediaAvailability.Reconcile([missing],source,new([],[]));await repo.UpsertAsync(absent);
        var retained=await repo.GetByIdAsync(missing.Id);
        check(retained is{Unavailable:true,Watched:true,PositionSeconds:120,MetadataSource:"fixture"}&&retained.Poster==missing.Poster,"missing media is hidden with its metadata and viewing history retained");
        check(MediaAvailability.Reconcile([missing],source,new([],["directory unavailable"])).Count==0,"partial scans do not mark inaccessible media deleted");
        var cleared=MetadataCache.Clear(retained!);
        check(cleared.Unavailable&&cleared.Watched&&cleared.PositionSeconds==120&&cleared.Path==missing.Path&&cleared.MetadataSource==null&&cleared.Poster==null&&cleared.Ratings.Count==0,"clearing metadata preserves deletion visibility, media identity and watching state");
        var nvidia=new GpuAdapter("NVIDIA GeForce RTX 4060 Laptop GPU","VEN_10DE","32.0.16.1714",true);var amd=new GpuAdapter("AMD Radeon 890M","VEN_1002","32.0.1",false);
        check(FrameInterpolationSelection.Resolve("自动",24,[nvidia,amd]) is{NvidiaVfg:true,AmdMode:VideoEnhancementMode.Disabled},"automatic interpolation selects VFG with driver Smooth Motion and AMD disabled");
        check(FrameInterpolationSelection.Resolve("AMD 插帧",24,[nvidia,amd]) is{Adapter:"AMD Radeon 890M"},"unified manual interpolation chooses AMD without Smooth Motion");
        check(FrameInterpolationSelection.Resolve("关闭",24,[nvidia,amd]) is{AmdMode:VideoEnhancementMode.Disabled},"unified interpolation disable bypasses both engines");
        check(!FrameInterpolationSelection.Resolve("自动",60,[nvidia,amd]).NvidiaVfg&&FrameInterpolationSelection.Resolve("自动",24,[nvidia with{DriverVersion="32.0.15.6607"},amd]).NvidiaVfg,"automatic VFG excludes high source fps without inheriting the driver Smooth Motion requirement");
        check(FrameInterpolationSelection.Resolve("NVIDIA Smooth Motion",24,[nvidia]) is{NvidiaVfg:true}&&FrameInterpolationSelection.Normalize("NVIDIA Smooth Motion")=="NVIDIA VFG","legacy Smooth Motion preferences migrate to VFG without enabling two interpolation engines");
        var published=false;var checkedSecondary=false;
        using var http=new HttpClient(new ServiceIntegrationChecks.Fixture((request,_)=>
        {
            if(request.RequestUri!.Host=="v3-cinemeta.strem.io")return Task.FromResult(ServiceIntegrationChecks.Json("{\"meta\":{\"name\":\"Fixture\",\"poster\":\"https://example.org/poster.jpg\",\"description\":\"Matched\"}}"));
            checkedSecondary=true;check(published,"first metadata is published before secondary providers complete");return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));
        await new MetadataService(http,new(Trakt:"fixture")).EnrichAsync(item with{ImdbId="tt1234567"},default,value=>{published=value.HasMetadata;return Task.CompletedTask;});
        check(published&&checkedSecondary,"progressive metadata callback actually runs on the first match");
        var extraRequests=0;
        using var basicHttp=new HttpClient(new ServiceIntegrationChecks.Fixture((request,_)=>
        {
            if(request.RequestUri!.Host!="v3-cinemeta.strem.io")extraRequests++;
            return Task.FromResult(ServiceIntegrationChecks.Json("{\"meta\":{\"name\":\"Fixture\",\"description\":\"Matched\"}}"));
        }));
        var basic=await new MetadataService(basicHttp,new(Trakt:"fixture")).EnrichAsync(item with{ImdbId="tt1234567"},default,null,false);
        check(basic.HasMetadata&&extraRequests==0,"fast library recognition completes without waiting on supplemental ratings and portraits");
        check(basic.MetadataUpdatedAt==null,"primary metadata publication does not mark incomplete supplemental work as finished");
        var ratingRequests=0;
        using var ratingHttp=new HttpClient(new ServiceIntegrationChecks.Fixture((request,_)=>
        {
            ratingRequests++;check(request.RequestUri!.AbsolutePath=="/movies/tt1234567/ratings","missing-rating backfill only requests the matched title's rating endpoint");
            return Task.FromResult(ServiceIntegrationChecks.Json("{\"rating\":8.6,\"votes\":1234}"));
        }));
        var ratingItem=basic with{Favorite=true,PositionSeconds=123,ImdbId="tt1234567"};
        var ratings=await new MetadataService(ratingHttp,new(Trakt:"fixture",RatingSourceOrder:["trakt"])).EnrichRatingsAsync(ratingItem,default);
        check(ratingRequests==1&&ratings.Ratings.Any(x=>x.Provider=="Trakt"&&Math.Abs(x.Value-86)<.001)&&ratings.PositionSeconds==123&&ratings.Favorite&&ratings.Poster==ratingItem.Poster,"rating-only backfill preserves artwork, watch position and favorite state");
        using var failedHttp=new HttpClient(new ServiceIntegrationChecks.Fixture((_,__)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest){Content=new StringContent("{\"error\":\"invalid_grant\",\"error_description\":\"secret-code-value\"}",Encoding.UTF8,"application/json")})));
        var login=new TraktPkce("fixture","https://example.org/callback/");
        try{await new TraktService(failedHttp,"fixture",redirectUri:login.Redirect.AbsoluteUri).ExchangeAsync(login,"secret-code-value",default);throw new Exception("OAuth rejection ignored");}
        catch(IOException ex){check(ex.Message.Contains("HTTP 400")&&!ex.Message.Contains("secret-code-value"),"OAuth failures expose safe status without reflecting authorization data");}
    }
}
