using Luma.Core;
using Luma.Infrastructure;
if(args.Length==2&&args[0]=="--online-rating-network-check"){await OnlineRatingChecks.NetworkAsync(args[1]);return;}
if(args.FirstOrDefault()=="--observed-diagnostics-check"){ObservedDiagnosticsChecks.Run((condition,name)=>{if(!condition)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);});return;}
if(args.FirstOrDefault()=="--trakt-network-check"){await TraktNetworkCheck.RunAsync();return;}
if(args.FirstOrDefault()=="--nfs-native-check"){await NfsNativeCheck.RunAsync();return;}
if(args.Length==3&&args[0]=="--display-csv-check"){Console.WriteLine(DisplayFrameRateProbe.Parse(File.ReadLines(args[1]),int.Parse(args[2]),50)?.ToString("F2")??"unavailable");return;}
if(args.Length==2&&args[0]=="--ratings-library-check"){await LibraryRatingsCheck.RunAsync(args[1]);return;}
if(args.Length==3&&args[0]=="--display-cancel-check"){using var cancel=new CancellationTokenSource(500);try{await DisplayFrameRateProbe.MeasureAsync(args[1],int.Parse(args[2]),50,cancel.Token);throw new Exception("Cancellation ignored");}catch(OperationCanceledException) when(cancel.IsCancellationRequested){Console.WriteLine("PASS sampling cancellation returned after collector/session cleanup");}return;}
var root = Path.Combine(Path.GetTempPath(), "LumaTests-" + Guid.NewGuid());
Directory.CreateDirectory(root);
int count = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); count++; }
try
{
    await ArtworkCacheChecks.RunAsync(Check,root);
    await MetadataPreferenceChecks.RunAsync(Check,root);
    await OnlineRatingChecks.RunAsync(Check);
    await LocalVideoArtworkChecks.RunAsync(Check,root);
    RatingAvailabilityChecks.Run(Check);
    ArtworkIdentityChecks.Run(Check);
    await LocalizationChecks.RunAsync(Check,root);
    AnimationPerformanceChecks.Run(Check,root);
    InterpolationWatchdogChecks.Run(Check);
    EnhancedPlaybackAuditChecks.Run(Check);
    await MediaUpdateChecks.RunAsync(Check,root);
    MediaShareChecks.Run(Check);
    PlaybackClockChecks.Run(Check);
    ObservedDiagnosticsChecks.Run(Check);
    LiveDisplayChecks.Run(Check);
    HdrDisplayChecks.Run(Check);
    var vrrReserved=NvidiaVariableRefreshRate.FromDriverFlags(0xFFFFFFE8,"test-display");
    Check(vrrReserved.Enabled==false&&vrrReserved.Supported==false&&vrrReserved.Requested==false&&vrrReserved.Active==false,"VRR indicator and reserved flags cannot establish activity");
    var vrrEnabled=NvidiaVariableRefreshRate.FromDriverFlags(1,"test-display");
    Check(vrrEnabled.Enabled==true&&vrrEnabled.Active==false,"VRR enabled flag is separate from display-mode activity");
    var vrrDisplay=NvidiaVariableRefreshRate.FromDriverFlags(0x17,"test-display");
    Check(vrrDisplay.Supported==true&&vrrDisplay.Requested==true&&vrrDisplay.Active==true,"VRR documented capability, request and display-mode flags");
    Check(NvidiaVariableRefreshRate.FromDriverFlags(0,"test-display").Enabled==false,"VRR documented flag zero reports not enabled");
    await LibrarySearchChecks.RunAsync(Check,root);
    await TraktPkceChecks.RunAsync(Check);
    await TraktProfileChecks.RunAsync(Check);
    await Release0613Checks.RunAsync(Check,root);
    await RepositoryStabilityChecks.RunAsync(Check,root);
    var nfsSource=new MediaSource("nfs","NFS",SourceKind.Nfs,"nfs://localhost/media");
    Check(NfsMediaSource.Version(nfsSource)==3&&NfsMediaSource.Version(nfsSource with{Location="nfs://localhost/media?version=4"})==4,"explicit NFSv3 / NFSv4 selection");
    foreach(var bad in new[]{"nfs://localhost/media?version=5","nfs://localhost/media?version=3&version=4"})
    {try{NfsMediaSource.Version(nfsSource with{Location=bad});throw new Exception("Invalid version accepted");}catch(ArgumentException){Check(true,"reject invalid or ambiguous NFS version");}}
    var media = Path.Combine(root, "media"); Directory.CreateDirectory(media);
    await File.WriteAllBytesAsync(Path.Combine(media, "Example.Film.2024.mkv"), [0]);
    await File.WriteAllBytesAsync(Path.Combine(media, "Series.Name.S02E03.mp4"), [0]);
    await File.WriteAllTextAsync(Path.Combine(media, "notes.txt"), "ignored");
    var ignored = Directory.CreateDirectory(Path.Combine(media, "ignored")).FullName;
    await File.WriteAllTextAsync(Path.Combine(ignored, ".nomedia"), ""); await File.WriteAllBytesAsync(Path.Combine(ignored, "Ignored.mp4"), [0]);
    var source = new MediaSource("local", "test", SourceKind.Local, media);
    var scanner = new LocalMediaScanner(); var result = await scanner.ScanAsync(source, null, default);
    Check(result.Items.Count == 2, "extension filtering and .nomedia");
    Check(result.Items.Any(x => x.Title == "Example Film" && x.Year == 2024), "movie title/year");
    Check(result.Items.Any(x => x.Kind == MediaKind.Episode && x.Title == "Series Name" && x.Season == 2 && x.Episode == 3), "episode recognition");
    var again = await scanner.ScanAsync(source, null, default); Check(result.Items.Select(x => x.Id).Order().SequenceEqual(again.Items.Select(x => x.Id).Order()), "stable scan identities");
    using var canceled = new CancellationTokenSource(); canceled.Cancel();
    try { await scanner.ScanAsync(source, null, canceled.Token); throw new Exception("Cancellation ignored"); } catch (OperationCanceledException) { Check(true, "scan cancellation"); }
    var dbPath = Path.Combine(root, "library.db"); var repo = new SqliteMediaRepository(dbPath); await repo.InitializeAsync(); await repo.UpsertAsync(result.Items); await repo.SaveSourceAsync(source);
    var updated = result.Items[0] with { Favorite = true, PositionSeconds = 42 }; await repo.UpsertAsync([updated]);
    var reopened = new SqliteMediaRepository(dbPath); var saved = await reopened.GetAllAsync();
    await repo.UpsertAsync([updated with{Id="legacy-demo",Path="demo://1",IsDemo=true}]); await repo.RemoveDemoItemsAsync();
    var cleaned=await repo.GetAllAsync();
    Check(cleaned.Count==2 && cleaned.Any(x=>x.Id==updated.Id&&x.Favorite&&x.PositionSeconds==42),"remove only demo records, preserve user media and state");
    var fixture=updated with {ImdbId="tt0107290",IsDemo=false};
    using var metadataHttp=new HttpClient(new MetadataHandler());
    var enriched=await new MetadataService(metadataHttp,new()).EnrichAsync(fixture,default);
    Check(enriched.Ratings.Single(x=>x.Provider=="IMDb").Value==8.2 && enriched.Cast.Count==2 && enriched.Poster!=null,"public metadata rating, artwork and credits mapping");
    Check(enriched.Id==fixture.Id && enriched.Path==fixture.Path && enriched.Favorite && enriched.PositionSeconds==42,"metadata preserves local identity and watch state");
    var localNfo=Path.ChangeExtension(fixture.Path,".nfo");
    await File.WriteAllTextAsync(localNfo,"<movie><title>本地标题</title><plot>本地剧情</plot><ratings><rating name='themoviedb' max='10'><value>8.5</value></rating><rating name='metacritic' max='100'><value>79</value></rating></ratings><actor><name>演员</name><role>角色</role></actor></movie>");
    var nfo=await MetadataService.ReadLocalAsync(enriched,default);
    Check(nfo.Overview=="本地剧情" && nfo.Ratings.Any(x=>x.Provider=="Metacritic"&&x.Maximum==100&&x.Value==79) && nfo.Cast[0].Role=="角色","NFO plot, rating scale and cast override");
    await File.WriteAllTextAsync(localNfo,"<!DOCTYPE movie [<!ENTITY x SYSTEM 'file:///invalid'>]><movie><plot>&x;</plot></movie>");
    try{await MetadataService.ReadLocalAsync(fixture,default);throw new Exception("External entities accepted");}catch(System.Xml.XmlException){Check(true,"NFO external entity expansion disabled");}
    File.Delete(localNfo);
    using var ambiguousHttp=new HttpClient(new MetadataHandler(ambiguous:true));
    var ambiguous=await new MetadataService(ambiguousHttp,new()).EnrichAsync(fixture with{ImdbId=null,Title="Example Film",Year=2024},default);
    Check(ambiguous.MetadataSource==null && ambiguous.Ratings.Count==0,"ambiguous titles never attach unrelated ratings");
    var structured=MetadataService.ReadStructuredData("<script type='application/ld+json'>/* <![CDATA[ */{\"@type\":\"Movie\",\"aggregateRating\":{\"ratingValue\":68,\"bestRating\":100}}/* ]]> */</script><script type='application/ld+json'>invalid</script>");
    Check(structured.Count==1&&structured[0].GetProperty("aggregateRating").GetProperty("ratingValue").GetInt32()==68,"public structured ratings parse, malformed scripts ignored");
    var parsed=MediaInfoProbe.Parse("""{"media":{"track":[{"@type":"General","Duration":"7591.488","OverallBitRate":"79613397"},{"@type":"Video","Format":"HEVC","Width":"3840","Height":"2160","FrameRate":"23.976","BitDepth":"10","HDR_Format":"Dolby Vision / SMPTE ST 2086","HDR_Format_Profile":"dvhe.07 / ","HDR_Format_Compatibility":"Blu-ray / HDR10","colour_primaries":"BT.2020"},{"@type":"Audio","Format":"MLP FBA","Format_Commercial_IfAny":"Dolby TrueHD with Dolby Atmos","Channels":"8","ChannelLayout":"L R C LFE Ls Rs Lb Rb","Language":"en-US","Default":"Yes"},{"@type":"Text","Format":"PGS","Language":"zh"}]}}""",1000,DateTimeOffset.UtcNow);
    Check(parsed is {Width:3840,Height:2160,BitDepth:10,FrameRate:23.976,BitRate:79613397,Hdr:"Dolby Vision P7 / HDR10"}&&parsed.Audio[0].Channels=="7.1"&&parsed.Audio[0].Format=="TrueHD / Atmos"&&parsed.Subtitles[0].Format=="PGS","real media fields, lossless audio layout and Dolby Vision / HDR fallback metadata");
    Check(MediaInfoProbe.Parse("{\"media\":{\"track\":[{\"@type\":\"General\"}]}}",0,DateTimeOffset.UtcNow)==null,"files without video do not invent codec metadata");
    var auto=VideoEnhancementMode.Automatic;
    Check(VideoEnhancementPolicy.Resolve(auto,auto,true,1920,1080,false,displayHdrEnabled:true) is {SuperResolution:true,RtxHdr:true,Scale:2},"1080p SDR automatically requests VSR and TrueHDR");
    Check(VideoEnhancementPolicy.Resolve(auto,auto,true,1920,1080,false,2560,1440,displayHdrEnabled:true) is {SuperResolution:true,RtxHdr:true} viewport&&Math.Abs(viewport.Scale-4.0/3)<.0001,"VSR targets the actual 1440p display instead of an unnecessary 4K intermediate");
    Check(VideoEnhancementPolicy.Resolve(auto,auto,true,1920,1080,false,1280,720,displayHdrEnabled:true) is {SuperResolution:true,RtxHdr:true,Scale:1.001},"small windows keep VSR active without a large intermediate surface");
    Check(VideoEnhancementPolicy.Resolve(auto,auto,true,3840,2160,true,2560,1440) is {SuperResolution:false,RtxHdr:false,Scale:1},"viewport optimization never converts native 4K HDR twice");
    Check(VideoEnhancementPolicy.Resolve(auto,auto,true,3840,2160,true) is {SuperResolution:false,RtxHdr:false,Filter:""},"native 4K HDR bypasses both enhancement filters");
    Check(VideoEnhancementPolicy.Resolve(auto,auto,true,3840,1600,false,displayHdrEnabled:true) is {SuperResolution:false,RtxHdr:true,Scale:1},"cropped 4K SDR only converts to HDR");
    Check(VideoEnhancementPolicy.Resolve(auto,auto,true,1920,1080,true) is {SuperResolution:true,RtxHdr:false},"1080p HDR retains native HDR while applying VSR");
    Check(VideoEnhancementPolicy.Resolve(auto,auto,false,1920,1080,false).Filter==""&&VideoEnhancementPolicy.Resolve(auto,auto,true,0,0,null).Filter=="","missing NVIDIA or unknown source does not invent automatic enhancement eligibility");
    Check(!VideoEnhancementPolicy.Resolve(auto,auto,true,1920,1080,false).RtxHdr,"SDR source with display HDR off bypasses automatic TrueHDR");
    Check(!VideoEnhancementPolicy.Resolve(auto,auto,true,1920,1080,null,displayHdrEnabled:true).RtxHdr,"unknown source metadata never triggers automatic TrueHDR");
    Check(!VideoEnhancementPolicy.Resolve(auto,auto,true,1920,1080,true,displayHdrEnabled:true).RtxHdr,"native HDR is not converted when display HDR is on");
    Check(!VideoEnhancementPolicy.Resolve(auto,VideoEnhancementMode.Enabled,true,1920,1080,false).Filter.Contains("nvidia-true-hdr"),"retired RTX Video HDR is absent from the fallback filter");
    Check(VideoEnhancementPolicy.IsHdr("Dolby Vision P7 / HDR10")==true&&VideoEnhancementPolicy.IsHdr("HLG")==true&&VideoEnhancementPolicy.IsHdr("bt.1886")==false&&VideoEnhancementPolicy.IsHdr("")==null,"HDR detection includes Dolby Vision, HLG, SDR and unknown metadata");
    Check(VideoEnhancementPolicy.Resolve(VideoEnhancementMode.Disabled,VideoEnhancementMode.Disabled,true,1920,1080,false).Filter==""&&VideoEnhancementPolicy.Resolve(VideoEnhancementMode.Enabled,VideoEnhancementMode.Enabled,true,3840,2160,true).RtxHdr==false,"manual disable works and native HDR is never converted twice");
    Check(saved.Count == 2 && saved.Single(x => x.Id == updated.Id).Favorite && saved.Single(x => x.Id == updated.Id).PositionSeconds == 42, "SQLite persistence and upsert");
    Check(await reopened.GetByIdAsync(updated.Id) is {Favorite:true,PositionSeconds:42}&&await reopened.GetByIdAsync("missing ' id")==null,"single-item lookup preserves progress and handles missing IDs");
    Check((await reopened.GetSourcesAsync()).Single().Location == media, "source persistence");
    using var rollback = new CancellationTokenSource();
    IEnumerable<MediaItem> CancelDuringTransaction() { yield return updated with { Title = "should roll back" }; rollback.Cancel(); yield return updated; }
    try { await repo.UpsertAsync(CancelDuringTransaction(), rollback.Token); } catch (OperationCanceledException) { }
    Check((await repo.GetAllAsync()).Single(x => x.Id == updated.Id).Title == updated.Title, "atomic rollback on cancellation");
    Check(MetadataService.LanguageFor("en")=="en-US"&&MetadataService.LanguageFor("ja")=="zh-CN"&&MetadataService.LanguageFor("zh")=="zh-CN","original English stays English; other original languages use simplified Chinese");
    Check(MetadataService.LanguageFor("en","简体中文")=="zh-CN"&&MetadataService.LanguageFor("ja","英语")=="en-US"&&MetadataService.LanguageFor("en","日语")=="ja-JP","explicit metadata language overrides automatic selection");
    var movie=fixture with{Kind=MediaKind.Movie,Watched=false};var episode=fixture with{Kind=MediaKind.Episode,Watched=false};
    Check(!SpoilerPolicy.Conceal(movie,true)&&!SpoilerPolicy.Conceal(movie with{Watched=true},true)&&SpoilerPolicy.Conceal(episode,true)&&!SpoilerPolicy.Conceal(episode with{Watched=true},true)&&!SpoilerPolicy.Conceal(movie,false),"spoiler protection hides only unwatched episodes and never conceals movies");
    var rtx=new GpuAdapter("NVIDIA GeForce RTX 4060 Laptop GPU","PCI\\VEN_10DE","32.0.15.6607",true);var amd=new GpuAdapter("AMD Radeon(TM) 890M Graphics","PCI\\VEN_1002","32.0.13022.3006",false);
    Check(!GpuAdapterRules.IsPhysical(new("GameViewer Virtual Display Adapter","ROOT\\DISPLAY","15.6.5.199",false))&&!GpuAdapterRules.IsPhysical(new("SudoMaker Virtual Display Adapter","ROOT\\DISPLAY","1.10.9.289",false))&&GpuAdapterRules.IsPhysical(rtx)&&GpuAdapterRules.IsPhysical(amd),"exclude virtual display adapters while retaining physical GPUs");
    foreach(var choice in FrameInterpolationSelection.Choices)
    {
        var onAmd=FrameInterpolationSelection.ResolveForDisplay(choice,24,[rtx,amd],amd.Name);
        Check(onAmd.Adapter==amd.Name&&!onAmd.NvidiaVfg,"AMD-connected display never selects NVIDIA for "+choice);
        var onNvidia=FrameInterpolationSelection.ResolveForDisplay(choice,24,[rtx,amd],rtx.Name);
        Check(onNvidia.Adapter==rtx.Name&&onNvidia.AmdMode==VideoEnhancementMode.Disabled,"NVIDIA-connected display never selects AMD for "+choice);
    }
    var attachedOutput=FrameInterpolationSelection.ResolveForOutput("自动",23.976,rtx,"0000000000001041");
    var identicalModel=FrameInterpolationSelection.ResolveForOutput("自动",23.976,rtx,"0000000000001042");
    var backOnAmd=FrameInterpolationSelection.ResolveForOutput("自动",23.976,amd,"0000000000000011");
    Check(attachedOutput.NvidiaVfg&&identicalModel.NvidiaVfg&&attachedOutput.GpuLuid=="0000000000001041"&&identicalModel.GpuLuid=="0000000000001042","a hot-plugged GPU follows the live display LUID even for identical models");
    Check(backOnAmd.GpuLuid=="0000000000000011"&&!backOnAmd.NvidiaVfg&&backOnAmd.AmdMode==VideoEnhancementMode.Automatic,"returning to the built-in screen restores only AMD features");
    Check(!FrameInterpolationSelection.ResolveForOutput("NVIDIA VFG",24,null,null).NvidiaVfg&&!FrameInterpolationSelection.ResolveForOutput("NVIDIA VFG",24,rtx with{Name="Virtual display"},"dead").NvidiaVfg,"disconnected and virtual outputs cannot acquire the dedicated GPU");
    var unknownDisplay=FrameInterpolationSelection.ResolveForDisplay("NVIDIA VFG",24,[rtx,amd],null);
    Check(unknownDisplay.Adapter==null&&!unknownDisplay.NvidiaVfg&&unknownDisplay.AmdMode==VideoEnhancementMode.Disabled,"unknown display topology does not borrow another vendor SDK");
    Check(MotionInterpolationPolicy.Adapter(VideoEnhancementMode.Automatic,24,[rtx,amd])==amd.Name&&MotionInterpolationPolicy.Adapter(VideoEnhancementMode.Automatic,60,[rtx,amd])==rtx.Name&&MotionInterpolationPolicy.Adapter(VideoEnhancementMode.Disabled,24,[rtx,amd])==rtx.Name,"low fps interpolation selects AMD; high fps and disabled retain NVIDIA");
    Check(MotionInterpolationPolicy.Eligible(VideoEnhancementMode.Automatic,23.976,3840,2160)&&!MotionInterpolationPolicy.Eligible(VideoEnhancementMode.Automatic,60,1920,1080)&&!MotionInterpolationPolicy.Eligible(VideoEnhancementMode.Automatic,24,7680,4320)&&!MotionInterpolationPolicy.Eligible(VideoEnhancementMode.Automatic,0,1920,1080),"automatic interpolation covers 4K film and avoids high fps, unknown fps and oversized surfaces");
    Check(MotionInterpolationPolicy.FilterFor(24,3840,2160).Contains("profile=super:mv-search=performance:future-frame=yes")&&MotionInterpolationPolicy.FilterFor(24,1920,1080).Contains("profile=high:mv-search=native:future-frame=yes"),"4K interpolation uses the validated super performance hierarchy without downscaling output");
    Check(GpuAdapterRules.NvidiaVersion(rtx.DriverVersion)=="566.07","NVIDIA WDDM driver version mapping");
    Check(ChineseText.Simplified("這部電影的劇情與演員介紹") == "这部电影的剧情与演员介绍","traditional Chinese metadata converted consistently");
    var secret=Passcode.Create("test-password");Check(Passcode.Verify("test-password",secret)&&!Passcode.Verify("wrong",secret)&&!Passcode.Verify("test-password","invalid"),"salted password verification and malformed hash rejection");
    var originalEnglish=PlaybackLanguages.Resolve(PlaybackLanguages.Original,"en");
    var languageTracks=new PlaybackTrack[]{new("1","Default Ukrainian","uk","aac"),new("2","English","eng","dts"),new("3","English commentary","en-US","aac")};
    Check(originalEnglish=="en,eng"&&PlaybackLanguages.Preferred(languageTracks,originalEnglish,"1")?.Id=="2","English originals choose English instead of the foreign default track");
    Check(PlaybackLanguages.Preferred(languageTracks,originalEnglish,"3")?.Id=="3"&&PlaybackLanguages.Preferred(languageTracks,"zh,zho,chi")==null,"matching preferred track retained; unavailable preferred subtitles never choose another language");
    Check(PlaybackLanguages.Resolve("简体中文","en")=="zh,zho,chi"&&PlaybackLanguages.Resolve(PlaybackLanguages.Original,"ja")=="ja,jpn"&&PlaybackLanguages.Resolve("自动","en")=="en,eng"&&PlaybackLanguages.Resolve("自动",null)=="auto","manual language override; automatic follows original language and unknown metadata falls back");
    Check(PlaybackLanguages.Online("original","en")=="en"&&PlaybackLanguages.Online("original","zh")=="zh-cn"&&PlaybackLanguages.Online("zh-cn","en")=="zh-cn","online subtitles follow original language and respect Chinese override");
    var gesture=new PlaybackSeekGesture();gesture.Begin(false,TimeSpan.Zero,1.5);gesture.Begin(false,TimeSpan.FromMilliseconds(40),2);
    var tap=gesture.Release(TimeSpan.FromMilliseconds(100));Check(tap.Seek&&!tap.Forward&&tap.RestoreSpeed==null&&!gesture.Release(TimeSpan.FromMilliseconds(110)).Seek,"short left press seeks once; key repeat and duplicate release never add seeks");
    gesture.Begin(true,TimeSpan.Zero,1.5);Check(!gesture.TryHold(TimeSpan.FromMilliseconds(349))&&gesture.TryHold(TimeSpan.FromMilliseconds(350))&&!gesture.TryHold(TimeSpan.FromMilliseconds(600)),"long press begins temporary speed exactly once at hold threshold");
    var hold=gesture.Release(TimeSpan.FromSeconds(2));Check(!hold.Seek&&hold.RestoreSpeed==1.5,"release after long press restores previous speed without seeking");
    gesture.Begin(true,TimeSpan.Zero,.5);gesture.TryHold(TimeSpan.FromSeconds(1));Check(gesture.Cancel()==.5&&!gesture.Active&&gesture.Cancel()==null,"focus loss or closing cancels hold and restores slow playback");
    var nav=new NavigationHistory<(string Route,string? Media)>();nav.Visit(("Home",null));nav.Visit(("Files",null));
    var wentBack=nav.Back(("Details","movie-1"),out var filesPage);var wentForward=nav.Forward(filesPage,out var detailPage);
    Check(wentBack&&filesPage==("Files",null)&&wentForward&&detailPage==("Details","movie-1"),"back/forward restores the actual media detail location");
    nav.Back(detailPage,out filesPage);nav.Visit(filesPage);Check(!nav.Forward(("Settings",null),out _),"visiting a different page after back clears stale forward history");
    var hashFile=Path.Combine(root,"hash.mkv");var hashBytes=new byte[131072];hashBytes[0]=7;hashBytes[65536]=11;await File.WriteAllBytesAsync(hashFile,hashBytes);
    Check(await OpenSubtitlesService.ComputeMovieHashAsync(hashFile,default)=="0000000000020012"&&await OpenSubtitlesService.ComputeMovieHashAsync(result.Items[0].Path,default)==null,"OpenSubtitles hash includes length and both 64 KiB blocks; small files skip hash");
    var subtitlesHandler=new SubtitlesHandler();using var subtitlesApi=new HttpClient(subtitlesHandler);using var subtitlesFiles=new HttpClient(new SubtitleFileHandler());var subtitlesService=new OpenSubtitlesService(subtitlesApi,subtitlesFiles,new("fixture-key","fixture-user","fixture-password"));
    var subtitleMatches=await subtitlesService.SearchAsync(new(){Id="fixture",Title="Fixture Series",OriginalTitle="Fixture Series",Path=hashFile,Kind=MediaKind.Episode,Season=2,Episode=1},"zh-cn",default);
    Check(subtitleMatches.Count==1&&subtitleMatches[0].FileId==42&&subtitleMatches[0].FileName=="S02E01.chs.srt"&&subtitleMatches[0].Downloads==281,"subtitle search maps file_id separately from subtitle ID and real download counts");
    Check(subtitlesHandler.SearchQuery.Contains("season_number=2")&&subtitlesHandler.SearchQuery.Contains("episode_number=1")&&subtitlesHandler.SearchQuery.Contains("languages=zh-cn")&&subtitlesHandler.SearchQuery.Contains("moviehash=0000000000020012"),"subtitle query contains language, episode and movie hash");
    var downloaded=await subtitlesService.DownloadAsync(subtitleMatches[0],Path.Combine(root,"subtitles"),default);
    Check(File.Exists(downloaded)&&File.ReadAllText(downloaded).Contains("Fixture subtitle")&&Path.GetFileName(downloaded)=="opensubtitles-42.srt"&&subtitlesHandler.DownloadAuthorized,"subtitle download authenticates, saves SRT in cache and uses file ID");
    subtitlesHandler.UnsafeLink=true;try{await subtitlesService.DownloadAsync(subtitleMatches[0],root,default);throw new Exception("Unsafe link accepted");}catch(IOException){Check(true,"foreign subtitle download host rejected without forwarding credentials");}
    using var missingKey=new HttpClient(new SubtitlesHandler());try{await new OpenSubtitlesService(missingKey,subtitlesFiles,new("")).SearchAsync(result.Items[0],"en",default);throw new Exception("Missing API key ignored");}catch(InvalidOperationException){Check(true,"missing subtitle credentials surface a connection requirement");}
    using var subtitleCanceled=new CancellationTokenSource();subtitleCanceled.Cancel();try{await subtitlesService.SearchAsync(result.Items[0],"en",subtitleCanceled.Token);throw new Exception("Subtitle cancellation ignored");}catch(OperationCanceledException){Check(true,"subtitle search respects cancellation");}
    using var redirectHandler=new SubtitleRedirectHandler();using var redirectApi=new HttpClient(redirectHandler);var redirectService=new OpenSubtitlesService(redirectApi,subtitlesFiles,new("fixture-key"));
    var movieFixture=new MediaItem{Id="redirect",Title="Film",Path=hashFile,ImdbId="tt0278504"};
    var redirectMatches=await redirectService.SearchAsync(movieFixture,"en",default);
    Check(redirectMatches.Count==1&&redirectHandler.Queries.All(q=>q.Contains("imdb_id=278504"))&&redirectHandler.Queries.Count==3&&!redirectHandler.Queries.Last().Contains("moviehash"),"canonical IMDb ID, trusted API redirect and title fallback when exact file hash has no subtitles");
    redirectHandler.Unsafe=true;try{await redirectService.SearchAsync(movieFixture,"en",default);throw new Exception("Unsafe API redirect accepted");}catch(IOException){Check(redirectHandler.ForeignRequests==0,"API redirect rejects foreign hosts before any credential is sent");}
    using var networkHttp=new HttpClient(new SourceHandler());var connector=new NetworkMediaSources(networkHttp,Path.Combine(root,"art"));
    var davSource=new MediaSource("dav","DAV",SourceKind.WebDav,"https://example.org/films/");
    var dav=await connector.ScanAsync(davSource,new("user","password"),default);
    Check(dav.Items.Count==2&&dav.Items.Any(x=>x.Kind==MediaKind.Episode&&x.Season==1&&x.Episode==2),"recursive DAV scan, size and episode parsing");
    Check(dav.Items.All(x=>x.Path.StartsWith(davSource.Location)&&!x.Path.Contains("password")),"DAV foreign-origin and parent paths rejected, credentials kept out of URLs");
    var davAgain=await connector.ScanAsync(davSource,new("user","password"),default);Check(dav.Items.Select(x=>x.Id).Order().SequenceEqual(davAgain.Items.Select(x=>x.Id).Order()),"network source stable identities");
    var jfSource=new MediaSource("jf","Jellyfin",SourceKind.Jellyfin,"https://example.org/server/");var jfSecret=await connector.AuthenticateAsync(jfSource,new("user","password"),default);var jf=await connector.ScanAsync(jfSource,jfSecret,default);
    Check(jfSecret.Token=="fixture-token"&&jfSecret.UserId=="user1"&&jf.Items.Single().TmdbId==42&&jf.Items[0].Kind==MediaKind.Episode,"Jellyfin authentication and episode library mapping");
    Check(jf.Items[0].Path.EndsWith("Videos/e1/stream?static=true")&&!jf.Items[0].Path.Contains("fixture-token"),"server direct playback URL excludes access token");
    var plex=await connector.ScanAsync(new("plex","Plex",SourceKind.Plex,"https://example.org/"),new(Token:"plex-token"),default);
    Check(plex.Items.Single().Title=="Fixture Movie"&&plex.Items[0].Path.EndsWith("library/parts/1/file.mkv"),"Plex sections and direct part mapping");
    Check(jf.Items[0].HasMetadata&&!plex.Items[0].HasMetadata,"server metadata is recognized while unmatched Plex files remain Other");
    var url=await connector.ScanAsync(new("url","URL",SourceKind.Url,"https://example.org/Movie.2024.mp4?quality=original"),new(),default);Check(url.Items[0].Path.EndsWith("?quality=original")&&url.Items[0].FileSize==1200,"URL source keeps stream query and file length");
    var uploads=Path.Combine(root,"uploads");await using(var transfer=new BrowserTransferServer(uploads))
    {
        await transfer.StartAsync();using var client=new HttpClient();var denied=await client.GetAsync(new Uri(transfer.LocalUrl).GetLeftPart(UriPartial.Authority));Check(denied.StatusCode==System.Net.HttpStatusCode.Forbidden,"browser transfer requires private session URL");
        using var form=new MultipartFormDataContent();form.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("subtitle fixture")),"files","../test.srt");var upload=await client.PostAsync(transfer.LocalUrl.Replace("/?","/upload?"),form);Check(upload.IsSuccessStatusCode&&transfer.Received==1&&File.Exists(Path.Combine(uploads,"test.srt")),"browser streaming upload strips parent path");
        using var invalid=new MultipartFormDataContent();invalid.Add(new ByteArrayContent([0]),"files","bad.exe");var rejected=await client.PostAsync(transfer.LocalUrl.Replace("/?","/upload?"),invalid);Check(rejected.StatusCode==System.Net.HttpStatusCode.BadRequest&&!File.Exists(Path.Combine(uploads,"bad.exe")),"browser upload rejects executables");
    }
    await repo.SaveSourceAsync(new("other","other",SourceKind.Local,root));await repo.UpsertAsync([new(){Id="other-item",SourceId="other",Title="Other",Path=Path.Combine(root,"other.mkv")}]);await repo.RemoveSourceAsync("local");Check((await repo.GetAllAsync()).Count==1&&(await repo.GetAllAsync())[0].Id=="other-item"&&(await repo.GetSourcesAsync()).Count==1,"source removal is scoped and preserves other library data");
    Check(!fixture.HasMetadata&&enriched.HasMetadata&&nfo.HasMetadata,"unmatched videos are Other; metadata and NFO matches leave Other while preserving identity");
    await ServiceIntegrationChecks.RunAsync(Check,root);
    Console.WriteLine($"All {count} checks passed.");
    if(args.Contains("--live"))
    {
        using var liveHttp=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};var live=new MetadataService(liveHttp,new());
        foreach(var (title,year) in new[]{("Jurassic Park",1993),("Insomnia",2002),("Mulholland Drive",2001)})
        {var m=await live.EnrichAsync(new(){Id=title,Path=Path.Combine(root,title+".mkv"),Title=title,Year=year},default);Check(m.ImdbId!=null&&m.Ratings.Any(x=>x.Provider=="IMDb")&&m.Poster!=null,"live metadata: "+title);if(title=="Jurassic Park")Check(m.Ratings.Any(x=>x.Provider=="TMDB")&&m.Ratings.Any(x=>x.Provider=="Metacritic")&&m.Title==title,"live English metadata and TMDB / Metacritic ratings");}
    }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

