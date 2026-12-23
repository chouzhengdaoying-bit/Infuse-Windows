namespace Luma.Core;

public enum MediaKind { Movie, Episode }
public enum SourceKind { Local, Smb, Nfs, WebDav, Plex, Jellyfin, Emby, Ftp, Cloud, Url }
public record MediaSource(string Id, string Name, SourceKind Kind, string Location, string? Provider = null);
public record MediaItem
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Path { get; init; }
    public string SourceId { get; init; } = "demo";
    // Nested local roots can share one library item and playback history.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? AdditionalSourceIds { get; init; }
    public bool BelongsTo(string sourceId) => SourceId == sourceId || AdditionalSourceIds?.Contains(sourceId) == true;
    public MediaKind Kind { get; init; }
    public int? Year { get; init; }
    public int? Season { get; init; }
    public int? Episode { get; init; }
    public string? EpisodeTitle { get; init; }
    public string? Genre { get; init; }
    public string? SeriesType { get; init; }
    public IReadOnlyList<string> Keywords { get; init; } = [];
    public string Overview { get; init; } = "";
    public string? EditedTitle { get; init; }
    public string? EditedOverview { get; init; }
    public string Artwork { get; init; } = "01";
    public string? Poster { get; init; }
    public string? Backdrop { get; init; }
    public string? Logo { get; init; }
    public string? Still { get; init; }
    public string? ReleaseDate { get; init; }
    public string? Certification { get; init; }
    public string? ImdbId { get; init; }
    public int? TmdbId { get; init; }
    public string? TrailerUrl { get; init; }
    public string? MetadataSource { get; init; }
    public string? OriginalTitle { get; init; }
    public string? OriginalLanguage { get; init; }
    public string? MetadataLanguage { get; init; }
    public string? Collection { get; init; }
    public DateTimeOffset? MetadataUpdatedAt { get; init; }
    public IReadOnlyList<MediaRating> Ratings { get; init; } = [];
    public IReadOnlyDictionary<string,DateTimeOffset> RatingCheckedAt { get; init; } = new Dictionary<string,DateTimeOffset>();
    public IReadOnlyList<CastMember> Cast { get; init; } = [];
    public MediaTechnical? Technical { get; init; }
    public bool IsDemo { get; init; }
    public bool Unavailable { get; init; }
    public bool Favorite { get; init; }
    public bool Watched { get; init; }
    public double PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public long FileSize { get; init; }
    public string? RemoteId { get; init; }
    public bool HasMetadata => !string.IsNullOrWhiteSpace(MetadataSource);
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;
    public string Subtitle => Kind == MediaKind.Episode ? $"S{Season:00} · E{Episode:00}" : Year?.ToString() ?? "本地视频";
    public double Progress => DurationSeconds is > 0 ? Math.Clamp(PositionSeconds / DurationSeconds.Value, 0, 1) : 0;
}
public record MediaRating(string Provider, double Value, double Maximum, string? Url = null, string? Scope = null, bool? Available = null)
{
    // Older public Metacritic imports saved its TBD placeholder as zero.
    // Explicitly imported real zero scores remain valid (including local NFOs).
    public bool HasScore => double.IsFinite(Value)&&double.IsFinite(Maximum)&&Maximum>0&&Value>=0&&Value<=Maximum&&
        (Available??!(Provider.Equals("Metacritic",StringComparison.OrdinalIgnoreCase)&&Value==0&&Url?.StartsWith("https://www.metacritic.com/",StringComparison.OrdinalIgnoreCase)==true));
    public string Display => !HasScore?"—":Maximum == 100 ? $"{Value:0}%" : $"{Value:0.0}";
}
public record CastMember(string Name, string Role, string? Portrait = null);
public record MediaTrack(string Format,string Language,string Channels,string Title,bool Default);
public record MediaTechnical(string VideoCodec,int Width,int Height,double FrameRate,int BitDepth,
    long BitRate,string Hdr,string ColorSpace,IReadOnlyList<MediaTrack> Audio,IReadOnlyList<MediaTrack> Subtitles,
    double DurationSeconds,long FileSize,DateTimeOffset FileModifiedAt)
{
    public string Resolution => Width>0&&Height>0?$"{Width} × {Height}":"";
    public string ResolutionBadge => Height>=2000?"4K":Height>=1000?"1080p":Height>=700?"720p":Height>0?$"{Height}p":"";
}
public interface IMediaProbe {Task<MediaTechnical?> ProbeAsync(string path,CancellationToken ct);}
public record ScanProgress(int Discovered, string CurrentPath);
public record ScanResult(IReadOnlyList<MediaItem> Items, IReadOnlyList<string> Warnings)
{
    // Set while walking the directory, so committing a scan never re-opens a
    // share or probes every video path a second time.
    public IReadOnlySet<string> DiscIds { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}
public interface IMediaSourceProvider
{
    SourceKind Kind { get; }
    Task<ScanResult> ScanAsync(MediaSource source, IProgress<ScanProgress>? progress, CancellationToken cancellationToken);
}
public interface IMediaRepository
{
    Task ImportLibraryAsync(IReadOnlyList<MediaSource> sources,IReadOnlyList<MediaItem> items,CancellationToken ct=default);
    Task<MediaItem> OpenLocalItemAsync(MediaItem file,bool disc,CancellationToken ct=default);
    Task<bool> CommitScanAsync(MediaSource source,ScanResult scan,bool requireExisting,CancellationToken ct=default);
    Task ReplaceDiscFragmentsAsync(IReadOnlyList<MediaItem> discs,CancellationToken ct=default);
    Task RemoveDemoItemsAsync(CancellationToken ct = default);
    Task RemoveSourceAsync(string sourceId,CancellationToken ct = default);
    Task InitializeAsync(CancellationToken ct = default);
    Task<IReadOnlyList<MediaItem>> GetAllAsync(CancellationToken ct = default);
    Task<MediaItem?> GetByIdAsync(string id,CancellationToken ct = default);
    Task<MediaItem?> UpdateExistingAsync(string id,Func<MediaItem,MediaItem> update,CancellationToken ct=default);
    Task UpdateExistingAsync(IEnumerable<string> ids,Func<MediaItem,MediaItem> update,CancellationToken ct=default);
    Task UpsertAsync(IEnumerable<MediaItem> items, CancellationToken ct = default);
    Task SaveSourceAsync(MediaSource source, CancellationToken ct = default);
    Task<IReadOnlyList<MediaSource>> GetSourcesAsync(CancellationToken ct = default);
}
public interface IMetadataProvider { Task<MediaItem> EnrichAsync(MediaItem item, CancellationToken ct); }
public interface IWatchStateSync { Task SyncAsync(IEnumerable<MediaItem> items, CancellationToken ct); }
