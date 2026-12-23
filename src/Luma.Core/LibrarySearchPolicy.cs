namespace Luma.Core;

public static class LibrarySearchPolicy
{
    public static readonly (string Key,string Label)[] Categories = [
        ("Playlists","播放列表"),("Movies","所有电影"),("TV Shows","所有电视剧"),("Miniseries","迷你剧"),
        ("Recent","最近添加"),("Unwatched","未观看的"),("Collections","系列"),("Genres","按类型"),
        ("Ratings","按评价"),("ReleaseDates","按发行日期"),("Certifications","按分级"),
        ("FeatureFilms","电影"),("Concerts","演唱会"),("ShortVideos","短视频"),("Other","其他")
    ];
    public static bool MatchesText(MediaItem item,string query) =>
        new[]{item.Title,item.OriginalTitle,item.EpisodeTitle,Path.GetFileName(item.Path)}
            .Any(text=>text?.Contains(query.Trim(),StringComparison.OrdinalIgnoreCase)==true);
    public static bool IsMiniseries(MediaItem item) => item.HasMetadata && item.Kind==MediaKind.Episode &&
        item.SeriesType is "Miniseries" or "Mini-Series" or "TV Mini Series";
    public static bool IsConcert(MediaItem item) => item.Kind==MediaKind.Movie && item.Keywords.Any(x=>
        x.Equals("concert",StringComparison.OrdinalIgnoreCase)||x.Equals("live concert",StringComparison.OrdinalIgnoreCase)||x=="演唱会");
    public static bool IsShort(MediaItem item) => item.Kind!=MediaKind.Episode && !IsConcert(item) &&
        (item.Keywords.Any(x=>x.Equals("short film",StringComparison.OrdinalIgnoreCase)||x=="短片") ||
         (item.DurationSeconds??item.Technical?.DurationSeconds) is >0 and <=2400);
    public static IEnumerable<string> Genres(MediaItem item) => (item.Genre??"")
        .Split([" / ",";","|",","],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase);
    public static double? Rating(MediaItem item)
    {
        var rating=item.Ratings.Where(x=>x.HasScore)
            .OrderBy(x=>x.Provider.Equals("IMDb",StringComparison.OrdinalIgnoreCase)?0:x.Provider=="TMDB"?1:2).FirstOrDefault();
        return rating==null?null:Math.Clamp(rating.Value/rating.Maximum*10,0,10);
    }
    public static int? ReleaseYear(MediaItem item) => DateOnly.TryParse(item.ReleaseDate,System.Globalization.CultureInfo.InvariantCulture,out var date)?date.Year:item.Year;
}
