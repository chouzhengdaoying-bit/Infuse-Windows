using Luma.Core;
using Luma.Infrastructure;

internal static class MediaUpdateChecks
{
    internal static async Task RunAsync(Action<bool,string> check,string root)
    {
        var path=Path.Combine(root,"parallel-updates.db");
        var first=new SqliteMediaRepository(path);
        var second=new SqliteMediaRepository(path);
        await first.InitializeAsync();
        var item=new MediaItem{Id="one",Title="Pilot",SourceId="series",Path="one.mkv",ImdbId="tt1234567",Kind=MediaKind.Episode};
        var other=item with{Id="two",Path="two.mkv"};
        await first.UpsertAsync([item,other]);
        var rating=new MediaRating("Trakt",8.2,10);
        var fetched=item with{Ratings=[rating],RatingCheckedAt=new Dictionary<string,DateTimeOffset>{{"trakt",DateTimeOffset.UtcNow}}};
        await Task.WhenAll(
            first.UpdateExistingAsync(item.Id,x=>x with{PositionSeconds=762,Watched=true}),
            second.UpdateExistingAsync(item.Id,x=>x with{Favorite=true}),
            first.UpdateExistingAsync(item.Id,x=>MetadataSelection.MergeRatings(x,item,fetched)));
        var latest=(await first.GetByIdAsync(item.Id))!;
        check(latest.Watched&&latest.Favorite&&latest.PositionSeconds==762&&latest.Ratings.Single()==rating,"concurrent progress, star and rating changes survive on separate connections");
        var stale=item with{Title="Old",Ratings=[new("Trakt",4,10)]};
        var merged=MetadataSelection.MergeFetched(latest,stale);
        check(merged.Ratings.Single()==rating&&merged.Watched&&merged.Favorite&&merged.PositionSeconds==762,"metadata response cannot roll back playback or newer external scores");
        var edited=await first.UpdateExistingAsync(item.Id,x=>x with{EditedTitle="My title",Title="My title",EditedOverview="",Overview=""});
        check(ReferenceEquals(MetadataSelection.MergeFetched(edited!,stale),edited),"late identification does not overwrite a user edit");
        var refreshed=MetadataSelection.Apply(stale with{MetadataSource="remote",Overview="Fetched"},item,edited!,new());
        check(refreshed.Title=="My title"&&refreshed.Overview=="","manual title and intentionally blank overview take precedence");
        check(ReferenceEquals(MetadataSelection.MergeRatings(latest,item,fetched),latest),"unchanged rating timestamps do not trigger database writes");
        try
        {
            await first.UpdateExistingAsync([item.Id,other.Id],x=>x.Id==other.Id?x with{Path="wrong"}:x with{Watched=false});
            throw new Exception("Identity change was accepted");
        }
        catch(InvalidOperationException){}
        check((await second.GetByIdAsync(item.Id))!.Watched,"invalid media identity rolls back the entire batch");
        var source=new MediaSource(item.SourceId,"Local",SourceKind.Local,root);
        await second.SaveSourceAsync(source);
        var partial=new ScanResult([item with{FileSize=42}],["subfolder unavailable"]);
        check(await first.CommitScanAsync(source,partial,true),"rescan commits to existing source");
        var scanned=await second.GetByIdAsync(item.Id);
        check(scanned is {Watched:true,Favorite:true,PositionSeconds:762,FileSize:42,Title:"My title",EditedOverview:""}&&
              scanned.Ratings.Single()==rating&&!(await second.GetByIdAsync(other.Id))!.Unavailable,
              "stale scan preserves latest progress, ratings and edits, and does not hide a partial directory");
        var server=item with{Title="Server",Overview="Summary",Poster="poster.jpg",MetadataSource="Jellyfin",FileSize=42};
        await second.CommitScanAsync(source,new([server],[]),true);
        check((await first.GetByIdAsync(item.Id)) is {Title:"My title",Overview:"",Poster:"poster.jpg",MetadataSource:"Jellyfin"}&&
              (await first.GetByIdAsync(other.Id))!.Unavailable,
              "full scan restores missing server data without losing blank overview and hides missing entries");
        using var cancel=new CancellationTokenSource();
        cancel.Cancel();
        try{await first.CommitScanAsync(source,new([other],[]),true,cancel.Token);throw new Exception("Canceled scan succeeded");}
        catch(OperationCanceledException){}
        check((await second.GetByIdAsync(other.Id))!.Unavailable,"canceled scan leaves prior library state intact");
        var newSource=source with{Id="new"};
        try
        {
            await first.CommitScanAsync(newSource,new([item with{Id="three",SourceId="new",Path="three.mkv"},
                other with{Id="four",SourceId="new"}],[]),false);
            throw new Exception("Conflicting scan succeeded");
        }
        catch(Microsoft.Data.Sqlite.SqliteException e) when(e.SqliteErrorCode==19){}
        check(await second.GetByIdAsync("three")==null&&(await second.GetSourcesAsync()).Single().Id==source.Id,
              "failed scan rolls back both media items and the new source");
        await second.RemoveSourceAsync(item.SourceId);
        check(!await first.CommitScanAsync(source,partial,true)&&(await second.GetSourcesAsync()).Count==0,
              "late scan cannot restore a removed source");
        var missing=await first.UpdateExistingAsync(item.Id,x=>x with{PositionSeconds=1});
        check(missing==null&&(await first.GetAllAsync()).Count==0,"late metadata and playback updates cannot recreate a removed source");

        var parent=new MediaSource("parent","Movies",SourceKind.Local,root);
        var nested=parent with{Id="child",Location=Path.Combine(root,"Films")};
        var local=new MediaItem{Id="local",Path=Path.Combine(nested.Location,"Movie.mkv"),Title="Movie",SourceId="opened-files"};
        await first.OpenLocalItemAsync(local,false);
        await first.CommitScanAsync(parent,new([local with{SourceId=parent.Id}],[]),false);
        await first.UpdateExistingAsync(local.Id,x=>x with{Title="Edited",EditedTitle="Edited",PositionSeconds=73,Favorite=true});
        await first.CommitScanAsync(nested,new([local with{SourceId=nested.Id}],[]),false);
        var shared=await second.OpenLocalItemAsync(local with{Title="Old",DurationSeconds=200},true);
        check(shared is {Title:"Edited",Favorite:true,PositionSeconds:73,DurationSeconds:200}&&shared.BelongsTo(parent.Id)&&shared.BelongsTo(nested.Id)&&!shared.BelongsTo("opened-files"),
            "direct open and nested scans preserve one item with both sources, edits and progress");
        await first.CommitScanAsync(nested,new([],["unreadable"]),true);
        check((await second.GetByIdAsync(local.Id))!.BelongsTo(nested.Id),"partial scan cannot remove a secondary source");
        await first.CommitScanAsync(nested,new([],[]),true);
        var single=await second.GetByIdAsync(local.Id);
        check(single is {Unavailable:false,AdditionalSourceIds:null}&&single.SourceId==parent.Id,"a full rescan drops only the missing secondary membership");
        await first.CommitScanAsync(nested,new([local with{SourceId=nested.Id}],[]),true);
        await first.RemoveSourceAsync(nested.Id);
        check((await second.GetByIdAsync(local.Id)) is {SourceId:"parent",AdditionalSourceIds:null,Favorite:true},"remove secondary source without losing primary");
        await second.CommitScanAsync(nested,new([local with{SourceId=nested.Id}],[]),false);
        await first.RemoveSourceAsync(parent.Id);
        check((await second.GetByIdAsync(local.Id)) is {SourceId:"child",AdditionalSourceIds:null,PositionSeconds:73,EditedTitle:"Edited"},"promote overlapping root when primary removed");
        await first.RemoveSourceAsync(nested.Id);
        check(await second.GetByIdAsync(local.Id)==null,"remove last source without orphaning shared item");
        try
        {
            await first.ImportLibraryAsync([parent],[local,local with{Id="conflicting"}]);
            throw new Exception("Conflicting backup succeeded");
        }
        catch(Microsoft.Data.Sqlite.SqliteException e) when(e.SqliteErrorCode==19){}
        check((await second.GetAllAsync()).Count==0&&(await second.GetSourcesAsync()).Count==0,"failed backup merge cannot leave partial sources or media");
        var preferencePath=Path.Combine(root,"nullable-preferences.json");
        await File.WriteAllTextAsync(preferencePath,"""{"Choices":null,"Toggles":null,"RatingSourceOrder":null,"Playlists":{"Old":null},"FavoriteSources":["child","child",null],"HomeSections":null}""");
        var prefs=new Luma.App.UiPreferences();
        prefs.Restore(Luma.App.UiPreferences.Load(preferencePath));
        check(prefs.FavoriteSources.SequenceEqual(["child"])&&prefs.HomeSections.Count>0&&prefs.Playlists["Old"].Count==0&&prefs.RatingSourceOrder.Count>0,
              "backup and preference migration repair null fields and retain favorite sources");
    }
}
