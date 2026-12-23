using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
namespace Luma.Infrastructure;
public sealed class CloudOAuth(HttpClient http)
{
    public const string RedirectUri="http://127.0.0.1:53682/callback";
    public async Task<SourceCredentials> AuthorizeAsync(string provider,SourceCredentials credentials,Func<Uri,Task> open,CancellationToken ct)
    {
        if(credentials.ClientId.Length==0)throw new ArgumentException("请先配置这个网盘的 Client ID。");
        var spec=CloudMediaSources.OAuth(provider);var state=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var verifier=Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).TrimEnd('=').Replace('+','-').Replace('/','_');
        var challenge=Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+','-').Replace('/','_');
        var fields=new Dictionary<string,string>{["client_id"]=credentials.ClientId,["redirect_uri"]=RedirectUri,["response_type"]="code",["state"]=state};
        if(spec.Scope.Length>0)fields["scope"]=spec.Scope;if(spec.Pkce){fields["code_challenge"]=challenge;fields["code_challenge_method"]="S256";}
        if(provider=="Google Drive"){fields["access_type"]="offline";fields["prompt"]="consent";}if(provider=="Dropbox")fields["token_access_type"]="offline";
        var listener=new TcpListener(IPAddress.Loopback,53682);listener.Start();
        try
        {
            await open(new(spec.Auth+"?"+string.Join('&',fields.Select(x=>Uri.EscapeDataString(x.Key)+"="+Uri.EscapeDataString(x.Value)))));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(5));
            string code="";
            while(code.Length==0)
            {
                using var client=await listener.AcceptTcpClientAsync(timeout.Token);using var stream=client.GetStream();using var read=new StreamReader(stream,Encoding.ASCII,false,1024,true);
                string? line;try{line=await read.ReadLineAsync(timeout.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5),timeout.Token);}catch(TimeoutException){continue;}if(line==null||line.Length>16384)continue;
                var path=line.Split(' ').ElementAtOrDefault(1)??"";
                var valid=Uri.TryCreate("http://127.0.0.1"+path,UriKind.Absolute,out var uri)&&uri.AbsolutePath=="/callback";
                var query=new Dictionary<string,string>();
                if(valid)foreach(var part in uri!.Query.TrimStart('?').Split('&')){var pair=part.Split('=',2);if(pair.Length==2&&!query.TryAdd(WebUtility.UrlDecode(pair[0]),WebUtility.UrlDecode(pair[1])))valid=false;}
                valid=valid&&query.GetValueOrDefault("state")==state;
                code=valid?query.GetValueOrDefault("code")??"":"";
                if(valid&&provider=="pCloud"&&query.GetValueOrDefault("hostname") is {Length:>0} host){if(host is not("api.pcloud.com" or "eapi.pcloud.com"))throw new IOException("pCloud 授权返回了未知的区域。");credentials=credentials with{ApiHost=host};}
                var body=Encoding.UTF8.GetBytes(code.Length>0?"授权已收到，可以关闭此页面并返回 Winfuse。":"授权回调无效，请返回 Winfuse 重试。");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(code.Length>0?"200 OK":"400 Bad Request")}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"),timeout.Token);await stream.WriteAsync(body,timeout.Token);
                if(valid&&query.ContainsKey("error"))throw new IOException("网盘授权被取消或拒绝。");
            }
            fields=new(){["client_id"]=credentials.ClientId,["grant_type"]="authorization_code",["code"]=code,["redirect_uri"]=RedirectUri};if(credentials.ClientSecret.Length>0)fields["client_secret"]=credentials.ClientSecret;if(spec.Pkce)fields["code_verifier"]=verifier;
            return await new CloudMediaSources(http).ExchangeAsync(provider,credentials,fields,ct);
        }
        finally{listener.Stop();}
    }
}
