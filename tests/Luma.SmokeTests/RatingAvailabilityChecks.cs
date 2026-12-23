using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;

internal static class RatingAvailabilityChecks
{
    public static void Run(Action<bool,string> check)
    {
        const string url="https://www.metacritic.com/tv/banshee/season-2/";
        var legacy=new MediaRating("Metacritic",0,100,url,"第 2 季");
        check(!legacy.HasScore&&legacy.Display=="—","legacy Metacritic TBD zero is not displayed as a score");
        check(new MediaRating("Rotten Tomatoes",0,100).HasScore&&new MediaRating("Metacritic",0,100,Available:true).HasScore,"real explicit zero and other providers' zero scores stay valid");
        var item=new MediaItem{Id="tbd",Title="Banshee",Path="rating-fixture.mkv",Kind=MediaKind.Episode,Season=2,Ratings=[legacy]};
        check(LibrarySearchPolicy.Rating(item)==null,"unpublished Metacritic score does not classify a title as zero-rated");
        MediaItem Read(string score,string count="3",string title="Banshee")
        {
            using var json=JsonDocument.Parse(JsonSerializer.Serialize(new{partOfSeries=new{name=title},seasonNumber=2,aggregateRating=new{ratingValue=score,bestRating=100,ratingCount=int.Parse(count)}}));
            return MetadataService.ApplyMetacritic(item,json.RootElement,url);
        }
        check(Read("0").Ratings.Single().Available==false&&!Read("tbd").Ratings.Single().HasScore,"public Metacritic numeric and textual TBD markers remain unavailable");
        check(Read("77","12").Ratings.Single() is {HasScore:true,Value:77,Scope:"第 2 季"},"published Metacritic score keeps value and season scope");
        check(Read("0","4").Ratings.Single().HasScore&&!Read("0","0").Ratings.Single().HasScore,"public zero requires actual contributing critic reviews");
        check(ReferenceEquals(Read("90","10","Unrelated"),item),"rating availability parsing keeps title identity checks");
        var saved=JsonSerializer.Deserialize<MediaRating>(JsonSerializer.Serialize(legacy with{Available=false}));
        check(saved?.Available==false&&saved.Display=="—","unavailable rating state survives library serialization");
    }
}
