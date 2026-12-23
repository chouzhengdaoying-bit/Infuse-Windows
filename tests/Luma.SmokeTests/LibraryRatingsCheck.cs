using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;

internal static class LibraryRatingsCheck
{
    public static async Task RunAsync(string report)
    {
        var repository=new SqliteMediaRepository(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","library.db"));
        var items=await repository.GetAllAsync();
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(10)};
        var provider=new MetadataService(http,new(Trakt:TraktPkce.ClientId));
        var candidates=items.Where(x=>x.HasMetadata&&!x.IsDemo&&x.ImdbId!=null&&!x.Ratings.Any(r=>r.Provider=="Trakt")).ToArray();
        var updated=0;var next=0;
        async Task Worker()
        {
            while(next<candidates.Length)
            {
                var item=candidates[next++];var enriched=await provider.EnrichRatingsAsync(item,default);
                var rating=enriched.Ratings.FirstOrDefault(x=>x.Provider=="Trakt");if(rating==null)continue;
                var latest=await repository.GetByIdAsync(item.Id);if(latest==null)continue;
                var value=latest with{Ratings=latest.Ratings.Where(x=>x.Provider!="Trakt").Append(rating).ToArray()};
                await repository.UpsertAsync([value]);updated++;
            }
        }
        await Task.WhenAll(Enumerable.Range(0,Math.Min(2,candidates.Length)).Select(_=>Worker()));
        var after=await repository.GetAllAsync();
        var data=new{version="0.6.13",missingBefore=candidates.Length,updated,missingAfter=after.Count(x=>x.HasMetadata&&!x.IsDemo&&x.ImdbId!=null&&!x.Ratings.Any(r=>r.Provider=="Trakt")),matchedMovies=after.Count(x=>x.Kind==MediaKind.Movie&&x.HasMetadata),moviesWithTrakt=after.Count(x=>x.Kind==MediaKind.Movie&&x.HasMetadata&&x.Ratings.Any(r=>r.Provider=="Trakt")),scope="Actual public rating API backfill; updates rating only, preserving current stored watch and artwork fields; no account login."};
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(data));
    }
}
