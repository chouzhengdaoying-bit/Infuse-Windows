using Luma.App;
using System.Runtime.CompilerServices;

internal static class ArtworkIdentityChecks
{
    public static void Run(Action<bool,string> check)
    {
        var identities=new WeakIdentityCache<(string,int),object>();
        var pageOwned=new object();
        identities.Remember(("poster",360),pageOwned);
        GC.Collect();GC.WaitForPendingFinalizers();
        check(identities.TryGetValue(("poster",360),out var reused)&&ReferenceEquals(reused,pageOwned),
            "decoded artwork held by an existing page preserves its identity after strong-cache eviction");
        check(!identities.TryGetValue(("poster",2048),out _),"artwork identities keep distinct decode widths");
        var released=RememberReleased(identities);
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        identities.Prune();
        check(!released.TryGetTarget(out _)&&!identities.TryGetValue(("released",212),out _)&&identities.Count==1,
            "artwork identity fallback does not retain decoded pixels after the owning page is released");
        GC.KeepAlive(pageOwned);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<object> RememberReleased(WeakIdentityCache<(string,int),object> identities)
    {
        var value=new object();identities.Remember(("released",212),value);return new(value);
    }
}
