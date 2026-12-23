namespace Luma.Core;

public static class MetadataCache
{
    public static MediaItem Clear(MediaItem item)=>item with
    {
        Overview=item.EditedOverview??"",Poster=null,Backdrop=null,Logo=null,Still=null,ReleaseDate=null,
        Certification=null,ImdbId=null,TmdbId=null,TrailerUrl=null,MetadataSource=null,
        OriginalTitle=null,OriginalLanguage=null,MetadataLanguage=null,Collection=null,
        MetadataUpdatedAt=null,Genre=null,Ratings=[],RatingCheckedAt=new Dictionary<string,DateTimeOffset>(),Cast=[]
    };
}
