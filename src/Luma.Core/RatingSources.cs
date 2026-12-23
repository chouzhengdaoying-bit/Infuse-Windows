namespace Luma.Core;

public record RatingSource(string Id,string Label);

public static class RatingSources
{
    public static IReadOnlyList<RatingSource> All {get;} = [
        new("library","媒体库（TMDB / 媒体服务器）"),new("trakt","Trakt"),new("imdb","IMDb"),new("metacritic","Metacritic"),
        new("tomatoes-critics","烂番茄（影评人）"),new("tomatoes-audience","烂番茄（观众）"),new("letterboxd","Letterboxd"),
        new("myanimelist","MyAnimeList"),new("personal","个人评分")];
    public static List<string> Defaults()=>["imdb","metacritic","tomatoes-critics","letterboxd","tomatoes-audience","library","trakt"];
    public static List<string> Normalize(IEnumerable<string> ids)=>ids.Where(id=>All.Any(x=>x.Id==id)).Distinct(StringComparer.Ordinal).ToList();
    public static string? Id(string provider)=>provider.Trim().ToLowerInvariant() switch
    {
        "tmdb" or "themoviedb" or "plex" or "jellyfin" or "emby" or "media server"=>"library",
        "imdb"=>"imdb","metacritic"=>"metacritic","trakt"=>"trakt",
        "rotten tomatoes" or "rottentomatoes" or "tomatometer"=>"tomatoes-critics",
        "rotten tomatoes audience" or "tomatoesaudience" or "audience"=>"tomatoes-audience",
        "letterboxd"=>"letterboxd","myanimelist"=>"myanimelist","personal"=>"personal",_=>null
    };
    public static IReadOnlyList<MediaRating> Select(MediaItem item,IEnumerable<string> enabled,int? personal=null)
    {
        var result=new List<MediaRating>();
        foreach(var id in Normalize(enabled))
        {
            if(id=="personal"){if(personal is >=1 and <=10)result.Add(new("Personal",personal.Value,10,Available:true));continue;}
            result.AddRange(item.Ratings.Where(x=>Id(x.Provider)==id));
        }
        return result;
    }
}
