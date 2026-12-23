using System.Text.Json;
namespace Luma.App;

public sealed class UiPreferences
{
    public int Version { get; set; } = 2;
    public string InterfaceLanguage { get; set; } = "en";
    public List<string> HomeSections { get; set; } = ["Movies", "TV Shows", "Other"];
    public Dictionary<string, string> SectionNames { get; set; } = [];
    public Dictionary<string, bool> Toggles { get; set; } = [];
    public Dictionary<string, string> Choices { get; set; } = [];
    public List<string> FavoriteSources { get; set; } = [];
    public List<string> Watchlist { get; set; } = [];
    public Dictionary<string, int> Ratings { get; set; } = [];
    public List<string> RatingSourceOrder { get; set; } = Luma.Core.RatingSources.Defaults();
    public Dictionary<string,List<string>> Playlists { get; set; } = [];
    public Dictionary<string,string> Collections { get; set; } = [];
    public double? NavigationX { get; set; }
    public double? NavigationY { get; set; }
    public bool GetToggle(string key, bool fallback) => Toggles.TryGetValue(key, out var value) ? value : fallback;
    public string GetChoice(string key, string fallback) => Choices.TryGetValue(key, out var value) ? value : fallback;
    public void UseOriginalLanguageDefaults()
    {
        if(GetChoice("playback-language-version","0")=="2")return;
        foreach(var key in new[]{"音频语言","字幕语言"})
        {
            if(!Choices.TryGetValue(key,out var value)||value==Luma.Core.PlaybackLanguages.Original)Choices[key]="自动";
            else if(value=="English")Choices[key]="英语";
            else if(value=="日本語")Choices[key]="日语";
        }
        Choices.TryAdd("在线字幕语言","original");
        Choices["playback-language-version"]="2";
    }
    public void UseAutomaticEnhancementDefaults()
    {
        if(GetChoice("video-enhancement-version","0")=="1")return;
        Choices.TryAdd("RTX Video Super Resolution","自动");
        Choices.TryAdd("RTX Video HDR","自动");
        Choices["video-enhancement-version"]="1";
    }
    public static UiPreferences Load(string path)
    {
        try
        {
            var value=File.Exists(path)?JsonSerializer.Deserialize<UiPreferences>(File.ReadAllText(path))??new():new();
            // The former manual animation mode no longer participates in the
            // built-in power policy. Migrate old 4-8x settings before rendering.
            value.Choices.Remove("动画性能");
            value.RatingSourceOrder=Luma.Core.RatingSources.Normalize(value.RatingSourceOrder??Luma.Core.RatingSources.Defaults());
            if(value.Choices.TryGetValue("插帧倍数",out var multiplier))
                value.Choices["插帧倍数"]=(int.TryParse(multiplier.TrimEnd('×'),out var parsed)?Luma.Core.FrameInterpolationSelection.ClampMultiplier(parsed):2)+"×";
            return value;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, true);
    }
}
