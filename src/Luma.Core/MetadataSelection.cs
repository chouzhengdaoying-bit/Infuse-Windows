namespace Luma.Core;

public record MetadataPriority(bool EmbeddedPoster=false,bool LocalArtwork=false,bool LocalMetadata=false);

public static class MetadataSelection
{
    public static MediaItem Apply(MediaItem remote,MediaItem local,MediaItem previous,MetadataPriority priority,string? embedded=null)
    {
        string? Value(string? online,string? sidecar,string? old)=>priority.LocalMetadata?First(sidecar,online,old):First(online,sidecar,old);
        string? Art(string? online,string? sidecar,string? old)=>priority.LocalArtwork?First(sidecar,online,old):First(online,sidecar,old);
        var primary=priority.LocalMetadata?local:remote;var fallback=priority.LocalMetadata?remote:local;
        var ratings=primary.Ratings.Concat(fallback.Ratings).Concat(previous.Ratings).GroupBy(x=>x.Provider,StringComparer.OrdinalIgnoreCase).Select(x=>x.First()).ToArray();
        return remote with
        {
            Title=Value(remote.HasMetadata?remote.Title:null,local.Title,previous.Title)??previous.Title,
            EpisodeTitle=Value(remote.EpisodeTitle,local.EpisodeTitle,previous.EpisodeTitle),Overview=Value(remote.Overview,local.Overview,previous.Overview)??"",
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
