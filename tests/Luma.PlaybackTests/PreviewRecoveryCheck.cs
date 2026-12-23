using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class PreviewRecoveryCheck
{
    public static async Task RunAsync(string path,string report)
    {
        using var window=new NativeVideoHost(0);window.Resize(0,0,640,360);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var item=new MediaItem{Id="preview-recovery",Title="Preview recovery",Path=Path.GetFullPath(path)};
        await player.OpenAsync(item,new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120));
        var before=player.Snapshot.Position;
        await using var preview=MpvPlayerController.CreateThumbnailSession(item);
        var image=Path.Combine(Path.GetTempPath(),"Winfuse-recovery-"+Guid.NewGuid()+".jpg");
        try
        {
            var timer=Stopwatch.StartNew();var actual=await preview.CreateBestAvailableAsync(30,image).WaitAsync(TimeSpan.FromSeconds(5));
            if(actual<29.85||actual>35)throw new Exception("The available frame is unrelated to the requested time");
            var firstMs=timer.Elapsed.TotalMilliseconds;var decoded=preview.DecodedFrames;
            var cached=await preview.CreateBestAvailableAsync(30,image);
            if(cached!=actual||preview.DecodedFrames!=decoded)throw new Exception("Unavailable-frame fallback was decoded again");
            timer.Restart();await preview.CreateAsync(120,image).WaitAsync(TimeSpan.FromSeconds(5));
            if(new FileInfo(image).Length<1000||Math.Abs((player.Snapshot.Position-before).TotalSeconds)>.15||player.Snapshot.State!=PlaybackState.Paused)throw new Exception("Preview failure affected playback or prevented decoder recovery");
            var recoveryMs=timer.Elapsed.TotalMilliseconds;
            await player.PlayAsync();await Task.Delay(500);
            if(player.Snapshot.Position<=before)throw new Exception("Main playback stalled after preview failure");
            if(preview.DecoderCreations!=1)throw new Exception("Unavailable-frame fallback recreated the decoder");
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.11",requested=30,actual,firstMs,recoveryMs,decoderCreations=preview.DecoderCreations,cachedReuse=true,mainPlaybackUnaffected=true},new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine($"PASS available-frame preview ({firstMs:F0} ms; timestamp {actual:F3}), cached reuse, exact recovery ({recoveryMs:F0} ms), main playback unaffected");
        }
        finally{File.Delete(image);}
    }
}
