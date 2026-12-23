using System.Globalization;

namespace Luma.Core;

public static class PlaybackLanguages
{
    public const string Original = "原始语言";

    public static string Resolve(string preference, string? originalLanguage) => preference switch
    {
        Original or "自动" => Codes(originalLanguage),
        "简体中文" => Codes("zh"),
        "英语" or "English" => Codes("en"),
        "日语" or "日本語" => Codes("ja"),
        "韩语" => Codes("ko"),
        "法语" => Codes("fr"),
        "德语" => Codes("de"),
        "西班牙语" => Codes("es"),
        _ => "auto"
    };

    public static string Codes(string? language)
    {
        if(string.IsNullOrWhiteSpace(language))return "auto";
        var code=language.Trim().ToLowerInvariant().Replace('_','-').Split('-')[0];
        try
        {
            var culture=CultureInfo.GetCultureInfo(code);
            if(culture.TwoLetterISOLanguageName.Length!=2)return "auto";
            var legacy=code switch {"zh"=>",chi", "fr"=>",fre", "de"=>",ger", "nl"=>",dut", "cs"=>",cze", "el"=>",gre", "ro"=>",rum",_=>""};
            return culture.TwoLetterISOLanguageName+","+culture.ThreeLetterISOLanguageName+legacy;
        }
        catch(CultureNotFoundException){return "auto";}
    }

    public static PlaybackTrack? Preferred(IReadOnlyList<PlaybackTrack> tracks,string codes,string? currentId=null)
    {
        if(codes=="auto")return null;
        var accepted=codes.Split(',').ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Match(PlaybackTrack track)=>accepted.Contains(track.Language.Replace('_','-').Split('-')[0]);
        return tracks.FirstOrDefault(track=>track.Id==currentId&&Match(track))??tracks.FirstOrDefault(Match);
    }

    public static string Online(string preference,string? originalLanguage)
    {
        if(preference!="original")return preference;
        var code=Codes(originalLanguage).Split(',')[0];
        return code switch { "zh"=>"zh-cn", "auto"=>"en", _=>code };
    }
}
