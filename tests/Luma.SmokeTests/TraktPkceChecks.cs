using Luma.Infrastructure;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class TraktPkceChecks
{
    public static async Task RunAsync(Action<bool,string> check)
    {
        const string redirect="https://owned.example/trakt/callback/";
        var session=new TraktPkce("fixture-client",redirect);
        var query=ServiceIntegrationChecks.Query(session.AuthorizationUri.Query);
        var hash=Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(session.Verifier))).TrimEnd('=').Replace('+','-').Replace('/','_');
        check(session.AuthorizationUri.Host=="auth.trakt.tv"&&query["code_challenge_method"]=="S256"&&query["code_challenge"]==hash&&!query.ContainsKey("client_secret")&&query["redirect_uri"]==redirect,"Trakt PKCE uses S256 and the exact HTTPS callback without a secret");
        var second=new TraktPkce("fixture-client",redirect);
        check(session.Verifier.Length is >=43 and <=128&&session.Verifier!=second.Verifier&&session.State!=second.State,"Trakt login creates independent cryptographic verifier and state");
        foreach(var bad in new[]{"http://owned.example/trakt/callback/","https://owned.example.evil/trakt/callback/","https://owned.example/trakt/callback/extra","https://user@owned.example/trakt/callback/"})
            check(!session.IsCallback(new Uri(bad)),"Trakt callback rejects foreign origin, insecure scheme or wrong path");
        foreach(var queryBad in new[]{"code=x&state=wrong","code=x&state="+session.State+"&state="+session.State,"code=x&code=y&state="+session.State,"state="+session.State})
        {
            var test=new TraktPkce("fixture-client",redirect);
            var value=queryBad.Replace(session.State,test.State);
            try{test.Complete(new Uri(redirect+"?"+value));throw new Exception("Invalid callback accepted");}
            catch(IOException){check(true,"Trakt rejects invalid state, duplicate parameters or missing code");}
        }
        try{second.Complete(new Uri(redirect+"?error=access_denied&state="+second.State));throw new Exception("Denied login accepted");}
        catch(OperationCanceledException){check(true,"Trakt denied authorization does not create a connection");}
        var code=session.Complete(new Uri(redirect+"?code=fixture-code&state="+session.State));
        check(code=="fixture-code","Trakt accepts a valid matching callback");
        try{session.Complete(new Uri(redirect+"?code=fixture-code&state="+session.State));throw new Exception("Callback replay accepted");}
        catch(InvalidOperationException){check(true,"Trakt authorization callback is single use");}
        int exchanges=0,refreshes=0;
        using var http=new HttpClient(new ServiceIntegrationChecks.Fixture((r,body)=>
        {
            if(r.RequestUri!.Host!="auth.trakt.tv"||r.RequestUri.AbsolutePath!="/oauth/token")throw new Exception("Wrong auth endpoint");
            using var doc=JsonDocument.Parse(body);var j=doc.RootElement;
            if(j.TryGetProperty("client_secret",out _)||j.GetProperty("redirect_uri").GetString()!=redirect||j.GetProperty("client_id").GetString()!="fixture-client")throw new Exception("Unexpected credential or redirect");
            if(j.GetProperty("grant_type").GetString()=="authorization_code")
            {
                if(j.GetProperty("code_verifier").GetString()!=session.Verifier||j.GetProperty("code").GetString()!=code)throw new Exception("Wrong verifier");exchanges++;
            }
            else
            {
                if(j.GetProperty("refresh_token").GetString()!="fixture-refresh")throw new Exception("Refresh token not rotated correctly");refreshes++;
            }
            return Task.FromResult(ServiceIntegrationChecks.Json("{\"access_token\":\"fixture-access\",\"refresh_token\":\""+(refreshes>0?"rotated-refresh":"fixture-refresh")+"\",\"created_at\":"+DateTimeOffset.UtcNow.ToUnixTimeSeconds()+",\"expires_in\":3600}"));
        }));
        var service=new TraktService(http,"fixture-client",redirectUri:redirect);
        var token=await service.ExchangeAsync(session,code,default);
        check(exchanges==1&&token.ClientId=="fixture-client"&&token.RedirectUri==redirect,"Trakt PKCE exchanges a code and associates the resulting token with its app");
        token=await service.RefreshAsync(token with{ExpiresAt=DateTimeOffset.UtcNow.AddSeconds(-1)},default);
        check(refreshes==1&&token.RefreshToken=="rotated-refresh"&&token.RedirectUri==redirect,"Trakt PKCE refresh omits secret and saves the rotated refresh token");
        var old=JsonSerializer.Deserialize<TraktToken>("{\"AccessToken\":\"old\",\"RefreshToken\":\"old-refresh\",\"ExpiresAt\":\"2026-10-01T00:00:00Z\"}");
        check(old?.ClientId==null&&old?.RedirectUri==null,"existing Trakt tokens remain readable after PKCE upgrade");
    }
}
