using Luma.App;
using Luma.Infrastructure;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

internal static class LocalizationChecks
{
    public static async Task RunAsync(Action<bool,string> check,string root)
    {
        var path=Path.Combine(root,"language-prefs.json");
        var prefs=new UiPreferences();
        check(prefs.InterfaceLanguage=="en","new installations default to English");
        await File.WriteAllTextAsync(path,"""{"Choices":{"音频语言":"自动","显示模式":"深色"},"SectionNames":{"Movies":"我的电影"},"Watchlist":["film-id"]} """);
        prefs=UiPreferences.Load(path);
        check(prefs.InterfaceLanguage=="en","old settings without interface language default to English");
        prefs.InterfaceLanguage="zh-CN";prefs.Save(path);prefs=UiPreferences.Load(path);
        check(prefs.InterfaceLanguage=="zh-CN"&&prefs.GetChoice("显示模式","")=="深色"&&prefs.GetChoice("音频语言","")=="自动"&&prefs.SectionNames["Movies"]=="我的电影"&&prefs.Watchlist.SequenceEqual(["film-id"]),"language persistence preserves appearance, playback preferences and user data");
        prefs.InterfaceLanguage="en";prefs.Save(path);
        check(UiPreferences.Load(path).InterfaceLanguage=="en"&&UiStrings.Normalize(null)=="en"&&UiStrings.Normalize("invalid")=="en"&&UiStrings.Normalize("zh-Hans")=="zh-CN","English persists and unsupported language falls back safely");
        var culture=CultureInfo.CurrentCulture;
        UiStrings.Use("en");
        check(ReferenceEquals(culture,CultureInfo.CurrentCulture)&&UiStrings.Get("设置")=="Settings","interface switching leaves numeric and date formatting culture intact");
        check(UiStrings.Format($@"继续 {TimeSpan.FromSeconds(6072):hh\:mm\:ss}")=="Resume 01:41:12","resume clock survives translated composite formatting");
        var mediaName="设置";
        check(UiStrings.Format($"{mediaName}，查看详情")=="设置, view details","formatted media names remain verbatim even when they match a UI resource");
        var choices=new[]{"自动","关闭","深色"};
        check(UiStrings.Choices(choices).SequenceEqual(["Auto","Off","Dark"])&&choices.SequenceEqual(["自动","关闭","深色"]),"translated choices retain their original preference keys and values");
        var templates=UiStrings.EnglishResources.Where(x=>Regex.IsMatch(x.Key,@"\{\d+(?:[:,}])"));
        foreach(var pair in templates)
        {
            var original=CompositeFormat.Parse(pair.Key);var english=CompositeFormat.Parse(pair.Value);
            if(original.MinimumArgumentCount!=english.MinimumArgumentCount)throw new Exception("Translation argument mismatch: "+pair.Key);
            var values=Enumerable.Range(0,original.MinimumArgumentCount).Select(_=>(object)new FormatProbe()).ToArray();
            _=string.Format(CultureInfo.InvariantCulture,english,values);
        }
        check(templates.Any()&&UiStrings.EnglishResources.Count>=693,"every translated composite template validates and accepts its arguments");
        check(UiStrings.EnglishResources.Values.All(x=>!Regex.IsMatch(x,@"[\u4e00-\u9fff]")),"English UI catalog contains no untranslated Chinese text");
        check(UiStrings.Diagnostic("设置，查看详情")=="设置, view details"&&UiStrings.Diagnostic("unknown external diagnostic")=="unknown external diagnostic","formatted diagnostics preserve captured user values and unknown external messages");
        check(UiStrings.Diagnostic("第 2 季")=="Season 2"&&UiStrings.Diagnostic("3 季")=="3 seasons","specific season templates precede broad count templates");
        UiStrings.Use("zh-CN");
        check(UiStrings.Get("设置")=="设置"&&UiStrings.Format($@"继续 {TimeSpan.FromSeconds(6072):hh\:mm\:ss}")=="继续 01:41:12"&&UiStrings.Diagnostic("设置，查看详情")=="设置，查看详情","Chinese restores original labels, clocks and diagnostics");
        UiStrings.Use("en");
        await using var transfer=new BrowserTransferServer(Path.Combine(root,"english-uploads"),UiStrings.Get(BrowserTransferServer.DefaultPage),UiStrings.Diagnostic);
        await transfer.StartAsync();using var http=new HttpClient();
        var html=await http.GetStringAsync(transfer.LocalUrl);
        check(html.Contains("lang=\"en\"")&&html.Contains("Upload Files")&&!Regex.IsMatch(html,@"[\u4e00-\u9fff]"),"browser transfer serves an English page when the app is English");
        var denied=await http.GetAsync(new Uri(transfer.LocalUrl).GetLeftPart(UriPartial.Authority));
        using var invalid=new StringContent("bad",Encoding.UTF8,"text/plain");
        var rejected=await http.PostAsync(transfer.LocalUrl.Replace("/?","/upload?"),invalid);
        check(denied.StatusCode==System.Net.HttpStatusCode.Forbidden&&rejected.StatusCode==System.Net.HttpStatusCode.BadRequest&&(await rejected.Content.ReadAsStringAsync()).Contains("Select files")&&transfer.Received==0,"localized transfer validation retains session authentication and rejects invalid uploads");
    }
    private sealed class FormatProbe:IFormattable
    {
        public string ToString(string? format,IFormatProvider? provider)=>"fixture";
        public override string ToString()=>"fixture";
    }
}