sealed class MetadataHandler(bool ambiguous=false) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var data=ambiguous?"""{"metas":[{"id":"tt1","name":"Example Film","releaseInfo":"2024"},{"id":"tt2","name":"Example Film","releaseInfo":"2024"}]}""":
            """{"meta":{"imdb_id":"tt0107290","name":"Jurassic Park","year":"1993","description":"A park.","poster":"https://example.org/poster.jpg","background":"https://example.org/background.jpg","imdbRating":"8.2","runtime":"127 min","cast":["Sam Neill"],"director":["Steven Spielberg"],"genres":["Adventure"]}}""";
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(data)});
    }
}

sealed class SourceHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var path=request.RequestUri!.AbsolutePath;string body;var kind="application/json";
        if(request.Method.Method=="PROPFIND")
        {
            if(!request.Headers.Contains("Authorization"))throw new Exception("DAV authorization missing");kind="application/xml";
            var rows=path=="/films/"?new[]{("/films/",true),("/films/nested/",true),("/films/Movie.2024.mkv",false),("/outside.mkv",false),("https://foreign.test/films/other.mkv",false)}:new[]{("/films/nested/",true),("/films/nested/Show.S01E02.mp4",false)};
            body="<d:multistatus xmlns:d='DAV:'>"+string.Join("",rows.Select(x=>"<d:response><d:href>"+x.Item1+"</d:href><d:propstat><d:status>HTTP/1.1 200 OK</d:status><d:prop><d:resourcetype>"+(x.Item2?"<d:collection/>":"")+"</d:resourcetype><d:getcontentlength>1000</d:getcontentlength></d:prop></d:propstat></d:response>"))+"</d:multistatus>";
        }
        else if(path.EndsWith("AuthenticateByName"))body="""{"AccessToken":"fixture-token","User":{"Id":"user1"}}""";
        else if(path.EndsWith("Items")){if(!request.Headers.Contains("X-Emby-Token"))throw new Exception("Server authorization missing");body="""{"Items":[{"Id":"e1","Name":"Episode","SeriesName":"Fixture Series","Type":"Episode","SeriesId":"s1","ParentIndexNumber":1,"IndexNumber":2,"ProviderIds":{"Tmdb":"42"},"RunTimeTicks":1200000000}],"TotalRecordCount":1}""";}
        else if(path.Contains("Images"))return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        else if(path=="/library/sections"){body="<MediaContainer><Directory type='movie' key='1'/></MediaContainer>";kind="application/xml";}
        else if(path=="/library/sections/1/all"){if(!request.Headers.Contains("X-Plex-Token"))throw new Exception("Plex authorization missing");body="<MediaContainer totalSize='1'><Video ratingKey='m1' title='Fixture Movie' type='movie' year='2024'><Media><Part key='/library/parts/1/file.mkv' size='2000'/></Media></Video></MediaContainer>";kind="application/xml";}
        else if(request.Method==HttpMethod.Head){var result=new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent([])};result.Content.Headers.ContentLength=1200;return Task.FromResult(result);}
        else throw new Exception("Unexpected fixture URL: "+path);
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(body,System.Text.Encoding.UTF8,kind)});
    }
}

