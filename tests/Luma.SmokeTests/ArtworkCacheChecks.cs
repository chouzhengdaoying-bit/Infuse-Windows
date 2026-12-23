using Luma.Core;
using Luma.Infrastructure;
using System.Net;

internal static class ArtworkCacheChecks
{
    public static async Task RunAsync(Action<bool,string> check,string root)
    {
        var handler=new Handler();using var http=new HttpClient(handler);
        var directory=Path.Combine(root,"artwork");var cache=new ArtworkFileCache(http,directory);
        const string url="https://artwork.invalid/portrait";
        using var cancel=new CancellationTokenSource();
        var canceled=cache.ResolveAsync(url,false,cancel.Token);
        var foreground=cache.ResolveAsync(url);cancel.Cancel();
        try{await canceled;throw new Exception("Cancellation ignored");}catch(OperationCanceledException){}
        handler.Release.TrySetResult();var file=await foreground;
        check(handler.Count==1&&File.Exists(file)&&File.ReadAllBytes(file).SequenceEqual(new byte[]{1,2,3,4}),"artwork warming and foreground share one atomic download; canceling one caller preserves the other");
        var restarted=new ArtworkFileCache(http,directory);
        var item=new MediaItem{Id="art",Title="Art",Path="file",Poster=url,Backdrop=url,Cast=[new("Actor","Role",url)]};
        await restarted.WarmAsync(item);check(handler.Count==1,"artwork files survive process-cache restart and metadata warming does not redownload them");
        var empty="https://artwork.invalid/empty";
        try{await cache.ResolveAsync(empty);throw new Exception("Empty image cached");}catch(IOException){}
        check(!File.Exists(cache.CachedPath(new(empty)))&&!Directory.EnumerateFiles(directory,"*.tmp").Any(),"empty artwork never commits a bad file and temporary writes are removed");
        handler.Empty=false;await cache.ResolveAsync(empty);
        check(handler.Count==3,"failed artwork requests can retry instead of retaining a failed shared task");
        await CheckPromotionAsync(check,root);
    }
    private static async Task CheckPromotionAsync(Action<bool,string> check,string root)
    {
        var handler=new QueuedHandler();using var http=new HttpClient(handler);
        var cache=new ArtworkFileCache(http,Path.Combine(root,"artwork-priority"));
        var first=cache.ResolveAsync("https://artwork.invalid/hold/one",false);
        var second=cache.ResolveAsync("https://artwork.invalid/hold/two",false);
        try
        {
            await handler.BothStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            using var canceled=new CancellationTokenSource();
            var warming=cache.ResolveAsync("https://artwork.invalid/visible",false,canceled.Token);
            var visible=cache.ResolveAsync("https://artwork.invalid/visible");canceled.Cancel();
            try{await warming;throw new Exception("Queued artwork cancellation ignored");}catch(OperationCanceledException){}
            var result=await visible.WaitAsync(TimeSpan.FromSeconds(3));
            check(File.Exists(result)&&handler.VisibleCount==1&&!first.IsCompleted&&!second.IsCompleted,
                "visible artwork overtakes saturated background warmups without duplicate downloads; canceled warmup does not cancel promotion");
            // Drain more work than the foreground pool size. A promotion racing
            // slot acquisition must not leak a permit or stall later images.
            var burst=Enumerable.Range(0,12).Select(i=>cache.ResolveAsync($"https://artwork.invalid/next/{i}"));
            await Task.WhenAll(burst).WaitAsync(TimeSpan.FromSeconds(3));
            check(handler.NextCount==12,"artwork foreground slots remain usable after promotion and cancellation");
        }
        finally{handler.Release.TrySetResult();await Task.WhenAll(first,second);}
    }
    private sealed class QueuedHandler:HttpMessageHandler
    {
        private int holds;public int VisibleCount,NextCount;
        public readonly TaskCompletionSource BothStarted=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var path=request.RequestUri!.AbsolutePath;
            if(path.StartsWith("/hold/",StringComparison.Ordinal))
            {if(Interlocked.Increment(ref holds)==2)BothStarted.TrySetResult();await Release.Task.WaitAsync(ct);}
            else if(path=="/visible")Interlocked.Increment(ref VisibleCount);
            else Interlocked.Increment(ref NextCount);
            return new(HttpStatusCode.OK){Content=new ByteArrayContent([1,2,3,4])};
        }
    }
    private sealed class Handler:HttpMessageHandler
    {
        public int Count;public bool Empty=true;
        public readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Interlocked.Increment(ref Count);await Release.Task.WaitAsync(ct);
            return new(HttpStatusCode.OK){Content=new ByteArrayContent(request.RequestUri!.AbsolutePath=="/empty"&&Empty?[]:[1,2,3,4])};
        }
    }
}
