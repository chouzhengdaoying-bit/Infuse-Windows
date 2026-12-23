using Luma.Core;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Luma.Infrastructure;

public sealed partial class MetadataService
{
    private static readonly SemaphoreSlim publicRatingGate=new(1,1);
    private static DateTimeOffset nextPublicRatingRequest;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,PublicRatingPage> ratingPages=new();
    private sealed record PublicRatingPage(Uri Address,string Html);
    private bool RatingEnabled(string id)=>(options.RatingSourceOrder??RatingSources.Defaults()).Contains(id);
    private static bool ValidImdb(string? id)=>Regex.IsMatch(id??"",@"^tt\d+$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private bool NeedRating(MediaItem item,string id)
    {
        if(!options.Download||!RatingEnabled(id))return false;
        var existing=item.Ratings.FirstOrDefault(x=>RatingSources.Id(x.Provider)==id&&x.HasScore);
        if(options.Priority?.LocalMetadata==true&&existing!=null)return false;
        if(item.RatingCheckedAt.TryGetValue(id,out var checkedAt))
            return DateTimeOffset.UtcNow-checkedAt>(existing==null?TimeSpan.FromHours(12):TimeSpan.FromDays(7));
        return existing==null;
    }
    private static bool Anime(MediaItem item)=>item.Kind is MediaKind.Movie or MediaKind.Episode&&(Regex.IsMatch(item.Genre??"",@"anime|animation|动画|動畫",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))||item.Ratings.Any(x=>RatingSources.Id(x.Provider)=="myanimelist"));
    public bool NeedsOnlineRatings(MediaItem item)=>!item.IsDemo&&(
        NeedRating(item,"trakt")&&ValidImdb(item.ImdbId)&&!string.IsNullOrWhiteSpace(options.Trakt)||
        NeedRating(item,"letterboxd")&&(ValidImdb(item.ImdbId)||item.TmdbId>0)||
        NeedRating(item,"myanimelist")&&Anime(item));
    private static MediaItem CheckedRating(MediaItem item,string id)
    {
        var times=item.RatingCheckedAt.ToDictionary(x=>x.Key,x=>x.Value);times[id]=DateTimeOffset.UtcNow;
        return item with{RatingCheckedAt=times};
    }
    private async Task<MediaItem> EnrichOnlineRatingsAsync(MediaItem item,CancellationToken ct)
    {
        async Task Fetch(string id,Func<MediaItem,Task<MediaItem>> fetch)
        {
            if(!NeedRating(item,id))return;
            try{item=CheckedRating(await fetch(item),id);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch(Exception ex) when(ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
            {lock(Warnings)Warnings.Add(item.Title+" · "+id+" 暂不可用");}
        }
        if(ValidImdb(item.ImdbId)&&!string.IsNullOrWhiteSpace(options.Trakt))await Fetch("trakt",value=>Trakt(value,ct));
        if(ValidImdb(item.ImdbId)||item.TmdbId>0)await Fetch("letterboxd",value=>Letterboxd(value,ct));
        if(Anime(item))await Fetch("myanimelist",value=>MyAnimeList(value,ct));
        return item;
    }
    private async Task<PublicRatingPage> PublicRatingPageAsync(string url,CancellationToken ct)
    {
        if(ratingPages.TryGetValue(url,out var saved))return saved;
        await publicRatingGate.WaitAsync(ct);
        try
        {
            if(ratingPages.TryGetValue(url,out saved))return saved;
            var delay=nextPublicRatingRequest-DateTimeOffset.UtcNow;if(delay>TimeSpan.Zero)await Task.Delay(delay,ct);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(8));
            using var request=new HttpRequestMessage(HttpMethod.Get,url);request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; Winfuse/0.6.60)");
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
            response.EnsureSuccessStatusCode();var address=response.RequestMessage?.RequestUri??new Uri(url);
            if(address.Scheme!="https"||address.Host is not ("letterboxd.com" or "myanimelist.net"))throw new IOException("评分页面跳转到了未知来源。");
            await using var stream=await response.Content.ReadAsStreamAsync(deadline.Token);using var bytes=new MemoryStream();
            var buffer=new byte[16384];int count;
            while((count=await stream.ReadAsync(buffer,deadline.Token))>0)
            {if(bytes.Length+count>2*1024*1024)throw new IOException("评分页面超过读取上限。");bytes.Write(buffer,0,count);}
            var result=new PublicRatingPage(address,System.Text.Encoding.UTF8.GetString(bytes.ToArray()));
            // Pages are transient identity/score inputs. Bound their retained
            // HTML independently of the size of a user's media library.
            if(ratingPages.Count>=16)ratingPages.Clear();ratingPages[url]=result;return result;
        }
        finally{nextPublicRatingRequest=DateTimeOffset.UtcNow+TimeSpan.FromSeconds(1);publicRatingGate.Release();}
    }
    private async Task<MediaItem> Letterboxd(MediaItem item,CancellationToken ct)
    {
        var route=ValidImdb(item.ImdbId)?"imdb/"+item.ImdbId:"tmdb/"+item.TmdbId+(item.Kind==MediaKind.Episode?"/tv":"");
        var page=await PublicRatingPageAsync("https://letterboxd.com/"+route+"/",ct);
        return ApplyLetterboxd(item,page.Html,page.Address.AbsoluteUri);
    }
    public static MediaItem ApplyLetterboxd(MediaItem item,string html,string address)
    {
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Host!="letterboxd.com"||!Regex.IsMatch(uri.AbsolutePath,@"^/film/[^/]+/?$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))return item;
        // Verify the public film identity as well as the redirect. A similarly
        // named film, error document or generic landing page cannot supply it.
        var identity=ValidImdb(item.ImdbId)?Regex.IsMatch(html,@"imdb\.com/title/"+Regex.Escape(item.ImdbId!)+@"(?:[/\""'?])",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1)):
            item.TmdbId>0&&Regex.IsMatch(html,@"data-tmdb-id=[\""']"+item.TmdbId+@"[\""']",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1))&&Regex.IsMatch(html,@"data-tmdb-type=[\""']"+(item.Kind==MediaKind.Episode?"tv":"movie")+@"[\""']",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));
        if(!identity)return item;
        foreach(var data in ReadStructuredData(html).Where(x=>S(x,"@type") is "Movie" or "TVSeries"))
        {
            var canonical=S(data,"url");if(canonical.TrimEnd('/')!=address.Split('?')[0].TrimEnd('/'))continue;
            var rating=P(data,"aggregateRating");var score=Number(S(rating,"ratingValue"));var maximum=Number(S(rating,"bestRating"));
            var votes=Number(S(rating,"ratingCount"))??Number(S(rating,"reviewCount"));
            if(maximum==5&&score is >=.5 and <=5&&votes>0)return Rating(item,"Letterboxd",score,5,canonical);
        }
        return item;
    }
    private async Task<MediaItem> MyAnimeList(MediaItem item,CancellationToken ct)
    {
        var existing=item.Ratings.FirstOrDefault(x=>RatingSources.Id(x.Provider)=="myanimelist")?.Url;
        var url=existing!=null&&Uri.TryCreate(existing,UriKind.Absolute,out var known)&&known.Scheme=="https"&&known.Host=="myanimelist.net"&&Regex.IsMatch(known.AbsolutePath,@"^/anime/\d+(?:/|$)")?existing:
            "https://myanimelist.net/anime.php?q="+Uri.EscapeDataString(item.OriginalTitle??item.Title)+"&cat=anime";
        var page=await PublicRatingPageAsync(url,ct);
        if(Regex.IsMatch(page.Address.AbsolutePath,@"^/anime/\d+(?:/|$)"))return ApplyMyAnimeList(item,page.Html,page.Address.AbsoluteUri);
        // Search pages are only discovery. Validate each candidate's actual
        // title, release year and medium; never use a search row's loose score.
        var links=Regex.Matches(page.Html,@"href=[\""'](https://myanimelist\.net/anime/\d+/[^\""'#?]+)[\""']",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1)).Select(x=>WebUtility.HtmlDecode(x.Groups[1].Value)).Distinct().Take(4);
        var matches=new List<MediaRating>();
        foreach(var link in links)
        {
            var candidate=await PublicRatingPageAsync(link,ct);var parsed=ApplyMyAnimeList(item,candidate.Html,candidate.Address.AbsoluteUri);
            var rating=parsed.Ratings.FirstOrDefault(x=>x.Provider=="MyAnimeList");if(rating!=null&&!item.Ratings.Contains(rating))matches.Add(rating);
        }
        return matches.Count==1?Rating(item,"MyAnimeList",matches[0].Value,10,matches[0].Url):item;
    }
    public static MediaItem ApplyMyAnimeList(MediaItem item,string html,string address)
    {
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Host!="myanimelist.net"||!Regex.IsMatch(uri.AbsolutePath,@"^/anime/\d+(?:/|$)"))return item;
        string Match(string pattern)=>Regex.Match(html,pattern,RegexOptions.IgnoreCase|RegexOptions.Singleline,TimeSpan.FromSeconds(1)).Groups[1].Value;
        var names=new[]{Match(@"<h1[^>]*class=[\""'][^\""']*title-name[^\""']*[\""'][^>]*>(.*?)</h1>"),Match(@"<p[^>]*class=[\""'][^\""']*title-english[^\""']*[\""'][^>]*>(.*?)</p>"),Match(@"Japanese:</span>\s*(.*?)</div>"),Match(@"English:</span>\s*(.*?)</div>")};
        var expected=new[]{item.OriginalTitle,item.Title}.Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>Normal(x!)).ToArray();
        if(!names.Select(x=>Normal(Clean(x))).Any(expected.Contains)||item.Year==null)return item;
        var aired=Clean(Match(@"Aired:</span>\s*(.*?)</div>"));var year=Regex.Match(aired,@"\b(?:19|20)\d{2}\b").Value;
        if(year!=item.Year.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))return item;
        var medium=Clean(Match(@"Type:</span>\s*(.*?)</div>")).Trim();
        if(item.Kind==MediaKind.Movie?medium!="Movie":medium is not ("TV" or "ONA" or "OVA" or "TV Special"))return item;
        string Property(string name)=>Clean(Match(@"<span[^>]*itemprop=[\""']"+name+@"[\""'][^>]*>(.*?)</span>"));
        var score=Number(Property("ratingValue"));var votes=Number(Property("ratingCount"));
        return score is >=1 and <=10&&votes>0?Rating(item,"MyAnimeList",score,10,address.Split('?')[0]):item;
    }
}
