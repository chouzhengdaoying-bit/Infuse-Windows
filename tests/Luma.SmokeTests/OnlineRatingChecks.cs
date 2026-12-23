using Luma.Core;
using Luma.Infrastructure;
using System.Net;
using System.Text.Json;

internal static class OnlineRatingChecks
{
    internal static async Task RunAsync(Action<bool,string> check)
    {
        var movie=new MediaItem{Id="rating-film",Path="local-only-not-transmitted.mkv",Title="Spirited Away",OriginalTitle="Spirited Away",Year=2001,Kind=MediaKind.Movie,TmdbId=129,ImdbId="tt0245429",Genre="Animation / Fantasy",MetadataSource="test"};
        const string letter="<a href='https://imdb.com/title/tt0245429/'>identity</a><script type='application/ld+json'>{\"@type\":\"Movie\",\"name\":\"Spirited Away\",\"url\":\"https://letterboxd.com/film/spirited-away/\",\"aggregateRating\":{\"ratingValue\":4.2,\"bestRating\":5,\"ratingCount\":100}}</script>";
        const string mal="<h1 class='title-name'><strong>Sen to Chihiro no Kamikakushi</strong></h1><p class='title-english'>Spirited Away</p><div><span>Aired:</span>Jul 20, 2001</div><div><span>Type:</span><a>Movie</a></div><span itemprop='ratingValue'>8.7</span><span itemprop='ratingCount'>100</span>";
        check(MetadataService.ApplyLetterboxd(movie,letter,"https://letterboxd.com/film/spirited-away/").Ratings.Single() is {Provider:"Letterboxd",Value:4.2,Maximum:5},"Letterboxd keeps the source five-point scale and verified film identity");
        check(MetadataService.ApplyLetterboxd(movie with{ImdbId="tt0000000"},letter,"https://letterboxd.com/film/spirited-away/").Ratings.Count==0,"Letterboxd rejects a different IMDb identity");
        check(MetadataService.ApplyLetterboxd(movie,letter,"https://letterboxd.com/film/wrong/").Ratings.Count==0,"Letterboxd rejects a mismatched canonical page");
        check(MetadataService.ApplyLetterboxd(movie,letter.Replace("ratingCount\":100","ratingCount\":0"),"https://letterboxd.com/film/spirited-away/").Ratings.Count==0,"An unrated Letterboxd film does not become a fabricated zero");
        check(MetadataService.ApplyMyAnimeList(movie,mal,"https://myanimelist.net/anime/199").Ratings.Single() is{Provider:"MyAnimeList",Value:8.7,Maximum:10},"MyAnimeList matches alias, release year, medium and actual rating votes");
        check(MetadataService.ApplyMyAnimeList(movie with{Year=2002},mal,"https://myanimelist.net/anime/199").Ratings.Count==0,"MyAnimeList rejects the wrong release year");
        check(MetadataService.ApplyMyAnimeList(movie with{Kind=MediaKind.Episode},mal,"https://myanimelist.net/anime/199").Ratings.Count==0,"MyAnimeList does not apply a movie score to a series");
        check(MetadataService.ApplyMyAnimeList(movie,mal,"https://example.com/anime/199").Ratings.Count==0,"MyAnimeList rejects a foreign response origin");
        var handler=new Handler(letter,mal);using var http=new HttpClient(handler);var service=new MetadataService(http,new(RatingSourceOrder:["letterboxd","myanimelist"]));
        var result=await service.EnrichRatingsAsync(movie,default);
        check(result.Ratings.Count==2&&handler.Calls==2,"Enabled public sources enrich ratings without a personal account or developer key");
        check(result.RatingCheckedAt.Count==2&&!service.NeedsOnlineRatings(result),"Public rating freshness prevents duplicate queries on reopen");
        check((await service.EnrichRatingsAsync(result,default)).Ratings.Count==2&&handler.Calls==2,"A fresh rating result is reused without HTTP");
        var disabled=new MetadataService(http,new(Download:false,RatingSourceOrder:["letterboxd","myanimelist"]));
        await disabled.EnrichRatingsAsync(movie,default);check(handler.Calls==2,"Disabling automatic metadata download forbids all public rating requests");
        await new MetadataService(http,new(RatingSourceOrder:[])).EnrichRatingsAsync(movie,default);check(handler.Calls==2,"An empty enabled-source list performs no rating requests");
        var local=movie with{Ratings=[new("Letterboxd",3,5)]};var preferLocal=new MetadataService(http,new(Priority:new MetadataPriority(LocalMetadata:true),RatingSourceOrder:["letterboxd"]));
        check((await preferLocal.EnrichRatingsAsync(local,default)).Ratings.Single().Value==3&&handler.Calls==2,"Local metadata priority preserves an imported rating");
        var restored=JsonSerializer.Deserialize<MediaItem>(JsonSerializer.Serialize(result))!;
        check(restored.RatingCheckedAt.Count==2&&!service.NeedsOnlineRatings(restored),"Rating freshness survives the media-library JSON round trip");
        check(MetadataCache.Clear(result).RatingCheckedAt.Count==0,"Explicit metadata clearing invalidates online rating freshness");
        using var canceled=new CancellationTokenSource();canceled.Cancel();
        try{await new MetadataService(http,new(RatingSourceOrder:["letterboxd"])).EnrichRatingsAsync(movie,canceled.Token);check(false,"Rating cancellation must propagate");}
        catch(OperationCanceledException){check(true,"Rating cancellation propagates without saving partial scores");}
        using var failedHttp=new HttpClient(new Handler(letter,mal,true));var failed=new MetadataService(failedHttp,new(RatingSourceOrder:["letterboxd"]));
        check((await failed.EnrichRatingsAsync(movie,default)).Ratings.Count==0&&failed.Warnings.Count==1,"Upstream failure preserves the library and records a bounded warning");
    }
    private sealed class Handler(string letter,string mal,bool fail=false):HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Calls++;var isLetter=request.RequestUri!.Host=="letterboxd.com";
            return Task.FromResult(new HttpResponseMessage(fail?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK){RequestMessage=new HttpRequestMessage(HttpMethod.Get,isLetter?"https://letterboxd.com/film/spirited-away/":"https://myanimelist.net/anime/199"),Content=new StringContent(isLetter?letter:mal)});
        }
    }
    internal static async Task NetworkAsync(string output)
    {
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};
        var provider=new MetadataService(http,new(RatingSourceOrder:["letterboxd","myanimelist"]));
        var input=new MediaItem{Id="public-rating-network",Path="local-only-not-transmitted.mkv",Title="Spirited Away",OriginalTitle="Spirited Away",Year=2001,Kind=MediaKind.Movie,ImdbId="tt0245429",TmdbId=129,Genre="Animation"};
        var result=await provider.EnrichRatingsAsync(input,default);
        var passed=result.Ratings.Any(x=>x.Provider=="Letterboxd"&&x.HasScore)&&result.Ratings.Any(x=>x.Provider=="MyAnimeList"&&x.HasScore);
        await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed,date=DateTimeOffset.UtcNow,ratings=result.Ratings,warnings=provider.Warnings,checkedAt=result.RatingCheckedAt},new JsonSerializerOptions{WriteIndented=true}));
        if(!passed)throw new Exception("Live public ratings did not return both verified sources; inspect report.");
        Console.WriteLine("Live Letterboxd and MyAnimeList ratings verified.");
    }
}
