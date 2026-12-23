using Luma.Infrastructure;
internal static class TraktNetworkCheck
{
    public static async Task RunAsync()
    {
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};
        var login=new TraktPkce();
        try{await new TraktService(http,login.Client,redirectUri:login.Redirect.AbsoluteUri).ExchangeAsync(login,"winfuse-connectivity-check-invalid-code",default);throw new Exception("Unexpected acceptance of invalid test code");}
        catch(IOException ex){Console.WriteLine(ex.Message);if(!ex.Message.Contains("HTTP 400"))throw;}
        Console.WriteLine("PASS .NET HTTPS token endpoint reachable; deliberately invalid code rejected without any account credentials");
    }
}
