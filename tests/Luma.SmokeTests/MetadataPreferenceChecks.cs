using System.Buffers.Binary;
using System.Net;
using System.Text;
using Luma.App;
using Luma.Core;
using Luma.Infrastructure;

internal static class MetadataPreferenceChecks
{
    public static async Task RunAsync(Action<bool,string> check,string root)
    {
        var original=new MediaItem{Id="preference",Title="Original",Path=Path.Combine(root,"preference.mkv"),ImdbId="tt1234567",PositionSeconds=123,Favorite=true,Poster="previous.jpg"};
        var online=original with{Title="Online",Overview="Online plot",MetadataSource="remote",Poster="https://example.org/poster.jpg",Backdrop="https://example.org/backdrop.jpg",Ratings=[new("IMDb",7,10)]};
        var local=original with{Title="Local",Overview="Local plot",MetadataSource="NFO",Poster="sidecar.jpg",Backdrop="fanart.jpg",Ratings=[new("IMDb",8,10),new("Letterboxd",4,5)]};
        foreach(var embedded in new[]{false,true})foreach(var art in new[]{false,true})foreach(var metadata in new[]{false,true})
        {
            var selected=MetadataSelection.Apply(online,local,original,new(embedded,art,metadata),"embedded.jpg");
            check(selected.Title==(metadata?"Local":"Online")&&selected.Overview==(metadata?"Local plot":"Online plot")&&selected.Ratings.First(x=>x.Provider=="IMDb").Value==(metadata?8:7),$"metadata priority selects actual fields and ratings {embedded}/{art}/{metadata}");
            check(selected.Poster==(embedded?"embedded.jpg":art?"sidecar.jpg":online.Poster)&&selected.Backdrop==(art?"fanart.jpg":online.Backdrop),$"artwork precedence selects actual sources {embedded}/{art}/{metadata}");
            check(selected.PositionSeconds==123&&selected.Favorite,"priority selection preserves viewing state");
        }
        var missing=online with{Poster=null,Overview="",Cast=[]};
        check(MetadataSelection.Apply(missing,local,original,new()).Poster==local.Poster&&MetadataSelection.Apply(missing,local,original,new()).Overview==local.Overview,"online preference retains sidecar fallback when provider data is absent");
        var minimal=MetadataCache.Clear(original) with{Title="",Year=null};
        check(MetadataSelection.Apply(missing,minimal,original,new(true,true,true)).Poster==original.Poster,"missing preferred artwork retains existing fallback");
        var item=online with{Ratings=[new("TMDB",7,10),new("IMDb",8,10),new("Rotten Tomatoes Audience",85,100),new("Letterboxd",4,5)]};
        check(RatingSources.Select(item,["letterboxd","imdb","library"]).Select(x=>x.Provider).SequenceEqual(["Letterboxd","IMDb","TMDB"]),"enabled rating order drives detail display");
        check(RatingSources.Select(item,[]).Count==0&&RatingSources.Select(item,["myanimelist"]).Count==0,"disabled and unavailable sources never manufacture scores");
        check(RatingSources.Select(item,["tomatoes-audience","personal"],9).Select(x=>x.Value).SequenceEqual([85d,9d]),"audience and personal scores have independent sources");
        var preferences=new UiPreferences{RatingSourceOrder=["letterboxd","bad","imdb","letterboxd"]};var prefsPath=Path.Combine(root,"metadata-preferences.json");preferences.Save(prefsPath);
        check(UiPreferences.Load(prefsPath).RatingSourceOrder.SequenceEqual(["letterboxd","imdb"]),"rating order round trip normalizes duplicates and unsupported IDs");
        preferences.RatingSourceOrder=[];preferences.Save(prefsPath);check(UiPreferences.Load(prefsPath).RatingSourceOrder.Count==0,"intentionally empty enabled ratings persist after restart");
        await File.WriteAllTextAsync(Path.ChangeExtension(original.Path,".nfo"),"<movie><title>Local</title><plot>Local plot</plot><uniqueid type='imdb'>tt1234567</uniqueid><ratings><rating name='letterboxd' max='5'><value>4</value></rating><rating name='tomatoesaudience' max='100'><value>85</value></rating></ratings></movie>");
        await File.WriteAllBytesAsync(Path.Combine(root,"preference-poster.png"),[1,2,3]);
        var requests=0;using var http=new HttpClient(new ServiceIntegrationChecks.Fixture((request,_)=>
        {
            requests++;
            return Task.FromResult(request.RequestUri!.Host=="v3-cinemeta.strem.io"?ServiceIntegrationChecks.Json("{\"meta\":{\"name\":\"Online\",\"description\":\"Online plot\",\"poster\":\"https://example.org/poster.jpg\"}}"):new HttpResponseMessage(HttpStatusCode.NotFound));
        }));
        var offline=await new MetadataService(http,new(Download:false)).EnrichAsync(original,default);
        check(requests==0&&offline.Title=="Local"&&offline.Poster!.EndsWith("preference-poster.png")&&offline.Ratings.Count==2,"automatic downloads off still imports local NFO and artwork without a request");
        var remoteResult=await new MetadataService(http,new(Priority:new())).EnrichAsync(original,default,null,false);
        var preferred=await new MetadataService(http,new(Priority:new(false,true,true))).EnrichAsync(remoteResult,default,null,false);
        check(remoteResult.Title=="Online"&&remoteResult.Poster!.StartsWith("https:")&&preferred.Title=="Local"&&preferred.Poster!.EndsWith("preference-poster.png"),"changing priorities replaces existing selection using actual service results");
        var reverted=await new MetadataService(http,new(Priority:new())).EnrichAsync(preferred,default,null,false);
        check(reverted.Title=="Online"&&reverted.Poster!.StartsWith("https:"),"disabling local priorities restores remote selection");

        var image=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aWVQAAAAASUVORK5CYII=");
        byte[] Join(params byte[][] values)=>values.SelectMany(x=>x).ToArray();
        byte[] Ebml(byte[] id,byte[] payload)
        {var size=payload.Length<127?new[]{(byte)(0x80|payload.Length)}:new[]{(byte)(0x40|(payload.Length>>8)),(byte)payload.Length};return Join(id,size,payload);}
        byte[] Attachment(string name,byte[] data,string mime="image/png")=>Ebml([0x61,0xA7],Join(Ebml([0x46,0x6E],Encoding.UTF8.GetBytes(name)),Ebml([0x46,0x60],Encoding.ASCII.GetBytes(mime)),Ebml([0x46,0x5C],data)));
        var embeddedCache=new EmbeddedArtwork(Path.Combine(root,"extracted"));var mkv=Path.Combine(root,"attached.mkv");
        await File.WriteAllBytesAsync(mkv,Ebml([0x18,0x53,0x80,0x67],Ebml([0x19,0x41,0xA4,0x69],Join(Attachment("font.ttf",[1,2,3],"font/ttf"),Attachment("../../cover.png",image)))));
        var extracted=await embeddedCache.ResolveAsync(mkv);check(extracted!=null&&(await File.ReadAllBytesAsync(extracted)).SequenceEqual(image)&&Path.GetDirectoryName(extracted)==Path.Combine(root,"extracted"),"Matroska extracts image attachment into its own cache and ignores embedded paths and fonts");
        check(await embeddedCache.ResolveAsync(mkv)==extracted,"embedded artwork reuses file revision cache");
        byte[] Atom(string kind,byte[] payload){var result=new byte[payload.Length+8];BinaryPrimitives.WriteUInt32BigEndian(result,(uint)result.Length);Encoding.ASCII.GetBytes(kind).CopyTo(result,4);payload.CopyTo(result,8);return result;}
        var mp4=Path.Combine(root,"attached.mp4");await File.WriteAllBytesAsync(mp4,Join(Atom("mdat",new byte[512]),Atom("moov",Atom("udta",Atom("meta",Join(new byte[4],Atom("ilst",Atom("covr",Atom("data",Join(new byte[8],image))))))))));
        var mp4Image=await embeddedCache.ResolveAsync(mp4);check(mp4Image!=null&&(await File.ReadAllBytesAsync(mp4Image)).SequenceEqual(image),"MP4 cover atom is read after skipping video data");
        using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{await embeddedCache.ResolveAsync(mkv,cancel.Token);check(false,"embedded cancellation");}catch(OperationCanceledException){check(true,"embedded extraction honors cancellation");}}
        var bad=Path.Combine(root,"broken.mkv");await File.WriteAllBytesAsync(bad,[0x18,0x53,0x80,0x67,0x9f,0]);
        try{await embeddedCache.ResolveAsync(bad);check(false,"malformed attachment");}catch(InvalidDataException){check(true,"malformed container cannot seek beyond its boundary");}
        var diskRoot=Path.Combine(root,"cache-storage");Directory.CreateDirectory(Path.Combine(diskRoot,"artwork"));Directory.CreateDirectory(Path.Combine(diskRoot,"video-artwork-v2"));
        await File.WriteAllBytesAsync(Path.Combine(diskRoot,"artwork","a.image"),new byte[123]);await File.WriteAllBytesAsync(Path.Combine(diskRoot,"video-artwork-v2","b.jpg"),new byte[456]);
        var keep=Path.Combine(diskRoot,"preferences.json");await File.WriteAllTextAsync(keep,"keep");var originalArt=Path.Combine(diskRoot,"artwork","notes.txt");await File.WriteAllTextAsync(originalArt,"keep");
        var cache=new MetadataDiskCache(diskRoot);var measured=await cache.MeasureAsync();check(measured.Bytes==579&&measured.Files==2,"cache size is measured from generated files");
        var cleared=await cache.ClearAsync();check(cleared.Bytes==579&&cleared.Files==2&&(await cache.MeasureAsync()).Bytes==0&&File.Exists(keep)&&File.Exists(originalArt),"cache clearing removes generated images and preserves user data");
    }
}
