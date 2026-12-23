using System.Diagnostics;
using System.Text.Json;
using Luma.App;
using Luma.Core;
using Luma.Infrastructure;

internal static class BackgroundFrameBenchmark
{
    public static async Task RunAsync(string path,string report)
    {
        using var host=new NativeVideoHost(0);host.Resize(0,0,1280,720);host.Show(false);
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        await player.OpenAsync(new(){Id="background",Title="Background",Path=Path.GetFullPath(path)},new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120,OutputWidth:1280,OutputHeight:720));
        await Task.Delay(300);var jpeg=Path.Combine(Path.GetTempPath(),"Winfuse-background-"+Guid.NewGuid().ToString("N")+".jpg");
        var samples=new List<object>();var shared=player.CaptureFrame(480);
        try
        {
            // Same paused frame and output. JPEG includes the old capture/encode/file-write; UI decode excluded.
            for(int i=0;i<12;i++)
            {
                var watch=Stopwatch.StartNew();await player.ScreenshotAsync(jpeg);var oldMs=watch.Elapsed.TotalMilliseconds;
                watch.Restart();var direct=player.CaptureFrame(24);var directMs=watch.Elapsed.TotalMilliseconds;
                watch.Restart();var reused=shared.Resize(24);var reusedMs=watch.Elapsed.TotalMilliseconds;
                if(direct.Width>24||direct.Height>24||direct.Bgra.Length!=direct.Width*direct.Height*4||direct.Bgra.All(x=>x==0)||reused.Bgra.Length!=reused.Width*reused.Height*4||reused.SourceWidth!=shared.SourceWidth)throw new Exception("Background frame invalid");
                samples.Add(new{jpegMilliseconds=oldMs,directRawMilliseconds=directMs,reusedRawMilliseconds=reusedMs,jpegBytes=new FileInfo(jpeg).Length,rawBytes=direct.Bgra.Length});
            }
            var json=JsonSerializer.Serialize(new{adapter=player.GpuAdapter,output="1280x720",samples},new JsonSerializerOptions{WriteIndented=true});await File.WriteAllTextAsync(report,json);Console.WriteLine(json);
        }
        finally{File.Delete(jpeg);}
    }
}
