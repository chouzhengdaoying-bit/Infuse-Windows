using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;

internal static class LibrarySearchChecks
{
    public static async Task RunAsync(Action<bool,string> check,string root)
    {
        check(LibrarySearchPolicy.Categories.Select(x=>x.Key).SequenceEqual(["Playlists","Movies","TV Shows","Miniseries","Recent","Unwatched","Collections","Genres","Ratings","ReleaseDates","Certifications","FeatureFilms","Concerts","ShortVideos","Other"]),"search category order matches the two reference screenshots");
        var film=new MediaItem{Id="search-film",Path="C:/video/hidden-file-name.mkv",Title="译名",OriginalTitle="Original Title",MetadataSource="TMDB",Genre="Music / Documentary",Year=2010,ReleaseDate="2011-01-02"};
        check(LibrarySearchPolicy.MatchesText(film," original ")&&LibrarySearchPolicy.MatchesText(film,"HIDDEN-FILE")&&!LibrarySearchPolicy.MatchesText(film,"missing"),"search includes original titles and filenames with trimmed case-insensitive matching");
        var episode=film with{Kind=MediaKind.Episode,Season=1,DurationSeconds=1200};
        check(!LibrarySearchPolicy.IsMiniseries(episode)&&LibrarySearchPolicy.IsMiniseries(episode with{SeriesType="Miniseries"})&&!LibrarySearchPolicy.IsShort(episode),"one local season does not invent miniseries metadata and short episodes remain TV shows");
        check(!LibrarySearchPolicy.IsConcert(film)&&LibrarySearchPolicy.IsConcert(film with{Keywords=["live concert"]}),"Music genre alone does not misclassify a film as a concert");
        check(!LibrarySearchPolicy.IsShort(film)&&LibrarySearchPolicy.IsShort(film with{DurationSeconds=1800})&&LibrarySearchPolicy.IsShort(film with{Keywords=["short film"]})&&!LibrarySearchPolicy.IsShort(film with{Keywords=["concert"],DurationSeconds=1200}),"short-video filtering uses known duration or explicit tags and preserves concert classification");
        check(LibrarySearchPolicy.Genres(film with{Genre="Action / Science Fiction / Action"}).SequenceEqual(["Action","Science Fiction"]),"genre browsing splits labels without duplicate genre rows");
        check(LibrarySearchPolicy.Rating(film)==null&&LibrarySearchPolicy.Rating(film with{Ratings=[new("Metacritic",70,100),new("IMDb",8.8,10)]})==8.8,"rating browsing normalizes scores and keeps absent ratings unknown");
        check(LibrarySearchPolicy.ReleaseYear(film)==2011&&LibrarySearchPolicy.ReleaseYear(film with{ReleaseDate=null})==2010,"release-date browsing prefers the metadata date then its known year");
        var legacy=JsonSerializer.Deserialize<MediaItem>("""{"Id":"old","Title":"Old","Path":"file.mkv"}""")!;
        check(legacy.Keywords.Count==0&&legacy.SeriesType==null,"old library records remain valid without new category metadata");
        var repository=new SqliteMediaRepository(Path.Combine(root,"search-categories.db"));await repository.InitializeAsync();
        var value=episode with{SeriesType="Miniseries",Keywords=["concert","short film"]};await repository.UpsertAsync([value]);var saved=await repository.GetByIdAsync(value.Id);
        check(saved?.SeriesType=="Miniseries"&&saved.Keywords.SequenceEqual(value.Keywords),"category metadata survives library persistence");
        UiStrings.Use("en");check(LibrarySearchPolicy.Categories.All(x=>!UiStrings.Get(x.Label).Any(c=>c>=0x4e00&&c<=0x9fff)),"all reference search categories have English translations");
    }
}
