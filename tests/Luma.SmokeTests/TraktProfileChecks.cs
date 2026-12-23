using Luma.Infrastructure;

internal static class TraktProfileChecks
{
    public static async Task RunAsync(Action<bool,string> check)
    {
        var refreshed=false;var authenticated=false;var omitAvatar=false;var invalidUser=false;var unsafeAvatar=false;
        using var http=new HttpClient(new ServiceIntegrationChecks.Fixture((request,body)=>
        {
            if(request.RequestUri!.AbsolutePath=="/oauth/token")
            {
                refreshed=body.Contains("refresh-fixture",StringComparison.Ordinal);
                return Task.FromResult(ServiceIntegrationChecks.Json($$"""{"access_token":"new-fixture","refresh_token":"next-fixture","created_at":{{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},"expires_in":86400}"""));
            }
            if(request.RequestUri.AbsolutePath!="/users/settings")throw new Exception("Unexpected avatar endpoint");
            authenticated=request.Headers.Authorization?.Parameter=="new-fixture"&&request.Headers.GetValues("trakt-api-key").Single()=="fixture-app";
            var avatar=unsafeAvatar?"http://avatar.test/user.jpg":"https://avatar.test/user.jpg";
            return Task.FromResult(ServiceIntegrationChecks.Json(invalidUser?"{}":omitAvatar?"""{"user":{"username":"fixture-user","name":"Fixture"}}""":System.Text.Json.JsonSerializer.Serialize(new{user=new{username="fixture-user",name="Fixture",images=new{avatar=new{full=avatar}}}})));
        }));
        var service=new TraktService(http,"fixture-app");
        var result=await service.ProfileAsync(new("expired-fixture","refresh-fixture",DateTimeOffset.UtcNow.AddDays(-1)),default);
        check(refreshed&&authenticated&&result.Token.AccessToken=="new-fixture"&&result.Username=="fixture-user"&&result.Avatar=="https://avatar.test/user.jpg","Trakt account avatar refreshes expired authorization and requests the signed-in user's settings");
        omitAvatar=true;check((await service.ProfileAsync(result.Token,default)).Avatar==null,"Trakt account with no avatar uses the default portrait");
        omitAvatar=false;unsafeAvatar=true;check((await service.ProfileAsync(result.Token,default)).Avatar==null,"Trakt avatar rejects non-HTTPS image URLs");
        invalidUser=true;try{await service.ProfileAsync(result.Token,default);throw new Exception("Missing account profile accepted");}catch(IOException){check(true,"Trakt missing account profile cannot masquerade as a signed-in avatar");}
    }
}
