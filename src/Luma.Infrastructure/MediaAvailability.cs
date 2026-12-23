using Luma.Core;

namespace Luma.Infrastructure;

public static class MediaAvailability
{
    // Only an accessible local volume proves deletion. A disconnected share or
    // removable disk is not evidence that its media has been deleted.
    public static bool? LocalExists(MediaItem item)
    {
        if(item.IsDemo||!Path.IsPathFullyQualified(item.Path)||item.Path.StartsWith(@"\\"))return null;
        try
        {
            if(!Directory.Exists(Path.GetPathRoot(item.Path)))return null;
            File.GetAttributes(item.Path);
            return true;
        }
        catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){return false;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return null;}
    }

    internal static MediaItem MergeScanItem(MediaItem? current,MediaItem found,bool disc,IEnumerable<MediaItem> previous)
    {
        if(current==null)
        {
            if(!disc)return found;
            var fragments=previous.Where(x=>BluRayMedia.ContainsFragment(found,x)).ToArray();
            var main=fragments.MaxBy(x=>x.FileSize);
            return main==null?found:found with
            {
                Favorite=fragments.Any(x=>x.Favorite),Watched=main.Watched,
                PositionSeconds=main.PositionSeconds,DurationSeconds=main.DurationSeconds
            };
        }
        var sameFile=current.FileSize==found.FileSize&&current.Path==found.Path;
        var shared=current.SourceId!=found.SourceId && current.SourceId!="opened-files" &&
            Path.IsPathFullyQualified(found.Path) && string.Equals(current.Path,found.Path,StringComparison.OrdinalIgnoreCase);
        var others=current.AdditionalSourceIds;
        if(shared && !current.BelongsTo(found.SourceId))
            others=[..others??[],found.SourceId];
        var merged=current with
        {
            Path=found.Path,SourceId=shared?current.SourceId:found.SourceId,AdditionalSourceIds=others,
            RemoteId=shared?current.RemoteId:found.RemoteId,Unavailable=false,
            DurationSeconds=current.DurationSeconds??found.DurationSeconds,
            Title=current.EditedTitle??(!current.HasMetadata&&disc?found.Title:current.Title),
            Year=current.Year??found.Year,FileSize=found.FileSize,Technical=sameFile?current.Technical:null
        };
        // Restore server-supplied artwork after a cache clear. Retain local
        // metadata preferences and any manually edited or intentionally empty fields.
        if(found.HasMetadata&&!current.HasMetadata)
            merged=merged with
            {
                Title=current.EditedTitle??found.Title,Overview=current.EditedOverview??found.Overview,
                EpisodeTitle=found.EpisodeTitle??current.EpisodeTitle,
                MetadataSource=found.MetadataSource,Poster=found.Poster??current.Poster,
                Backdrop=found.Backdrop??current.Backdrop,Logo=found.Logo??current.Logo,
                ImdbId=found.ImdbId??current.ImdbId,TmdbId=found.TmdbId??current.TmdbId,
                Certification=found.Certification??current.Certification,
                DurationSeconds=current.DurationSeconds??found.DurationSeconds
            };
        return merged;
    }

    internal static MediaItem? WithoutSource(MediaItem item,string sourceId)
    {
        if(!item.BelongsTo(sourceId))return item;
        var remaining=(item.AdditionalSourceIds??[]).Prepend(item.SourceId)
            .Where(id=>!string.IsNullOrEmpty(id)&&id!=sourceId).Distinct(StringComparer.Ordinal).ToArray();
        return remaining.Length==0?null:item with
        {
            SourceId=remaining[0],AdditionalSourceIds=remaining.Length>1?remaining[1..]:null
        };
    }

    public static IReadOnlyList<MediaItem> Reconcile(IEnumerable<MediaItem> previous, MediaSource source, ScanResult scan)
    {
        var found=scan.Items.Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
        // A partial scan must never erase an inaccessible directory's entries.
        if(scan.Warnings.Count!=0)return [];
        return previous.Where(x=>x.BelongsTo(source.Id)&&!found.Contains(x.Id)&&(!x.Unavailable||x.AdditionalSourceIds is { Count: >0 }))
            .Select(x=>WithoutSource(x,source.Id)??x with{Unavailable=true}).ToArray();
    }
}
