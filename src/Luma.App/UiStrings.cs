using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Luma.App;

// Display text only. Preference keys, media metadata, paths and user names
// retain their original values. Chinese source strings are stable resource IDs.
internal static class UiStrings
{
    private static readonly IReadOnlyDictionary<string,string> english=Load();
    private static readonly Lazy<(Regex Pattern,string Translation)[]> diagnostics=new(BuildDiagnosticPatterns);
    public static string Language { get; private set; }="en";
    public static bool English=>Language=="en";
    public static string Normalize(string? language)=>language is "zh" or "zh-CN" or "zh-Hans"?"zh-CN":"en";
    public static void Use(string? language)
    {
        Language=Normalize(language);
        CultureInfo.CurrentUICulture=CultureInfo.GetCultureInfo(English?"en-US":"zh-CN");
    }
    public static string Get(string? source)=>source==null?"":English&&english.TryGetValue(source,out var translation)?translation:source;
    public static string Format(FormattableString source)=>string.Format(CultureInfo.CurrentCulture,Get(source.Format),source.GetArguments());
    public static object? Content(object? value)=>value is string text?Get(text):value;
    public static IEnumerable<string> Choices(IEnumerable<string> values)=>values.Select(Get);
    public static IReadOnlyDictionary<string,string> EnglishResources=>english;

    // Infrastructure diagnostics already contain formatted values. Match whole
    // known templates, preserving captured file names / device names verbatim.
    public static string Diagnostic(string source)
    {
        if(!English)return source;
        var direct=Get(source);if(direct!=source)return direct;
        foreach(var (pattern,translation) in diagnostics.Value)
        {
            var match=pattern.Match(source);if(!match.Success)continue;
            return Regex.Replace(translation,@"\{(\d+)(?:[^{}]*)\}",hole=>match.Groups["v"+hole.Groups[1].Value].Value);
        }
        foreach(var (key,value) in english.Where(x=>x.Key.Length>3&&(x.Key.EndsWith('：')||x.Key.EndsWith("： "))).OrderByDescending(x=>x.Key.Length))
            if(source.StartsWith(key,StringComparison.Ordinal))return value+source[key.Length..];
        return source;
    }
    private static (Regex,string)[] BuildDiagnosticPatterns()
    {
        var result=new List<(Regex,string)>();
        foreach(var (key,value) in english.Where(x=>x.Key.Contains('{')&&!x.Key.Contains("{{"))
            .OrderByDescending(x=>Regex.Replace(x.Key,@"\{\d+(?:[^{}]*)\}","").Length))
        {
            var matches=Regex.Matches(key,@"\{(\d+)(?:[^{}]*)\}");if(matches.Count==0)continue;
            var cursor=0;var pattern="\\A";
            foreach(Match hole in matches){pattern+=Regex.Escape(key[cursor..hole.Index])+"(?<v"+hole.Groups[1].Value+">.*?)";cursor=hole.Index+hole.Length;}
            pattern+=Regex.Escape(key[cursor..])+"\\z";
            result.Add((new Regex(pattern,RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50)),value));
        }
        return result.ToArray();
    }
    private static IReadOnlyDictionary<string,string> Load()
    {
        using var stream=typeof(UiStrings).Assembly.GetManifestResourceStream("Winfuse.Strings.en.json")??throw new InvalidOperationException("English UI resources are missing.");
        return JsonSerializer.Deserialize<Dictionary<string,string>>(stream)??throw new InvalidOperationException("English UI resources are invalid.");
    }
}
