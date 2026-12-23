using Luma.Core;
using Luma.Infrastructure;

internal static class LocalVideoArtworkChecks
{
    public static async Task RunAsync(Action<bool,string> check,string root)
    {
        var media=Path.Combine(root,"clip.mp4");await File.WriteAllBytesAsync(media,new byte[300]);
        var item=new MediaItem{Id="local-frame",Title="Local frame",Path=media,DurationSeconds=100};
        var folder=Path.Combine(root,"frames");var decodes=0;double position=0;
        async Task Decode(MediaItem clip,double seconds,string target,CancellationToken ct)
        {Interlocked.Increment(ref decodes);position=seconds;await Task.Delay(80,ct);await File.WriteAllBytesAsync(target,new byte[200],ct);}
        await using(var cache=new LocalVideoArtworkCache(folder,Decode))
        {
            var jobs=Enumerable.Range(0,12).Select(_=>cache.ResolveAsync(item)).ToArray();
            using var cancel=new CancellationTokenSource(10);var cancelled=false;
            try{await cache.ResolveAsync(item,cancel.Token);}catch(OperationCanceledException){cancelled=true;}
            var files=await Task.WhenAll(jobs);
            check(cancelled&&decodes==1&&files.Distinct().Count()==1,"local video artwork coalesces visible requests and isolates waiter cancellation");
            check(position==12,"local video artwork samples beyond the opening frame");
            await cache.ResolveAsync(item);check(decodes==1,"local video artwork reuses the encoded frame without decoding again");
            await File.AppendAllTextAsync(media,"changed");
            var changed=await cache.ResolveAsync(item);check(decodes==2&&changed!=files[0],"local video artwork invalidates when media is replaced");
        }
        await using(var cache=new LocalVideoArtworkCache(folder,Decode))
        {await cache.ResolveAsync(item);check(decodes==2,"local video artwork survives cache recreation");}
        var failures=0;var retryFolder=Path.Combine(root,"frame-retry");
        await using(var cache=new LocalVideoArtworkCache(retryFolder,async(clip,seconds,target,ct)=>
        {await File.WriteAllBytesAsync(target,new byte[200],ct);if(failures++==0)throw new IOException("fixture decode interrupted");}))
        {
            try{await cache.ResolveAsync(item);}catch(IOException){}
            check(!Directory.EnumerateFiles(retryFolder).Any(),"failed local frame extraction removes partial files");
            check(await cache.ResolveAsync(item)!=null&&failures==2,"failed local frame extraction can retry");
            check(await cache.ResolveAsync(item with{Path="https://example.invalid/video.mp4"})==null,"local frame extraction does not open network media while browsing");
        }
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var stopFolder=Path.Combine(root,"frame-stop");
        var stopping=new LocalVideoArtworkCache(stopFolder,async(clip,seconds,target,ct)=>
        {await File.WriteAllBytesAsync(target,new byte[200],ct);started.TrySetResult();await Task.Delay(Timeout.Infinite,ct);});
        var inFlight=stopping.ResolveAsync(item);await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await stopping.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        var aborted=false;try{await inFlight;}catch(OperationCanceledException){aborted=true;}
        check(aborted&&!Directory.EnumerateFiles(stopFolder).Any(),"shutdown cancels local frame decoding and removes unfinished output");
        var rejected=false;try{await stopping.ResolveAsync(item);}catch(OperationCanceledException){rejected=true;}
        check(rejected,"stopped local artwork cache rejects new background work");
        byte[] Pixels(int w,int h,byte value)=>Enumerable.Range(0,w*h).SelectMany(_=>new byte[]{value,value,value,255}).ToArray();
        var matte=Pixels(120,80,0);
        for(var y=10;y<70;y++)for(var x=0;x<120;x++)for(var k=0;k<3;k++)matte[(y*120+x)*4+k]=(byte)(60+x);
        var trimmed=VideoArtworkAnalysis.Analyze(matte,120,80);
        check(trimmed.Top==10&&trimmed.Height==60&&trimmed.Left==0&&trimmed.Width==120,"artwork removes baked top and bottom black mattes");
        var night=VideoArtworkAnalysis.Analyze(Pixels(120,80,0),120,80);
        check(night.Width==120&&night.Height==80,"black artwork is not cropped into an invalid rectangle");
        var blown=VideoArtworkAnalysis.Analyze(Pixels(120,80,255),120,80);
        check(trimmed.Score>blown.Score&&blown.ClippedFraction==1,"artwork selection penalizes clipped highlights");
        var scoredFolder=Path.Combine(root,"frame-scores");var samples=new List<double>();
        await using(var cache=new LocalVideoArtworkCache(scoredFolder,async(clip,seconds,target,ct)=>
        {samples.Add(seconds);await File.WriteAllBytesAsync(target,Enumerable.Repeat((byte)seconds,200).ToArray(),ct);}))
        {
            cache.FrameProcessor=async(path,ct)=>{var data=await File.ReadAllBytesAsync(path,ct);return data[0]==42?1:0;};
            var winner=await cache.ResolveAsync(item);
            check(samples.SequenceEqual(new[]{12d,42,68})&&(await File.ReadAllBytesAsync(winner!))[0]==42,"artwork samples three positions and retains the highest scoring frame");
            check(Directory.EnumerateFiles(scoredFolder).Count()==1,"artwork selection removes discarded candidate frames");
        }
        var unknownSamples=new List<double>();
        await using(var cache=new LocalVideoArtworkCache(Path.Combine(root,"frame-unknown"),async(clip,seconds,target,ct)=>
        {unknownSamples.Add(seconds);if(seconds!=0)throw new IOException("fixture damaged position");await File.WriteAllBytesAsync(target,new byte[200],ct);}))
        {
            cache.FrameProcessor=(_,_)=>Task.FromResult(1d);
            check(await cache.ResolveAsync(item with{DurationSeconds=null})!=null&&unknownSamples.SequenceEqual(new[]{15d,0}),"unknown-duration artwork falls back to the opening frame after a failed sample");
        }
    }
}
