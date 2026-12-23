using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class EofCloseCheck
{
    public static async Task RunAsync(string path,string report)
    {
        var results=new List<object>();
        using var window=new PlaybackTestWindow.MessageWindow();
        var output=WindowsDisplayAdapter.FindAll().First(x=>x.Vendor==0x10de);window.MoveToGpu(output.Name);
        foreach(var eof in new[]{false,true})
        {
            await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
            await player.OpenAsync(new(){Id="eof-close",Title="EOF close",Path=Path.GetFullPath(path)},
                new(RenderBackend.D3D11,GpuAdapter:output.Name,Volume:0,StartSeconds:87,NvidiaSdk:true,NvidiaVfg:true,FrameMultiplier:2,VfgQuality:"high",
                    OutputWidth:3840,OutputHeight:2160,HdrOutput:"pq",DisplayHdrEnabled:true,
                    SuperResolutionMode:VideoEnhancementMode.Automatic,RtxHdrMode:VideoEnhancementMode.Automatic));
            await player.PlayAsync();
            if(eof)
            {
                var wait=Stopwatch.StartNew();while(player.Snapshot.State!=PlaybackState.Ended&&wait.Elapsed.TotalSeconds<15)await Task.Delay(50);
                if(player.Snapshot.State!=PlaybackState.Ended)throw new Exception("Fixture did not reach EOF");
            }
            else await Task.Delay(700);
            var state=player.Snapshot.State.ToString();var clock=Stopwatch.StartNew();await player.CloseAsync().WaitAsync(TimeSpan.FromSeconds(20));
            results.Add(new{eof,state,closeMilliseconds=clock.Elapsed.TotalMilliseconds,output.Name});
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,results},new JsonSerializerOptions{WriteIndented=true}));
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=true,results,scope="Native D3D11 NVDEC/High 2x/VSR/TrueHDR close before and after a video-only fixture reaches EOF; XAML shutdown and desktop capture are separate."},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS native close before/after video-only EOF; timings recorded.");
    }
}
