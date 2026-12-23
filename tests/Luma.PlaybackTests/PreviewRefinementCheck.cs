using System.Diagnostics;
using System.Text.Json;
using Luma.Core;
using Luma.Infrastructure;

internal static class PreviewRefinementCheck
{
    internal static async Task RunAsync(string mediaPath,string report)
    {
        var item=new MediaItem{Id="preview-refinement",Title="Preview refinement",Path=Path.GetFullPath(mediaPath)};
        var probe=Path.Combine(AppContext.BaseDirectory,"NativeTools","MediaInfo","MediaInfo.exe");
        item=item with{Technical=await new MediaInfoProbe(probe).ProbeAsync(item.Path,default)};
        var directory=Path.Combine(Path.GetTempPath(),"Winfuse-preview-refinement-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);var samples=new List<object>();
        try
        {
            await using var session=MpvPlayerController.CreateThumbnailSession(item);
            var image=Path.Combine(directory,"fast.jpg");var refined=Path.Combine(directory,"refined.jpg");
            foreach(var target in new[]{30d,120d,300d,600d})
            {
                // Select a real keyframe, then request a point just after it.
                // This reproduces a fast preview already within the existing
                // exact-seek tolerance, without assuming container timestamps.
                var keyframe=await session.CreateFastAsync(target,image);
                var requested=keyframe+.01;
                var actual=await session.CreateFastAsync(requested,image);
                var before=session.DecodedFrames;var bytes=await File.ReadAllBytesAsync(image);
                var timer=Stopwatch.StartNew();var result=await session.CreateBestAvailableAsync(requested,refined);timer.Stop();
                var near=Math.Abs(actual-requested)<=.15;
                var reused=session.DecodedFrames==before;
                if(reused&&!(await File.ReadAllBytesAsync(refined)).SequenceEqual(bytes))throw new Exception("Reused preview pixels changed");
                if(near&&Math.Abs(result-requested)>.15)throw new Exception("Refinement lost an already accurate frame");
                samples.Add(new{requested,actual,result,near,reused,refinementMilliseconds=timer.Elapsed.TotalMilliseconds});
            }
            // A fast request may drain the decoder after one random-access
            // packet. An exact request in that same session must still decode
            // inter frames, with the same pixels as an independent full seek.
            await using(var control=MpvPlayerController.CreateThumbnailSession(item))
            {
                var baseline=Path.Combine(directory,"control.jpg");
                foreach(var requested in new[]{91.32,313.77,45.45,155.8})
                {
                    var fast=await session.CreateFastAsync(requested,image);
                    var actual=await session.CreateBestAvailableAsync(requested,refined);
                    if(Math.Abs(fast-requested)<=.15)continue;
                    var expected=await control.CreateBestAvailableAsync(requested,baseline);
                    var matches=Math.Abs(actual-expected)<.0005&&
                        (await File.ReadAllBytesAsync(refined)).SequenceEqual(await File.ReadAllBytesAsync(baseline));
                    samples.Add(new{requested,fast,actual,expected,matches});
                    if(!matches)throw new Exception("Keyframe and exact mode transition changed preview time or pixels");
                }
            }
            // Cancellation while decode is in flight must not poison the
            // next request or discard the warmed decoder.
            await session.CreateFastAsync(120,refined);
            var reference=await File.ReadAllBytesAsync(refined);
            var cancellations=0;
            foreach(var delay in new[]{1,20,100})
            foreach(var target in new[]{900d,1200d,600d,300d})
            {
                using var canceled=new CancellationTokenSource();
                var stale=session.CreateFastAsync(target,image,canceled.Token);
                await Task.Delay(delay);canceled.Cancel();
                try{await stale;}catch(OperationCanceledException){cancellations++;}
                var actual=await session.CreateFastAsync(120,refined);
                var pixelsMatchReference=(await File.ReadAllBytesAsync(refined)).SequenceEqual(reference);
                samples.Add(new{canceledTarget=target,delay,nextRequested=120,actual,pixelsMatchReference});
                if(Math.Abs(actual-120)>10)throw new Exception($"Canceled decode supplied a stale frame: canceled={target}, requested=120, actual={actual}");
                if(!pixelsMatchReference)throw new Exception("Canceled preview pixels differ from the independently completed target frame");
            }
            await using(var cold=MpvPlayerController.CreateThumbnailSession(item))
            {
                using var canceled=new CancellationTokenSource();
                var first=cold.CreateFastAsync(900,image,canceled.Token);await Task.Delay(20);canceled.Cancel();
                try{await first;}catch(OperationCanceledException){}
                var actual=await cold.CreateFastAsync(120,refined);
                if(Math.Abs(actual-120)>10||!(await File.ReadAllBytesAsync(refined)).SequenceEqual(reference))throw new Exception("Canceled first load supplied an old frame");
                if(cold.DecoderCreations!=1)throw new Exception("Canceled first load recreated the native session");
            }
            if(session.DecoderCreations!=1)throw new Exception("Cancellation recreated the decoder");
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=true,samples,cancellations,session.DecoderCreations,session.DecodedFrames,session.KeyframeSeeks},new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine("PASS actual preview refinement, pixels and in-flight cancellation");
        }
        catch(Exception ex)
        {
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,samples,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));
            throw;
        }
        finally{Directory.Delete(directory,true);}
    }
}
