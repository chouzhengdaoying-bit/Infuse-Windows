using Luma.Core;
namespace Luma.Infrastructure;

public static class BluRayMedia
{
    public static string? Root(string path)
    {
        if(!Path.IsPathFullyQualified(path))return null;
        var root=Path.GetFileName(Path.TrimEndingDirectorySeparator(path)).Equals("BDMV",StringComparison.OrdinalIgnoreCase)?Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)):path;
        return root!=null&&File.Exists(Path.Combine(root,"BDMV","index.bdmv"))&&Directory.Exists(Path.Combine(root,"BDMV","STREAM"))?Path.GetFullPath(root):null;
    }
    public static bool IsImage(string path)=>Path.IsPathFullyQualified(path)&&
        string.Equals(Path.GetExtension(path),".iso",StringComparison.OrdinalIgnoreCase);
    public static double? MainTitleDuration(string path)
    {
        using var title=BluRayTitle.TryOpen(path);
        return title?.Duration;
    }
    public static string? Device(string path)=>IsImage(path)?path:Root(path);
    public static string PlaybackPath(string path)=>Device(path)!=null?"bd://longest":path;
    public static string? RevisionPath(string path)
    {
        if(File.Exists(path))return path;
        if(Root(path) is not {} disc)return null;
        return Path.Combine(disc,"BDMV","index.bdmv");
    }
    public static bool ContainsFragment(MediaItem disc,MediaItem item)=>disc.SourceId==item.SourceId&&item.Path.StartsWith(Path.Combine(disc.Path,"BDMV")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    // Probe only the main stream's codec; playback still follows the complete disc playlist.
    public static string ProbePath(string path)=>Root(path) is {} root
        ?Directory.EnumerateFiles(Path.Combine(root,"BDMV","STREAM"),"*.m2ts").Select(x=>new FileInfo(x)).OrderByDescending(x=>x.Length).FirstOrDefault()?.FullName??path:path;
}
