using System.Security.Cryptography;

// Bind a result to the actual native files loaded by this test process.
// A successful managed build can leave an independently copied experiment DLL.
internal static class PlaybackRuntimeIdentity
{
    internal static IReadOnlyDictionary<string,string> Read()
    {
        var result=new Dictionary<string,string>();
        foreach(var name in new[]{"libmpv-2.dll","winfuse-vfg.dll","winfuse-rtx.dll"})
        {
            using var file=File.OpenRead(Path.Combine(AppContext.BaseDirectory,"NativeTools","mpv",name));
            result[name]=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
        }
        return result;
    }
}
