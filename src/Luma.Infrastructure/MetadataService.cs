using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Luma.Core;
namespace Luma.Infrastructure;

public record MetadataOptions(string Tmdb = "", string Omdb = "", string Trakt = "", string Language = "自动",MetadataPriority? Priority=null,bool Download=true,IReadOnlyList<string>? RatingSourceOrder=null);

// Only title, release year and public IDs are sent to providers; never local paths.
public sealed partial class MetadataService(HttpClient http, MetadataOptions options) : IMetadataProvider
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, JsonElement> cache = new();
    public List<string> Warnings { get; } = [];
    private static string S(JsonElement j, string name) => j.ValueKind==JsonValueKind.Object && j.TryGetProperty(name,out var v) && v.ValueKind!=JsonValueKind.Null ? v.ToString() : "";
    private static JsonElement P(JsonElement j,string name) => j.ValueKind==JsonValueKind.Object && j.TryGetProperty(name,out var v)?v:default;
    private static IEnumerable<JsonElement> A(JsonElement j) => j.ValueKind==JsonValueKind.Array ? j.EnumerateArray() : [];
    private static double? Number(string value) => double.TryParse(value,NumberStyles.Any,CultureInfo.InvariantCulture,out var n)?n:null;
    private static string? Url(string value) => Uri.TryCreate(value,UriKind.Absolute,out var u) && u.Scheme=="https"?value:null;
    private static string Clean(string text) => WebUtility.HtmlDecode(Regex.Replace(text,"<[^>]*>",""));
    private static string Normal(string text) => Regex.Replace(text.ToLowerInvariant().Replace("&","and"),@"[^\p{L}\p{N}]","");
    private static string? TmdbImage(string path,string size="w780") => path.StartsWith('/')?$"https://image.tmdb.org/t/p/{size}{path}":null;
    private async Task<JsonElement> Get(string url,CancellationToken ct,string? bearer=null,string? trakt=null)
    {
        if(cache.TryGetValue(url,out var saved))return saved;
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd("Winfuse/0.5");
        if(bearer!=null)request.Headers.Authorization=new("Bearer",bearer);
        if(trakt!=null){request.Headers.Add("trakt-api-version","2");request.Headers.Add("trakt-api-key",trakt);}
        using var response=await http.SendAsync(request,ct);
        if(!response.IsSuccessStatusCode)cache[url]=default;
        response.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return cache[url]=doc.RootElement.Clone();
    }
    public Task<MediaItem> EnrichAsync(MediaItem item,CancellationToken ct)=>EnrichAsync(item,ct,null);
    public async Task<MediaItem> EnrichAsync(MediaItem item,CancellationToken ct,Func<MediaItem,Task>? firstMatch,bool includeSupplemental=true)
    {
        if(item.IsDemo)return item;
        var priority=options.Priority??new();
        var local=MetadataCache.Clear(item) with{Title="",Year=null,DurationSeconds=null};
        try{local=await ReadLocalAsync(local,ct);}
        catch(Exception ex) when(ex is IOException or XmlException or UnauthorizedAccessException){lock(Warnings)Warnings.Add($"{item.Title} · NFO 暂不可用");}
        string? embedded=null;
        if(priority.EmbeddedPoster||item.Poster==null&&local.Poster==null)
        {
            try{embedded=await EmbeddedArtwork.Shared.ResolveAsync(item.Path,ct);}
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){lock(Warnings)Warnings.Add($"{item.Title} · 内嵌海报暂不可用");}
        }
        var enriched=MetadataCache.Clear(item) with{Title=item.EditedTitle??item.OriginalTitle??item.Title,Year=item.Year,ImdbId=item.ImdbId??local.ImdbId,TmdbId=item.TmdbId??local.TmdbId};var published=false;
        async Task Try(string name,Func<Task<MediaItem>> run)
        {
            try { enriched=await run(); }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch(Exception ex) when(ex is HttpRequestException or JsonException or OperationCanceledException or IOException or XmlException)
            {lock(Warnings)Warnings.Add($"{item.Title} · {name} 暂不可用");}
            if(!published&&enriched.HasMetadata){published=true;if(firstMatch!=null)await firstMatch(MetadataSelection.Apply(enriched,local,item,priority,embedded));}
        }
        if(options.Download)
        {
        await Try("Cinemeta",()=>Cinemeta(enriched,ct));
        if(item.Kind==MediaKind.Episode)await Try("TVmaze",()=>Tvmaze(enriched,ct));
        else if(includeSupplemental&&enriched.Cast.Count>0&&string.IsNullOrWhiteSpace(options.Tmdb))await Try("演职员头像",()=>Portraits(enriched,ct));
        if(includeSupplemental&&enriched.ImdbId!=null)await Try("Metacritic",()=>PublicMetacritic(enriched,ct));
        if(includeSupplemental&&enriched.TmdbId!=null && string.IsNullOrWhiteSpace(options.Tmdb))await Try("TMDB 页面",()=>PublicTmdb(enriched,ct));
        if(!string.IsNullOrWhiteSpace(options.Tmdb))await Try("TMDB",()=>Tmdb(enriched,ct));
        if(includeSupplemental&&!string.IsNullOrWhiteSpace(options.Omdb))await Try("OMDb",()=>Omdb(enriched,ct));
        if(includeSupplemental)await Try("外部评分",()=>EnrichOnlineRatingsAsync(enriched,ct));
        }
        enriched=MetadataSelection.Apply(enriched,local,item,priority,embedded);
        enriched=enriched with{Title=ChineseText.Simplified(enriched.Title),Overview=ChineseText.Simplified(enriched.Overview),EpisodeTitle=enriched.EpisodeTitle==null?null:ChineseText.Simplified(enriched.EpisodeTitle),Genre=enriched.Genre==null?null:ChineseText.Simplified(enriched.Genre),Collection=enriched.Collection==null?null:ChineseText.Simplified(enriched.Collection),Cast=enriched.Cast.Select(x=>x with{Name=ChineseText.Simplified(x.Name),Role=ChineseText.Simplified(x.Role)}).ToArray()};
        return enriched.MetadataSource==null||!includeSupplemental?enriched:enriched with {MetadataUpdatedAt=DateTimeOffset.UtcNow};
    }
    public async Task<MediaItem> EnrichRatingsAsync(MediaItem item,CancellationToken ct)
    {
        if(item.IsDemo||!options.Download)return item;
        try{return await EnrichOnlineRatingsAsync(item,ct);}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception ex) when(ex is HttpRequestException or JsonException or OperationCanceledException or IOException)
        {lock(Warnings)Warnings.Add($"{item.Title} · 外部评分暂不可用");return item;}
    }
    private static MediaItem Rating(MediaItem item,string source,double? value,double max,string? url=null)
    {
        if(value is not double n || n<0 || n>max)return item;
        return item with {Ratings=item.Ratings.Where(x=>x.Provider!=source).Append(new(source,n,max,url,Available:true)).ToArray()};
    }
    private async Task<MediaItem> Cinemeta(MediaItem item,CancellationToken ct)
    {
        var type=item.Kind==MediaKind.Movie?"movie":"series";var id=item.ImdbId;var searchTitle=item.OriginalTitle??item.Title;
        if(id==null)
        {
            var search=await Get($"https://v3-cinemeta.strem.io/catalog/{type}/top/search={Uri.EscapeDataString(searchTitle)}.json",ct);
            var matches=A(P(search,"metas")).Where(x=>Normal(S(x,"name"))==Normal(searchTitle));
            if(item.Kind==MediaKind.Movie && item.Year!=null)matches=matches.Where(x=>S(x,"releaseInfo").StartsWith(item.Year.ToString()!));
            var candidates=matches.ToArray();if(candidates.Length!=1)return item;id=S(candidates[0],"id");
        }
        if(!Regex.IsMatch(id??"",@"^tt\d+$"))return item;
        var m=P(await Get($"https://v3-cinemeta.strem.io/meta/{type}/{id}.json",ct),"meta");if(m.ValueKind!=JsonValueKind.Object)return item;
        var cast=A(P(m,"director")).Select(x=>new CastMember(x.GetString()??"","导演"))
            .Concat(A(P(m,"cast")).Select(x=>new CastMember(x.GetString()??"",""))).ToArray();
        var duration=Number(Regex.Match(S(m,"runtime"),@"\d+").Value)*60;
        item=item with {ImdbId=id,Title=S(m,"name") is {Length:>0} name?name:item.Title,OriginalTitle=S(m,"name"),TmdbId=(int?)Number(S(m,"moviedb_id")),Overview=S(m,"description"),
            Poster=Url(S(m,"poster")),Backdrop=Url(S(m,"background")),Logo=Url(S(m,"logo")),
            Genre=string.Join(" / ",A(P(m,"genres")).Select(x=>x.GetString())),
            Year=(int?)Number(S(m,"year")[..Math.Min(4,S(m,"year").Length)])??item.Year,
            ReleaseDate=S(m,"released").Split('T')[0],DurationSeconds=duration??item.DurationSeconds,Cast=cast,MetadataSource="Cinemeta"};
        item=Rating(item,"IMDb",Number(S(m,"imdbRating")),10,$"https://www.imdb.com/title/{id}/");
        if(item.Kind==MediaKind.Episode)item=item with {Ratings=item.Ratings.Select(x=>x.Provider=="IMDb"?x with{Scope="整剧"}:x).ToArray()};
        var trailer=A(P(m,"trailers")).FirstOrDefault(x=>Regex.IsMatch(S(x,"source"),@"^[a-zA-Z0-9_-]{11}$"));
        if(trailer.ValueKind==JsonValueKind.Object)item=item with {TrailerUrl="https://www.youtube.com/watch?v="+S(trailer,"source")};
        if(item.Kind==MediaKind.Episode)
        {
            var ep=A(P(m,"videos")).FirstOrDefault(x=>Number(S(x,"season"))==item.Season&&Number(S(x,"episode"))==item.Episode);
            if(ep.ValueKind==JsonValueKind.Object)item=item with {EpisodeTitle=S(ep,"title"),Overview=S(ep,"overview"),Still=Url(S(ep,"thumbnail")),ReleaseDate=S(ep,"released").Split('T')[0]};
        }
        return item;
    }
    private async Task<MediaItem> Tvmaze(MediaItem item,CancellationToken ct)
    {
        var searchTitle=item.OriginalTitle??item.Title;
        var search=await Get("https://api.tvmaze.com/search/shows?q="+Uri.EscapeDataString(searchTitle),ct);
        var matches=A(search).Select(x=>P(x,"show")).Where(x=>Normal(S(x,"name"))==Normal(searchTitle)).ToArray();
        if(matches.Length!=1)return item;var show=matches[0];var id=S(show,"id");
        var cast=await Get($"https://api.tvmaze.com/shows/{id}/cast",ct);
        var ep=await Get($"https://api.tvmaze.com/shows/{id}/episodebynumber?season={item.Season}&number={item.Episode}",ct);
        item=item with {Poster=item.Poster??Url(S(P(show,"image"),"original")),EpisodeTitle=S(ep,"name"),Overview=Clean(S(ep,"summary")),
            Still=Url(S(P(ep,"image"),"original")),ReleaseDate=S(ep,"airdate"),DurationSeconds=Number(S(ep,"runtime"))*60??item.DurationSeconds,
            Cast=A(cast).Select(x=>new CastMember(S(P(x,"person"),"name"),S(P(x,"character"),"name"),Url(S(P(P(x,"person"),"image"),"medium")))).ToArray(),MetadataSource="Cinemeta / TVmaze"};
        return Rating(item,"TVmaze",Number(S(P(ep,"rating"),"average")),10,S(ep,"url"));
    }
    private async Task<MediaItem> Portraits(MediaItem item,CancellationToken ct)
    {
        var cast=new List<CastMember>();
        foreach(var member in item.Cast.Take(12))
        {
            var result=await Get("https://api.tvmaze.com/search/people?q="+Uri.EscapeDataString(member.Name),ct);
            var candidates=A(result).Select(x=>P(x,"person")).Where(x=>Normal(S(x,"name"))==Normal(member.Name)).ToArray();
            cast.Add(candidates.Length==1?member with {Portrait=Url(S(P(candidates[0],"image"),"medium"))}:member);
        }
        return item with {Cast=cast};
    }
    public static IReadOnlyList<JsonElement> ReadStructuredData(string html)
    {
        var result=new List<JsonElement>();
        foreach(Match match in Regex.Matches(html,"<script[^>]*type=[\"']application/ld\\+json[\"'][^>]*>(.*?)</script>",RegexOptions.Singleline|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2)))
        {
            var text=Regex.Replace(match.Groups[1].Value,@"/\*.*?\*/","",RegexOptions.Singleline,TimeSpan.FromSeconds(2)).Trim();
            try{using var doc=JsonDocument.Parse(text);var j=doc.RootElement;result.AddRange(j.ValueKind==JsonValueKind.Array?j.EnumerateArray().Select(x=>x.Clone()):[j.Clone()]);}catch(JsonException){}
        }
        return result;
    }
    private async Task<JsonElement> Structured(string url,CancellationToken ct)
    {
        if(cache.TryGetValue(url,out var value))return value;
        using var request=new HttpRequestMessage(HttpMethod.Get,url);request.Headers.UserAgent.ParseAdd("Winfuse/0.5");
        using var response=await http.SendAsync(request,ct);response.EnsureSuccessStatusCode();
        var html=await response.Content.ReadAsStringAsync(ct);
        var m=ReadStructuredData(html).FirstOrDefault(x=>S(x,"@type") is "Movie" or "TVSeries" or "TVSeason");
        cache[url]=m;return m;
    }
    private async Task<MediaItem> PublicMetacritic(MediaItem item,CancellationToken ct)
    {
        var title=item.OriginalTitle??item.Title;
        var slug=Regex.Replace(title.ToLowerInvariant().Replace("&","and").Replace("'",""),"[^a-z0-9]+","-").Trim('-');
        var url=item.Kind==MediaKind.Movie?$"https://www.metacritic.com/movie/{slug}/":$"https://www.metacritic.com/tv/{slug}/season-{item.Season}/";
        var m=await Structured(url,ct);return ApplyMetacritic(item,m,url);
    }
    public static MediaItem ApplyMetacritic(MediaItem item,JsonElement m,string url)
    {
        if(m.ValueKind!=JsonValueKind.Object)return item;
        var title=item.OriginalTitle??item.Title;
        // Slugs are merely candidates: validate the identity before accepting a rating.
        if(item.Kind==MediaKind.Movie)
        {if(Normal(S(m,"name"))!=Normal(title)||item.Year!=null&&!S(m,"datePublished").StartsWith(item.Year.ToString()!))return item;}
        else if(Normal(S(P(m,"partOfSeries"),"name"))!=Normal(title)||Number(S(m,"seasonNumber"))!=item.Season)return item;
        var score=P(m,"aggregateRating");var value=Number(S(score,"ratingValue"));var maximum=Number(S(score,"bestRating"))??100;
        var count=Number(S(score,"ratingCount"))??Number(S(score,"reviewCount"));
        // Metacritic uses a numeric zero for unpublished/TBD aggregates.
        // A published zero requires enough contributing critic reviews.
        var available=value is {} n&&double.IsFinite(n)&&n>=0&&n<=maximum&&(count!=0)&&(n>0||count>=4);
        item=item with{Ratings=item.Ratings.Where(x=>x.Provider!="Metacritic").Append(new("Metacritic",value??0,maximum,url,Available:available)).ToArray()};
        if(item.Kind==MediaKind.Episode)item=item with {Ratings=item.Ratings.Select(x=>x.Provider=="Metacritic"?x with{Scope=$"第 {item.Season} 季"}:x).ToArray()};
        return item with {Certification=S(m,"contentRating") is {Length:>0} c?c:item.Certification};
    }
    private async Task<MediaItem> PublicTmdb(MediaItem item,CancellationToken ct)
    {
        var type=item.Kind==MediaKind.Movie?"movie":"tv";var url=$"https://www.themoviedb.org/{type}/{item.TmdbId}?language={LanguageFor(item.OriginalLanguage??"",options.Language)}";
        var m=await Structured(url,ct);if(m.ValueKind!=JsonValueKind.Object)return item;
        var canonical=S(m,"url");if(!canonical.StartsWith($"https://www.themoviedb.org/{type}/{item.TmdbId}",StringComparison.Ordinal))return item;
        var score=P(m,"aggregateRating");item=Rating(item,"TMDB",Number(S(score,"ratingValue")),Number(S(score,"bestRating"))??10,url);
        if(item.Kind==MediaKind.Episode)item=item with {Ratings=item.Ratings.Select(x=>x.Provider=="TMDB"?x with{Scope="整剧"}:x).ToArray()};
        return item with {Title=S(m,"name") is {Length:>0} title?title:item.Title,
            Overview=item.Kind==MediaKind.Movie&&S(m,"description") is {Length:>0} plot?plot:item.Overview,
            Poster=Url(S(m,"image"))??item.Poster,Genre=string.Join(" / ",A(P(m,"genre")).Select(x=>x.ToString())),MetadataSource=(item.MetadataSource+" / TMDB").Trim(' ','/')};
    }
    public static string LanguageFor(string originalLanguage,string preference="自动")=>preference switch
    {
        "简体中文"=>"zh-CN","英语"=>"en-US","日语"=>"ja-JP","韩语"=>"ko-KR","法语"=>"fr-FR","德语"=>"de-DE","西班牙语"=>"es-ES",
        _=>originalLanguage=="en"?"en-US":"zh-CN"
    };
    private Task<JsonElement> TmdbGet(string path,CancellationToken ct,string language="en-US")
    {
        var key=options.Tmdb.Trim();var url="https://api.themoviedb.org/3/"+path+(path.Contains('?')?"&":"?")+"language="+language;
        return key.Length==32?Get(url+"&api_key="+Uri.EscapeDataString(key),ct):Get(url,ct,key);
    }
    private async Task<MediaItem> Tmdb(MediaItem item,CancellationToken ct)
    {
        var type=item.Kind==MediaKind.Movie?"movie":"tv";var id=item.TmdbId;
        if(id==null)
        {
            var search=await TmdbGet($"search/{type}?query={Uri.EscapeDataString(item.Title)}",ct);
            var found=A(P(search,"results")).Where(x=>new[]{S(x,"title"),S(x,"original_title"),S(x,"name"),S(x,"original_name")}.Any(n=>Normal(n)==Normal(item.Title)))
                .Where(x=>type=="tv"||item.Year==null||S(x,"release_date").StartsWith(item.Year.ToString()!)).ToArray();
            if(found.Length!=1)return item;id=(int?)Number(S(found[0],"id"));
        }
        var identity=await TmdbGet($"{type}/{id}",ct);
        var originalLanguage=S(identity,"original_language");var language=LanguageFor(originalLanguage,options.Language);var imageLanguage=language.Split('-')[0];
        var m=await TmdbGet($"{type}/{id}?append_to_response=credits,external_ids,images,release_dates,content_ratings,videos,keywords&include_image_language={imageLanguage},null",ct,language);
        var detail=item.Kind==MediaKind.Episode?await TmdbGet($"tv/{id}/season/{item.Season}/episode/{item.Episode}",ct,language):m;
        var cert=type=="movie"?A(P(A(P(P(m,"release_dates"),"results")).FirstOrDefault(x=>S(x,"iso_3166_1")=="US"),"release_dates")).Select(x=>S(x,"certification")).FirstOrDefault(x=>x.Length>0):S(A(P(P(m,"content_ratings"),"results")).FirstOrDefault(x=>S(x,"iso_3166_1")=="US"),"rating");
        var title=S(m,type=="movie"?"title":"name");
        item=item with {TmdbId=id,OriginalLanguage=originalLanguage,MetadataLanguage=language,OriginalTitle=S(m,type=="movie"?"original_title":"original_name"),Collection=S(P(m,"belongs_to_collection"),"name") is {Length:>0} collection?collection:null,Title=title.Length>0?title:item.Title,Overview=S(detail,"overview"),
            EpisodeTitle=item.Kind==MediaKind.Episode?S(detail,"name"):item.EpisodeTitle,Poster=TmdbImage(S(m,"poster_path"))??item.Poster,
            Backdrop=TmdbImage(S(m,"backdrop_path"),"w1280")??item.Backdrop,Still=TmdbImage(S(detail,"still_path"))??item.Still,
            Logo=TmdbImage(S(A(P(P(m,"images"),"logos")).Where(x=>S(x,"iso_639_1")==imageLanguage||S(x,"iso_639_1")=="").OrderBy(x=>S(x,"iso_639_1")==imageLanguage?0:1).FirstOrDefault(),"file_path")),
            Certification=cert,Genre=string.Join(" / ",A(P(m,"genres")).Select(x=>S(x,"name"))),
            SeriesType=type=="tv"&&S(m,"type") is {Length:>0} seriesType?seriesType:item.SeriesType,
            Keywords=item.Keywords.Concat(A(P(P(m,"keywords"),type=="movie"?"keywords":"results")).Select(x=>S(x,"name")).Where(x=>x.Length>0)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            ReleaseDate=S(detail,type=="movie"?"release_date":"air_date") is {Length:>0} released?released:item.ReleaseDate,
            DurationSeconds=Number(S(detail,"runtime"))*60??item.DurationSeconds,
            ImdbId=S(P(m,"external_ids"),"imdb_id") is {Length:>0} imdb?imdb:item.ImdbId,
            Cast=A(P(P(m,"credits"),"crew")).Where(x=>S(x,"job")=="Director").Select(x=>new CastMember(S(x,"name"),"导演",TmdbImage(S(x,"profile_path"),"w185")))
                .Concat(A(P(P(m,"credits"),"cast")).Take(20).Select(x=>new CastMember(S(x,"name"),S(x,"character"),TmdbImage(S(x,"profile_path"),"w185")))).ToArray(),MetadataSource=(item.MetadataSource+" / TMDB").Trim(' ','/')};
        return Rating(item,"TMDB",Number(S(detail,"vote_average")),10,$"https://www.themoviedb.org/{type}/{id}");
    }
    private async Task<MediaItem> Omdb(MediaItem item,CancellationToken ct)
    {
        var q=item.ImdbId!=null?"i="+item.ImdbId:"t="+Uri.EscapeDataString(item.Title)+"&y="+item.Year;
        var m=await Get($"https://www.omdbapi.com/?apikey={Uri.EscapeDataString(options.Omdb)}&{q}&plot=full",ct);
        if(S(m,"Response")!="True")return item;
        foreach(var r in A(P(m,"Ratings")))
        {
            var provider=S(r,"Source")=="Internet Movie Database"?"IMDb":S(r,"Source");var v=S(r,"Value").Split('/');
            item=Rating(item,provider,Number(v[0].TrimEnd('%')),v.Length>1?Number(v[1])??100:100);
        }
        return item with {Certification=S(m,"Rated")=="N/A"?item.Certification:S(m,"Rated")};
    }
    private async Task<MediaItem> Trakt(MediaItem item,CancellationToken ct)
    {
        var path=item.Kind==MediaKind.Movie?$"movies/{item.ImdbId}/ratings":$"shows/{item.ImdbId}/seasons/{item.Season}/episodes/{item.Episode}/ratings";
        var m=await Get("https://api.trakt.tv/"+path,ct,trakt:options.Trakt);
        return Rating(item,"Trakt",Number(S(m,"rating"))*10,100);
    }
    public static async Task<MediaItem> ReadLocalAsync(MediaItem item,CancellationToken ct)
    {
        var directory=BluRayMedia.Root(item.Path)??Path.GetDirectoryName(item.Path);if(directory==null)return item;
        var nfo=Path.ChangeExtension(item.Path,".nfo");
        if(!File.Exists(nfo)&&item.Kind==MediaKind.Movie)nfo=Path.Combine(directory,"movie.nfo");
        if(File.Exists(nfo))
        {
            using var reader=XmlReader.Create(nfo,new XmlReaderSettings{Async=true,DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2_000_000});
            var doc=await XDocument.LoadAsync(reader,LoadOptions.None,ct);var root=doc.Root??throw new XmlException("NFO has no root");
            string V(string name)=>root.Element(name)?.Value??"";
            item=item with {Title=item.Kind==MediaKind.Movie&&V("title").Length>0?V("title"):item.Title,EpisodeTitle=item.Kind==MediaKind.Episode&&V("title").Length>0?V("title"):item.EpisodeTitle,
                Overview=V("plot").Length>0?V("plot"):item.Overview,Year=(int?)Number(V("year"))??item.Year,Genre=V("genre").Length>0?string.Join(" / ",root.Elements("genre").Select(x=>x.Value)):item.Genre,
                ReleaseDate=V("premiered").Length>0?V("premiered"):item.ReleaseDate,Certification=V("mpaa").Length>0?V("mpaa"):item.Certification,
                SeriesType=V("showtype").Length>0?V("showtype"):item.SeriesType,
                Keywords=item.Keywords.Concat(root.Elements("tag").Select(x=>x.Value).Where(x=>x.Length>0)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                DurationSeconds=Number(V("runtime"))*60??item.DurationSeconds,MetadataSource="NFO",
                OriginalTitle=V("originaltitle").Length>0?V("originaltitle"):item.OriginalTitle,
                ImdbId=root.Elements("uniqueid").FirstOrDefault(x=>(string?)x.Attribute("type")=="imdb")?.Value??(V("imdbid").Length>0?V("imdbid"):item.ImdbId),
                TmdbId=int.TryParse(root.Elements("uniqueid").FirstOrDefault(x=>(string?)x.Attribute("type")=="tmdb")?.Value,out var tmdb)?tmdb:item.TmdbId};
            foreach(var r in root.Element("ratings")?.Elements("rating")??[])
            {
                var provider=((string?)r.Attribute("name")??"").ToLowerInvariant() switch {"themoviedb" or "tmdb"=>"TMDB","imdb"=>"IMDb","metacritic"=>"Metacritic","trakt"=>"Trakt","tomatometer" or "rottentomatoes"=>"Rotten Tomatoes","tomatoesaudience" or "audience"=>"Rotten Tomatoes Audience","letterboxd"=>"Letterboxd","myanimelist"=>"MyAnimeList",var n=>n};
                item=Rating(item,provider,Number(r.Element("value")?.Value??""),Number((string?)r.Attribute("max")??"10")??10);
            }
            var cast=root.Elements("actor").Select(x=>new CastMember(x.Element("name")?.Value??"",x.Element("role")?.Value??"",Url(x.Element("thumb")?.Value??""))).ToArray();
            if(cast.Length>0)item=item with {Cast=cast};
        }
        string? Local(params string[] names)=>names.Select(x=>Path.Combine(directory,x)).FirstOrDefault(File.Exists);
        var stem=Path.GetFileNameWithoutExtension(item.Path);
        return item with {Poster=Local(stem+"-poster.jpg",stem+"-poster.png","poster.jpg","poster.png","folder.jpg","folder.png")??item.Poster,Backdrop=Local(stem+"-fanart.jpg",stem+"-fanart.png","fanart.jpg","fanart.png")??item.Backdrop,Logo=Local("clearlogo.png")??item.Logo,Still=Local(stem+"-thumb.jpg",stem+"-thumb.png")??item.Still};
    }
}
