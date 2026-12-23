using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NSec.Cryptography;
namespace Luma.Infrastructure;
public record DiscoveredServer(string Name,string Id,IReadOnlyList<string> Addresses,SourceCredentials Credentials);
public sealed class PlexSignIn : IDisposable
{
    internal readonly Key Key=Key.Create(SignatureAlgorithm.Ed25519);
    public string ClientId {get;}=Guid.NewGuid().ToString("N");
    public string KeyId {get;}=Guid.NewGuid().ToString("N");
    public string PinId {get;internal set;}="";
    public string Code {get;internal set;}="";
    public string AuthorizationUrl=>$"https://app.plex.tv/auth#?clientID={ClientId}&code={Uri.EscapeDataString(Code)}&context%5Bdevice%5D%5Bproduct%5D=Winfuse";
    internal static string B64(byte[] value)=>Convert.ToBase64String(value).TrimEnd('=').Replace('+','-').Replace('/','_');
    internal string DeviceJwt()
    {
        var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header=B64(JsonSerializer.SerializeToUtf8Bytes(new{alg="EdDSA",kid=KeyId,typ="JWT"}));
        var body=B64(JsonSerializer.SerializeToUtf8Bytes(new{aud="plex.tv",iss=ClientId,iat=now,nbf=now-30,exp=now+300}));
        var text=header+"."+body;return text+"."+B64(SignatureAlgorithm.Ed25519.Sign(Key,Encoding.UTF8.GetBytes(text)));
    }
    public void Dispose()=>Key.Dispose();
}
public sealed class MediaServerDiscovery(HttpClient http)
{
    private static string S(JsonElement j,string name)=>j.ValueKind==JsonValueKind.Object&&j.TryGetProperty(name,out var v)?v.ToString():"";
    private static IEnumerable<JsonElement> A(JsonElement j)=>j.ValueKind==JsonValueKind.Array?j.EnumerateArray():[];
    private static bool B(JsonElement j,string name)=>S(j,name)=="True"||S(j,name)=="true";
    private async Task<JsonElement> Json(HttpRequestMessage request,CancellationToken ct)
    {using(request){using var response=await http.SendAsync(request,ct);response.EnsureSuccessStatusCode();using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));return doc.RootElement.Clone();}}
    private static HttpRequestMessage PlexRequest(HttpMethod method,string path,string client,string? token=null)
    {
        var r=new HttpRequestMessage(method,"https://clients.plex.tv/api/v2/"+path);r.Headers.Add("Accept","application/json");r.Headers.Add("X-Plex-Product","Winfuse");r.Headers.Add("X-Plex-Version","0.6.5");r.Headers.Add("X-Plex-Client-Identifier",client);if(token!=null)r.Headers.Add("X-Plex-Token",token);return r;
    }
    public async Task<PlexSignIn> BeginPlexAsync(CancellationToken ct)
    {
        var login=new PlexSignIn();
        try{var r=PlexRequest(HttpMethod.Post,"pins",login.ClientId);r.Content=JsonContent.Create(new{strong=true,jwk=new{kty="OKP",crv="Ed25519",x=PlexSignIn.B64(login.Key.PublicKey.Export(KeyBlobFormat.RawPublicKey)),kid=login.KeyId,alg="EdDSA"}});var j=await Json(r,ct);login.PinId=S(j,"id");login.Code=S(j,"code");if(login.PinId.Length==0||login.Code.Length==0)throw new IOException("Plex 没有返回授权码。");return login;}
        catch{login.Dispose();throw;}
    }
    public async Task<IReadOnlyList<DiscoveredServer>> CompletePlexAsync(PlexSignIn login,CancellationToken ct)
    {
        string token="";
        for(var i=0;i<150;i++)
        {await Task.Delay(2000,ct);var j=await Json(PlexRequest(HttpMethod.Get,$"pins/{login.PinId}?deviceJWT={Uri.EscapeDataString(login.DeviceJwt())}",login.ClientId),ct);token=S(j,"authToken");if(token.Length>0)break;}
        if(token.Length==0)throw new TimeoutException("Plex 授权已过期。");
        return await PlexServersAsync(token,login.ClientId,ct);
    }
    public async Task<IReadOnlyList<DiscoveredServer>> PlexServersAsync(string token,string clientId,CancellationToken ct)
    {
        var j=await Json(PlexRequest(HttpMethod.Get,"resources?includeHttps=1&includeRelay=1&includeIPv6=1",clientId,token),ct);var result=new List<DiscoveredServer>();
        foreach(var server in A(j).Where(x=>S(x,"provides").Split(',').Contains("server")))
        {
            var connections=server.TryGetProperty("connections",out var v)?A(v):[];
            var addresses=connections.OrderBy(x=>B(x,"relay")).ThenByDescending(x=>B(x,"local")).Select(x=>S(x,"uri")).Where(ValidAddress).Distinct().ToArray();
            if(addresses.Length>0)result.Add(new(S(server,"name"),S(server,"clientIdentifier"),addresses,new(Token:S(server,"accessToken"))));
        }
        return result;
    }
    public static bool ValidAddress(string value)=>Uri.TryCreate(value,UriKind.Absolute,out var u)&&u.Scheme is "https" or "http"&&u.UserInfo.Length==0;
    public async Task<IReadOnlyList<DiscoveredServer>> EmbyServersAsync(string user,string password,CancellationToken ct)
    {
        var r=new HttpRequestMessage(HttpMethod.Post,"https://connect.emby.media/service/user/authenticate"){Content=JsonContent.Create(new{nameOrEmail=user,rawpw=password})};r.Headers.Add("X-Application","Winfuse/0.6.5");var auth=await Json(r,ct);
        var uid=S(auth,"ConnectUserId");var token=S(auth,"ConnectAccessToken");if(uid.Length==0||token.Length==0)throw new IOException("Emby Connect 登录未返回有效凭据。");
        r=new(HttpMethod.Get,"https://connect.emby.media/service/servers?userId="+Uri.EscapeDataString(uid));r.Headers.Add("X-Application","Winfuse/0.6.5");r.Headers.Add("X-Connect-UserToken",token);var servers=await Json(r,ct);
        return A(servers).Select(s=>new DiscoveredServer(S(s,"Name"),S(s,"SystemId"),new[]{S(s,"LocalAddress"),S(s,"Url")}.Where(ValidAddress).Distinct().ToArray(),new(ConnectUserId:uid,ConnectAccessKey:S(s,"AccessKey")))).Where(s=>s.Addresses.Count>0).ToArray();
    }
}
