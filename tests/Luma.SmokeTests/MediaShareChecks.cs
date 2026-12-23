using Luma.Core;

internal static class MediaShareChecks
{
    public static void Run(Action<bool, string> check)
    {
        var item = new MediaItem { Id = "sample", Title = "Example", Year = 2020, ImdbId = "tt1234567",
            Path = "https://alice:private@host.invalid/file?signature=secret", TrailerUrl = "file:///private" };
        var share = MediaShare.Create(item, false, "Video");
        check(share.Title == "Example (2020)" && share.Text == share.Title + Environment.NewLine +
            "https://www.imdb.com/title/tt1234567/", "Only catalogue information appears in the share payload");
        var episode = item with { Kind = MediaKind.Episode, Season = 2, Episode = 3, EpisodeTitle = "Spoiler",
            ImdbId = "tt1234567?token=secret", TmdbId = 123 };
        var hidden = MediaShare.Create(episode, true, "Video");
        check(hidden.Text.Contains("S02E03") && !hidden.Text.Contains("Spoiler") &&
            hidden.PublicLink?.AbsoluteUri == "https://www.themoviedb.org/tv/123", "Share honours episode spoilers and validates ids");
        check(MediaShare.Create(episode with { Watched = true }, true, "Video").Text.Contains("Spoiler"), "A watched episode keeps its title");
        foreach (var title in new[] { @"\\server\private", @"D:\user\example.mkv", "https://host.invalid/token", "/home/private", "Title\nPrivate" })
            check(MediaShare.Create(item with { Title = title, ImdbId = null }, false, "Video").Text == "Video (2020)",
                "Sharing never substitutes an address for the title");
    }
}
