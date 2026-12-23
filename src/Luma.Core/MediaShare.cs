using System.Globalization;

namespace Luma.Core;

// Share a catalogue entry. Playback locations may be private network paths
// or include a temporary authentication token, even for public trailers.
public sealed record MediaShare(string Title, string Text, Uri? PublicLink)
{
    public static MediaShare Create(MediaItem item, bool hideSpoilers, string untitled)
    {
        var title = SafeTitle(item.Title) ?? untitled;
        if (item.Year is >= 1800 and <= 9999)
            title += FormattableString.Invariant($" ({item.Year})");
        string text = title;
        if (item.Kind == MediaKind.Episode)
        {
            if (item.Season is >= 0 && item.Episode is > 0)
                text += FormattableString.Invariant($" · S{item.Season:00}E{item.Episode:00}");
            if (!SpoilerPolicy.Conceal(item, hideSpoilers) && SafeTitle(item.EpisodeTitle) is { } episode)
                text += " · " + episode;
        }

        Uri? link = null;
        if (item.ImdbId is { Length: >= 9 and <= 14 } id &&
            id.StartsWith("tt", StringComparison.Ordinal) && id.Skip(2).All(char.IsAsciiDigit))
            link = new($"https://www.imdb.com/title/{id}/");
        else if (item.TmdbId is > 0)
        {
            var type = item.Kind == MediaKind.Episode ? "tv" : "movie";
            link = new($"https://www.themoviedb.org/{type}/{item.TmdbId.Value.ToString(CultureInfo.InvariantCulture)}");
        }
        if (link != null) text += Environment.NewLine + link.AbsoluteUri;
        return new(title, text, link);
    }

    private static string? SafeTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var name = value.Trim();
        if (name.Contains("://", StringComparison.Ordinal) || name.Contains('\\') ||
            name.StartsWith('/') || (name.Length > 2 && name[1] == ':' && name[2] == '/') ||
            name.Contains("?token=", StringComparison.OrdinalIgnoreCase) ||
            name.Any(char.IsControl))
            return null;
        return name;
    }
}