sealed class SubtitlesHandler : HttpMessageHandler
{
    public string SearchQuery="";public bool DownloadAuthorized;public bool UnsafeLink;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();if(!request.Headers.TryGetValues("Api-Key",out var keys)||keys.Single()!="fixture-key")throw new Exception("Subtitle API key missing");
        string json;
        if(request.RequestUri!.AbsolutePath.EndsWith("/subtitles")){SearchQuery=request.RequestUri.Query;json="""{"data":[{"id":"999","attributes":{"release":"Fixture","language":"zh-cn","download_count":281,"files":[{"file_id":42,"file_name":"S02E01.chs.srt"}]}}]}""";}
        else if(request.RequestUri.AbsolutePath.EndsWith("/login"))json="""{"token":"fixture-login-token","base_url":"vip-api.opensubtitles.com"}""";
        else if(request.RequestUri.AbsolutePath.EndsWith("/download"))
        {
            using var body=System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));if(body.RootElement.GetProperty("file_id").GetInt64()!=42)throw new Exception("Wrong subtitle file ID");DownloadAuthorized=request.Headers.Authorization?.Parameter=="fixture-login-token"&&request.RequestUri.Host=="vip-api.opensubtitles.com";
            json=UnsafeLink?"""{"link":"https://foreign.example/file.srt"}""":"""{"link":"https://dl.opensubtitles.com/download/test","file_name":"../../evil.srt"}""";
        }
        else throw new Exception("Unexpected subtitle endpoint");
        return new(System.Net.HttpStatusCode.OK){Content=new StringContent(json,System.Text.Encoding.UTF8,"application/json")};
    }
}
sealed class SubtitleFileHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if(request.Headers.Contains("Api-Key")||request.Headers.Authorization!=null)throw new Exception("Credentials forwarded to subtitle CDN");
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent("1\n00:00:01,000 --> 00:00:03,000\nFixture subtitle\n")});
    }
}

sealed class SubtitleRedirectHandler : HttpMessageHandler
{
    public readonly List<string> Queries=[];
    public bool Unsafe;
    public int ForeignRequests;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if(request.RequestUri!.Host!="api.opensubtitles.com")ForeignRequests++;
        if(!request.Headers.TryGetValues("Api-Key",out var key)||key.Single()!="fixture-key")throw new Exception("Redirect lost API credentials");
        Queries.Add(request.RequestUri.Query);
        if(Queries.Count==1||Unsafe)
        {
            var redirect=new HttpResponseMessage(System.Net.HttpStatusCode.MovedPermanently);
            redirect.Headers.Location=new Uri(Unsafe?"https://foreign.example/api/v1/subtitles":"https://api.opensubtitles.com/api/v1/subtitles"+request.RequestUri.Query);return Task.FromResult(redirect);
        }
        var body=request.RequestUri.Query.Contains("moviehash")?"""{"data":[]}""":"""{"data":[{"attributes":{"language":"en","files":[{"file_id":43,"file_name":"Film.en.srt"}]}}]}""";
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(body)});
    }
}
