using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Luma.Core;

namespace Luma.Infrastructure;

// Persistent encoded images are shared by metadata warming and foreground UI.
// Keep network/file work off the UI thread; decoded WinUI images remain there.
public sealed class ArtworkFileCache(HttpClient http,string directory)
{
    private const long MaxFile=20*1024*1024;
    private sealed class Download
    {
        private readonly Lazy<Task<string>> operation;
        private readonly TaskCompletionSource promoted=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Download(ArtworkFileCache owner,Uri uri)=>operation=new(()=>System.Threading.Tasks.Task.Run(()=>owner.DownloadAsync(uri,this)),LazyThreadSafetyMode.ExecutionAndPublication);
        public Task<string> Task=>operation.Value;
        public Task Priority=>promoted.Task;
        public void Promote()=>promoted.TrySetResult();
    }
    private readonly ConcurrentDictionary<string,Download> pending=new(StringComparer.Ordinal);
    private readonly SemaphoreSlim foreground=new(2),background=new(2);
    public static ArtworkFileCache Shared {get;}=new(new HttpClient{Timeout=TimeSpan.FromSeconds(15)},
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","artwork"));
    public event Action<string>? Activity;
    public Task DrainAsync(CancellationToken ct=default)=>Task.WhenAll(pending.Values.Select(x=>x.Task)).WaitAsync(ct);
    public string CachedPath(Uri uri)=>Path.Combine(directory,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)))+".image");
    public async Task<string> ResolveAsync(string path,bool priority=true,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(!Uri.TryCreate(path,UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https"))
            return uri?.IsFile==true?uri.LocalPath:path;
        var key=uri.AbsoluteUri;
        var work=pending.GetOrAdd(key,_=>new(this,uri));
        if(priority)work.Promote();
        try{return await work.Task.WaitAsync(ct).ConfigureAwait(false);}
        finally
        {
            // A canceled caller must not cancel a foreground consumer sharing
            // the same download or allow a duplicate request while it runs.
            if(work.Task.IsCompleted)pending.TryRemove(new KeyValuePair<string,Download>(key,work));
            else _=work.Task.ContinueWith(_=>pending.TryRemove(new KeyValuePair<string,Download>(key,work)),TaskScheduler.Default);
        }
    }
    public async Task WarmAsync(MediaItem item,CancellationToken ct=default)
    {
        var paths=new[]{item.Poster,item.Backdrop,item.Logo,item.Still}.Concat(item.Cast.Select(x=>x.Portrait))
            .Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();
        await Parallel.ForEachAsync(paths,new ParallelOptions{MaxDegreeOfParallelism=2,CancellationToken=ct},async(path,token)=>
        {
            try{await ResolveAsync(path!,false,token).ConfigureAwait(false);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException)
            {token.ThrowIfCancellationRequested();Activity?.Invoke("artwork-unavailable");}
        }).ConfigureAwait(false);
    }
    private async Task<SemaphoreSlim> AcquireSlotAsync(Download work)
    {
        if(!work.Priority.IsCompleted)
        {
            using var queued=new CancellationTokenSource();
            var waiting=background.WaitAsync(queued.Token);
            if(await Task.WhenAny(waiting,work.Priority).ConfigureAwait(false)==waiting)
            {await waiting.ConfigureAwait(false);return background;}
            // A visible image must not remain behind unrelated warmups. Keep
            // the same shared request, and release exactly the slot acquired
            // even when promotion races with a background slot becoming free.
            queued.Cancel();
            try{await waiting.ConfigureAwait(false);return background;}
            catch(OperationCanceledException) when(queued.IsCancellationRequested){}
        }
        await foreground.WaitAsync().ConfigureAwait(false);return foreground;
    }
    private async Task<string> DownloadAsync(Uri uri,Download work)
    {
        var file=CachedPath(uri);
        bool Ready()=>File.Exists(file)&&new FileInfo(file).Length is >0 and <=MaxFile;
        if(Ready()){Activity?.Invoke("artwork-disk-hit");return file;}
        var slots=await AcquireSlotAsync(work).ConfigureAwait(false);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));var ct=timeout.Token;
        var temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            if(Ready()){Activity?.Invoke("artwork-disk-hit");return file;}
            Directory.CreateDirectory(directory);
            using var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength>MaxFile)throw new IOException("Artwork exceeds cache limit");
            await using(var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                var buffer=new byte[65536];long total=0;int count;
                while((count=await input.ReadAsync(buffer,ct).ConfigureAwait(false))>0)
                {total+=count;if(total>MaxFile)throw new IOException("Artwork exceeds cache limit");await output.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);}
                if(total==0)throw new IOException("Artwork is empty");
            }
            File.Move(temporary,file,true);Activity?.Invoke("artwork-downloaded");return file;
        }
        finally{slots.Release();try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
