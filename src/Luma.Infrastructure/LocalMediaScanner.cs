using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Luma.Core;
namespace Luma.Infrastructure;

public sealed partial class LocalMediaScanner : IMediaSourceProvider
{
    public SourceKind Kind => SourceKind.Local;
    public static IReadOnlyList<string> Extensions { get; } = Array.AsReadOnly(new[]{".mkv",".mp4",".mov",".avi",".m4v",".webm",".ts",".m2ts",".wmv",".iso"});
    [GeneratedRegex(@"(?i)\bS(?<s>\d{1,2})E(?<e>\d{1,3})\b")] private static partial Regex EpisodePattern();
    [GeneratedRegex(@"\b(19\d{2}|20\d{2})\b")] private static partial Regex YearPattern();
    public Task<ScanResult> ScanAsync(MediaSource source, IProgress<ScanProgress>? progress, CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (source.Kind is not (SourceKind.Local or SourceKind.Smb or SourceKind.Nfs or SourceKind.Cloud)) throw new NotSupportedException("此来源需要网络扫描器。");
        if (!Directory.Exists(source.Location)) throw new DirectoryNotFoundException(source.Location);
        var discs = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<MediaItem>(); var warnings = new List<string>(); var pending = new Stack<string>(); pending.Push(Path.GetFullPath(source.Location));
        while (pending.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(Path.Combine(directory, ".nomedia"))) continue;
                if(BluRayMedia.Root(directory) is {} disc)
                {
                    var name=Path.GetFileName(disc).Replace('.', ' ').Replace('_',' ');var year=YearPattern().Match(name);
                    var title=(year.Success?name[..year.Index]:name).Trim(' ','-','(','[');
                    var size=Directory.EnumerateFiles(Path.Combine(disc,"BDMV","STREAM")).Where(x=>Path.GetExtension(x).Equals(".m2ts",StringComparison.OrdinalIgnoreCase)).Sum(x=>new FileInfo(x).Length);
                    items.Add(new MediaItem{Id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(disc.ToUpperInvariant()))),Title=title.Length>0?title:name,Path=disc,SourceId=source.Id,Kind=MediaKind.Movie,Year=year.Success?int.Parse(year.Value):null,FileSize=size});
                    discs.Add(items[^1].Id);
                    progress?.Report(new(items.Count,disc));continue;
                }
                foreach (var child in Directory.GetDirectories(directory))
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
                foreach (var path in Directory.GetFiles(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!Extensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase)) continue;
                    double? duration=null;
                    if(BluRayMedia.IsImage(path))
                    {
                        duration=BluRayMedia.MainTitleDuration(path);
                        if(duration==null)continue; // Avoid importing non-video ISO files.
                    }
                    var full = Path.GetFullPath(path); var name = Path.GetFileNameWithoutExtension(path).Replace('.', ' ').Replace('_', ' ');
                    var episode = EpisodePattern().Match(name); var year = YearPattern().Match(name);
                    var cut = episode.Success ? episode.Index : year.Success ? year.Index : name.Length;
                    var title = name[..cut].Trim(' ', '-', '(', '['); if (title.Length == 0) title = name;
                    items.Add(new MediaItem { Id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToUpperInvariant()))), Title = title, Path = full, SourceId = source.Id, DurationSeconds=duration, Kind = episode.Success ? MediaKind.Episode : MediaKind.Movie, Season = episode.Success ? int.Parse(episode.Groups["s"].Value) : null, Episode = episode.Success ? int.Parse(episode.Groups["e"].Value) : null, Year = year.Success ? int.Parse(year.Value) : null, FileSize = new FileInfo(path).Length });
                    progress?.Report(new(items.Count, full));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { warnings.Add($"{directory}: {ex.Message}"); }
        }
        return new ScanResult(items, warnings) { DiscIds=discs };
    }, cancellationToken);
}
