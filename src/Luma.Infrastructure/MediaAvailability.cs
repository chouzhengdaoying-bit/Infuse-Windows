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

    public static IReadOnlyList<MediaItem> Reconcile(IEnumerable<MediaItem> previous, MediaSource source, ScanResult scan)
    {
        var found=scan.Items.Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
        // A partial scan must never erase an inaccessible directory's entries.
        if(scan.Warnings.Count!=0)return [];
        return previous.Where(x=>x.SourceId==source.Id&&!found.Contains(x.Id)&&!x.Unavailable)
            .Select(x=>x with{Unavailable=true}).ToArray();
    }
}
