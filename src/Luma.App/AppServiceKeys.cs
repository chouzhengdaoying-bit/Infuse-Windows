using System.Reflection;
using System.Text.Json;

namespace Luma.App;

// Release application credentials are supplied by the private build, independently
// of user accounts. Source archives and library backups do not include that input.
internal static class AppServiceKeys
{
    private static readonly Lazy<IReadOnlyDictionary<string,string>> keys=new(()=>
    {
        try
        {
            using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("Winfuse.ServiceKeys.json");
            return resource==null?new Dictionary<string,string>():JsonSerializer.Deserialize<Dictionary<string,string>>(resource)??new();
        }
        catch(Exception ex) when(ex is JsonException or IOException){return new Dictionary<string,string>();}
    });
    public static string Get(string service)=>keys.Value.TryGetValue(service,out var value)?value:"";
}
