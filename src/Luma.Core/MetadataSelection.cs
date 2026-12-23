namespace Luma.Core;

public record MetadataPriority(bool EmbeddedPoster=false,bool LocalArtwork=false,bool LocalMetadata=false);

public static class MetadataSelection
{
    public static MediaItem MergeFetched(MediaItem latest,MediaItem fetched)
    {
        if(latest.Id!=fetched.Id||latest.Path!=fetched.Path||latest.FileSize!=fetched.FileSize)return latest;
        // Preserve user changes and scan state made while providers were running.
        // A cleared manual edit must not be restored by an older response.
        if(latest.EditedTitle!=fetched.EditedTitle||latest.EditedOverview!=fetched.EditedOverview)return latest;
        var times=latest.RatingCheckedAt.ToDictionary(x=>x.Key,x=>x.Value);
        foreach(var (key,time) in fetched.RatingCheckedAt)
            if(time>times.GetValueOrDefault(key))times[key]=time;
        var ratings=fetched.Ratings.Concat(latest.Ratings).GroupBy(x=>x.Provider,StringComparer.OrdinalIgnoreCase)
            .Select(group=>RatingSources.Id(group.Key) is {} source&&
                latest.RatingCheckedAt.GetValueOrDefault(source)>fetched.RatingCheckedAt.GetValueOrDefault(source)
                ?latest.Ratings.FirstOrDefault(x=>x.Provider.Equals(group.Key,StringComparison.OrdinalIgnoreCase))??group.First():group.First()).ToArray();
        return fetched with
        {
            SourceId=latest.SourceId,AdditionalSourceIds=latest.AdditionalSourceIds,RemoteId=latest.RemoteId,AddedAt=latest.AddedAt,Unavailable=latest.Unavailable,
            Title=latest.EditedTitle??fetched.Title,Overview=latest.EditedOverview??fetched.Overview,
            Watched=latest.Watched,Favorite=latest.Favorite,PositionSeconds=latest.PositionSeconds,
            Technical=fetched.Technical??latest.Technical,RatingCheckedAt=times,Ratings=ratings,
            DurationSeconds=latest.PositionSeconds>0?latest.DurationSeconds??fetched.DurationSeconds:fetched.DurationSeconds??latest.DurationSeconds
        };
    }

    public static MediaItem MergeRatings(MediaItem latest,MediaItem original,MediaItem enriched)
    {
        if(latest.Id!=original.Id||latest.ImdbId!=original.ImdbId||latest.TmdbId!=original.TmdbId||
            latest.Path!=original.Path||latest.FileSize!=original.FileSize)return latest;
        var changes=enriched.RatingCheckedAt.Where(x=>x.Value>original.RatingCheckedAt.GetValueOrDefault(x.Key)
            &&x.Value>latest.RatingCheckedAt.GetValueOrDefault(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
        if(changes.Count==0)return latest;
        var times=latest.RatingCheckedAt.ToDictionary(x=>x.Key,x=>x.Value);
        foreach(var (key,time) in changes)times[key]=time;
        var ratings=latest.Ratings.ToList();
        foreach(var value in enriched.Ratings)
        {
            var id=RatingSources.Id(value.Provider);
            if(id==null||!changes.ContainsKey(id))continue;
            var index=ratings.FindIndex(x=>RatingSources.Id(x.Provider)==id);
            if(index>=0)ratings[index]=value;else ratings.Add(value);
        }
        return latest with{RatingCheckedAt=times,Ratings=ratings};
    }

    public static MediaItem Apply(MediaItem remote,MediaItem local,MediaItem previous,MetadataPriority priority,string? embedded=null)
    {
        string? Value(string? online,string? sidecar,string? old)=>priority.LocalMetadata?First(sidecar,online,old):First(online,sidecar,old);
        string? Art(string? online,string? sidecar,string? old)=>priority.LocalArtwork?First(sidecar,online,old):First(online,sidecar,old);
        var primary=priority.LocalMetadata?local:remote;var fallback=priority.LocalMetadata?remote:local;
        var ratings=primary.Ratings.Concat(fallback.Ratings).Concat(previous.Ratings).GroupBy(x=>x.Provider,StringComparer.OrdinalIgnoreCase).Select(x=>x.First()).ToArray();
        return remote with
        {
            Title=previous.EditedTitle??Value(remote.HasMetadata?remote.Title:null,local.Title,previous.Title)??previous.Title,
            EpisodeTitle=Value(remote.EpisodeTitle,local.EpisodeTitle,previous.EpisodeTitle),Overview=previous.EditedOverview??Value(remote.Overview,local.Overview,previous.Overview)??"",
            Year=primary.Year??fallback.Year??previous.Year,Genre=Value(remote.Genre,local.Genre,previous.Genre),
            ReleaseDate=Value(remote.ReleaseDate,local.ReleaseDate,previous.ReleaseDate),Certification=Value(remote.Certification,local.Certification,previous.Certification),
            SeriesType=Value(remote.SeriesType,local.SeriesType,previous.SeriesType),OriginalTitle=Value(remote.OriginalTitle,local.OriginalTitle,previous.OriginalTitle),
            ImdbId=First(remote.ImdbId,local.ImdbId,previous.ImdbId),TmdbId=remote.TmdbId??local.TmdbId??previous.TmdbId,
            Keywords=primary.Keywords.Concat(fallback.Keywords).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            Cast=primary.Cast.Count>0?primary.Cast:fallback.Cast.Count>0?fallback.Cast:previous.Cast,Ratings=ratings,
            DurationSeconds=remote.DurationSeconds??local.DurationSeconds??previous.DurationSeconds,
            MetadataSource=First(primary.MetadataSource,fallback.MetadataSource,previous.MetadataSource),
            Poster=priority.EmbeddedPoster?First(embedded,Art(remote.Poster,local.Poster,previous.Poster)):First(Art(remote.Poster,local.Poster,null),embedded,previous.Poster),
            Backdrop=Art(remote.Backdrop,local.Backdrop,previous.Backdrop),Logo=Art(remote.Logo,local.Logo,previous.Logo),Still=Art(remote.Still,local.Still,previous.Still)
        };
    }
    private static string? First(params string?[] values)=>values.FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x));
}
