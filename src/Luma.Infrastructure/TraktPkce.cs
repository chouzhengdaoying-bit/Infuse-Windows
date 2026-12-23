using System.Security.Cryptography;
using System.Text;

namespace Luma.Infrastructure;

public sealed class TraktPkce
{
    // Public application identifier; this is not a secret or an account token.
    public const string ClientId = "YOUR_TRAKT_CLIENT_ID";
    public const string RedirectUri = "https://example.invalid/trakt/callback/";
    public string Verifier { get; } = Base64Url(RandomNumberGenerator.GetBytes(64));
    public string State { get; } = Base64Url(RandomNumberGenerator.GetBytes(32));
    public string Client { get; }
    public Uri Redirect { get; }
    private bool completed;

    public TraktPkce(string clientId = ClientId, string redirectUri = RedirectUri)
    {
        Client = clientId;
        Redirect = new Uri(redirectUri, UriKind.Absolute);
        if (string.IsNullOrWhiteSpace(clientId) || Redirect.Scheme != "https" || Redirect.UserInfo.Length != 0 || Redirect.Query.Length != 0 || Redirect.Fragment.Length != 0)
            throw new ArgumentException("Trakt 回调必须为 HTTPS 地址。");
    }

    public Uri AuthorizationUri => new("https://auth.trakt.tv/oauth/authorize?" + string.Join("&", new Dictionary<string, string>
    {
        ["response_type"] = "code", ["client_id"] = Client, ["redirect_uri"] = Redirect.AbsoluteUri,
        ["state"] = State, ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier))),
        ["code_challenge_method"] = "S256"
    }.Select(x => Uri.EscapeDataString(x.Key) + "=" + Uri.EscapeDataString(x.Value))));

    public bool IsCallback(Uri uri) => uri.Scheme == Redirect.Scheme && uri.Host == Redirect.Host && uri.Port == Redirect.Port &&
        uri.UserInfo.Length == 0 && string.Equals(uri.AbsolutePath, Redirect.AbsolutePath, StringComparison.Ordinal);

    public string Complete(Uri uri)
    {
        if (completed) throw new InvalidOperationException("这次 Trakt 授权已经结束，请重新连接。");
        if (!IsCallback(uri) || uri.Fragment.Length != 0) throw new IOException("Trakt 回调地址不匹配。");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0].Replace('+', ' '));
            var value = parts.Length == 2 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : "";
            if (!fields.TryAdd(key, value)) throw new IOException("Trakt 返回了重复的授权参数。");
        }
        if (!fields.TryGetValue("state", out var state) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(State), Encoding.UTF8.GetBytes(state)))
            throw new IOException("Trakt 登录校验失败，请重新连接。");
        completed = true;
        if (fields.ContainsKey("error")) throw new OperationCanceledException("Trakt 授权未完成。");
        if (!fields.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code) || code.Length > 4096)
            throw new IOException("Trakt 没有返回有效的授权结果。");
        return code;
    }

    private static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
