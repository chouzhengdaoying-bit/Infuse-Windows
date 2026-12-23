using Luma.Core;
using Luma.Infrastructure;
using Luma.App;
using System.Diagnostics;
using System.Text.Json;

internal static class StabilityCheck
{
    public static async Task RunAsync(string hd,string uhd,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        if(!File.Exists(hd)||!File.Exists(uhd))throw new FileNotFoundException("Stability fixture is missing");
        using var window=new PlaybackTestWindow.MessageWindow();
        var adapters=(await new WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters;
        var nvidia=adapters.First(x=>x.IsNvidia).Name;
        var amd=adapters.First(x=>MotionInterpolationPolicy.IsAmd(x.Name)).Name;
        NvidiaPlaybackProfile.PrepareVfg(Environment.ProcessPath!);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var cycles=new List<object>();
        for(int i=0;i<12;i++)
        {
            var smooth=i%3==0;var adapter=i%3==2?amd:nvidia;
            var item=new MediaItem{Id="stability",Title="Stability",Path=Path.GetFullPath(i%2==0?hd:uhd),OriginalLanguage="en"};
            await player.OpenAsync(item,new(RenderBackend.D3D11,Composition:!smooth,NvidiaSdk:smooth,GpuAdapter:adapter,Volume:0,StartSeconds:120+i*10,AudioLanguage:"en",SubtitleLanguage:"en")).WaitAsync(TimeSpan.FromSeconds(15));
            if(player.Read("osd-level")!="0"||player.Read("osd-bar")!="no")throw new Exception("Native OSD was enabled");
            if(!player.GpuAdapterVerified||smooth&&!player.NvidiaSdkRequested)throw new Exception("Requested GPU path was not verified");
            await player.PlayAsync();await Task.Delay(400);
            await player.SeekRelativeAsync(10);await player.SeekRelativeAsync(-5);
            window.Resize(i%2==0?960:1280,i%2==0?540:720);
            await Task.Delay(200);
            using var readerCancellation=new CancellationTokenSource();
            double maxReadMs=0;int reads=0;
            var reader=Task.Run(async()=>
            {
                while(!readerCancellation.IsCancellationRequested)
                {
                    var timer=Stopwatch.StartNew();_ = player.Read("time-pos");
                    maxReadMs=Math.Max(maxReadMs,timer.Elapsed.TotalMilliseconds);reads++;
                    await Task.Delay(5);
                }
            });
            var captures=Task.Run(()=>
            {
                for(int n=0;n<3;n++)try{_ = player.CaptureFrame(480);}catch(Exception ex)when(ex is IOException or InvalidOperationException){}
            });
            await Task.Delay(10);
            var closing=Stopwatch.StartNew();
            await Task.WhenAll(player.CloseAsync(),player.CloseAsync(),player.CloseAsync(),captures).WaitAsync(TimeSpan.FromSeconds(10));
            readerCancellation.Cancel();await reader.WaitAsync(TimeSpan.FromSeconds(2));
            if(player.Snapshot.State!=PlaybackState.Closed||player.Read("time-pos")!=null||reads==0)throw new Exception("Concurrent close left a stale player handle");
            if(maxReadMs>1000)throw new Exception("A property reader was blocked during shutdown");
            cycles.Add(new{cycle=i+1,smooth,adapter,source=i%2==0?"1080p":"4K",closeMilliseconds=closing.Elapsed.TotalMilliseconds,maxReadMs,reads});
            Console.WriteLine($"PASS cycle {i+1}: {adapter}, {(smooth?"Smooth Motion":"D3D11")}, concurrent capture/read/3 closes, {closing.Elapsed.TotalMilliseconds:F0} ms");
        }
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel();try{await player.OpenAsync(new(){Id="cancel",Title="Cancel",Path=hd},new(RenderBackend.D3D11,Composition:true),cancel.Token);throw new Exception("Canceled open succeeded");}catch(OperationCanceledException){}
        }
        if(player.Snapshot.State!=PlaybackState.Closed)throw new Exception("Canceled open left resources alive");
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.11",cycles,canceledOpen=true,scope="Native message-pumped window; actual WinUI transitions are tested separately."},new JsonSerializerOptions{WriteIndented=true}));
    }
}
