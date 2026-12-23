using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Luma.Core;

namespace Luma.Infrastructure;

// One background decoder at a time, shared by visible posters and backdrops.
// Cache identity includes the file revision; nothing is written beside media.
public sealed class LocalVideoArtworkCache(string directory,Func<MediaItem,double,string,CancellationToken,Task>? decode=null) : IAsyncDisposable
{
    private readonly SemaphoreSlim decoderSlot=new(1,1);
    private readonly CancellationTokenSource stopping=new();
    private readonly ConcurrentDictionary<string,Lazy<Task<string>>> pending=new(StringComparer.Ordinal);
    public static LocalVideoArtworkCache Shared {get;}=new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","video-artwork-v2"));
    public Func<string,CancellationToken,Task<double>>? FrameProcessor {get;set;}
    public Task DrainAsync(CancellationToken ct=default)=>Task.WhenAll(pending.Values.Where(x=>x.IsValueCreated).Select(x=>x.Value)).WaitAsync(ct);
    public async Task<string?> ResolveAsync(MediaItem item,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();stopping.Token.ThrowIfCancellationRequested();
        var identity=await Task.Run(()=>
        {
            if(!Path.IsPathFullyQualified(item.Path)||item.Path.StartsWith(@"\\")||BluRayMedia.RevisionPath(item.Path) is not {} path)return null;
            var file=new FileInfo(path);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{file.FullName.ToUpperInvariant()}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|960-v2")));
        },ct).ConfigureAwait(false);
        if(identity==null)return null;
        var work=pending.GetOrAdd(identity,key=>new(()=>Task.Run(()=>ExtractAsync(key,item)),LazyThreadSafetyMode.ExecutionAndPublication));
        return await work.Value.WaitAsync(ct).ConfigureAwait(false);
    }
    private async Task<string> ExtractAsync(string identity,MediaItem item)
    {
        var file=Path.Combine(directory,identity+".jpg");var temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp.jpg";var candidate=temporary+".candidate.jpg";
        try
        {
            if(File.Exists(file)&&new FileInfo(file).Length>100)return file;
            await decoderSlot.WaitAsync(stopping.Token).ConfigureAwait(false);
            try
            {
                if(File.Exists(file)&&new FileInfo(file).Length>100)return file;
                Directory.CreateDirectory(directory);
                var seconds=item.DurationSeconds is >0?Math.Min(60,item.DurationSeconds.Value*.12):15;
                var processor=FrameProcessor;
                var positions=processor!=null&&item.DurationSeconds is >3?new[]{seconds,item.DurationSeconds.Value*.42,item.DurationSeconds.Value*.68}:new[]{seconds};
                await using var session=decode==null?MpvPlayerController.CreateThumbnailSession(item,width:960):null;
                var best=double.NegativeInfinity;
                foreach(var position in positions)
                {
                    try
                    {
                        if(decode!=null)await decode(item,position,candidate,stopping.Token).ConfigureAwait(false);
                        else await session!.CreateBestAvailableAsync(position,candidate,stopping.Token).ConfigureAwait(false);
                        if(!File.Exists(candidate)||new FileInfo(candidate).Length<=100)throw new IOException("Video artwork frame is empty");
                        var score=processor!=null?await processor(candidate,stopping.Token).ConfigureAwait(false):0;
                        if(score>best){File.Move(candidate,temporary,true);best=score;}
                    }
                    catch(Exception ex) when(ex is IOException or TimeoutException){if(positions.Length==1&&decode!=null&&processor==null)throw;}
                    finally{File.Delete(candidate);}
                }
                if(!File.Exists(temporary))
                {
                    if(decode!=null)await decode(item,0,temporary,stopping.Token).ConfigureAwait(false);
                    else await session!.CreateBestAvailableAsync(0,temporary,stopping.Token).ConfigureAwait(false);
                    if(processor!=null)await processor(temporary,stopping.Token).ConfigureAwait(false);
                }
                stopping.Token.ThrowIfCancellationRequested();
                if(!File.Exists(temporary)||new FileInfo(temporary).Length<=100)throw new IOException("Video artwork frame is empty");
                File.Move(temporary,file,true);return file;
            }
            finally{decoderSlot.Release();}
        }
        finally
        {
            pending.TryRemove(identity,out _);
            try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
            try{File.Delete(candidate);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync();
        try{await Task.WhenAll(pending.Values.Where(x=>x.IsValueCreated).Select(x=>x.Value)).ConfigureAwait(false);}
        catch(OperationCanceledException){}catch(IOException){}catch(TimeoutException){}
    }
}
