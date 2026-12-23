using System.Diagnostics;
using System.Text.Json;
using Luma.Core;
using Luma.Infrastructure;

internal static class PreviewBenchmark
{
    public static async Task RunAsync(string mediaPath,string reportPath,bool fast=false,bool warm=false,bool bestAvailable=false)
    {
        var item=new MediaItem{Id="preview-benchmark",Title="preview-benchmark",Path=Path.GetFullPath(mediaPath)};
        var probePath=Path.Combine(AppContext.BaseDirectory,"NativeTools","MediaInfo","MediaInfo.exe");
        if(File.Exists(probePath))item=item with{Technical=await new MediaInfoProbe(probePath).ProbeAsync(item.Path,default)};
        var directory=Path.Combine(Path.GetTempPath(),"Winfuse-preview-benchmark-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var samples=new List<object>();using var process=Process.GetCurrentProcess();
        long peakPrivate=0;using var monitorCancellation=new CancellationTokenSource();
        var monitor=Task.Run(async()=>{using var probe=Process.GetCurrentProcess();try{while(!monitorCancellation.IsCancellationRequested){probe.Refresh();peakPrivate=Math.Max(peakPrivate,probe.PrivateMemorySize64);await Task.Delay(5,monitorCancellation.Token);}}catch(OperationCanceledException){}});
        try
        {
            await using var session=MpvPlayerController.CreateThumbnailSession(item);
            var prepare=Stopwatch.StartNew();if(warm)await session.PrepareAsync(30);prepare.Stop();
            foreach(var seconds in new[]{30,120,300,600,900,1200,120})
            {
                var path=Path.Combine(directory,seconds+".jpg");
                process.Refresh();var cpu=process.TotalProcessorTime;var timer=Stopwatch.StartNew();
                double? actual=null;
                if(bestAvailable)actual=await session.CreateBestAvailableAsync(seconds,path);else if(fast)actual=await session.CreateFastAsync(seconds,path);else await session.CreateAsync(seconds,path);
                timer.Stop();process.Refresh();
                var cpuMilliseconds=(process.TotalProcessorTime-cpu).TotalMilliseconds;
                var sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path)));
                samples.Add(new{seconds,actual,wallMilliseconds=timer.Elapsed.TotalMilliseconds,cpuMilliseconds,privateMegabytes=process.PrivateMemorySize64/1048576.0,workingSetMegabytes=process.WorkingSet64/1048576.0,bytes=new FileInfo(path).Length,sha256});
            }
            var copied=Path.Combine(directory,"same-frame.jpg");var sameFrame=Stopwatch.StartNew();var actualTime=await session.CreateFastAsync(120,Path.Combine(directory,"120.jpg"));sameFrame.Restart();var decodedBefore=session.DecodedFrames;
            await session.CreateAsync(actualTime,copied);sameFrame.Stop();
            if(session.DecodedFrames!=decodedBefore||!(await File.ReadAllBytesAsync(copied)).SequenceEqual(await File.ReadAllBytesAsync(Path.Combine(directory,"120.jpg"))))throw new Exception("Same-frame reuse was not exact");
            var creations=session.DecoderCreations;var decoded=session.DecodedFrames;if(creations!=1)throw new Exception("Preview decoder was not reused");await session.DisposeAsync();await Task.Delay(150);process.Refresh();
            monitorCancellation.Cancel();await monitor;
            var report=JsonSerializer.Serialize(new{warm,bestAvailable,prepareMilliseconds=warm?prepare.Elapsed.TotalMilliseconds:0,samples,decoderCreations=creations,decodedFrames=decoded,sameFrameReuseMilliseconds=sameFrame.Elapsed.TotalMilliseconds,peakPrivateMegabytes=peakPrivate/1048576.0,closedPrivateMegabytes=process.PrivateMemorySize64/1048576.0},new JsonSerializerOptions{WriteIndented=true});
            await File.WriteAllTextAsync(reportPath,report);Console.WriteLine(report);
        }
        finally{monitorCancellation.Cancel();await monitor;Directory.Delete(directory,true);}
    }
}
