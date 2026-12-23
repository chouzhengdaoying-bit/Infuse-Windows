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
    public static string PlaybackPath(string path)=>Root(path)!=null?"bd://longest":path;
    public static bool ContainsFragment(MediaItem disc,MediaItem item)=>disc.SourceId==item.SourceId&&item.Path.StartsWith(Path.Combine(disc.Path,"BDMV")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    // Probe only the main stream's codec; playback still follows the complete disc playlist.
    public static string ProbePath(string path)=>Root(path) is {} root
        ?Directory.EnumerateFiles(Path.Combine(root,"BDMV","STREAM"),"*.m2ts").Select(x=>new FileInfo(x)).OrderByDescending(x=>x.Length).FirstOrDefault()?.FullName??path:path;
}
