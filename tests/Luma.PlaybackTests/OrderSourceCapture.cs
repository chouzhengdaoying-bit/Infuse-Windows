using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;
internal static class OrderSourceCapture
{
    internal static async Task RunAsync(string path,string folder)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();Directory.CreateDirectory(folder);
        using var window=new PlaybackTestWindow.MessageWindow();
        window.Resize(1920,1080);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        await player.OpenAsync(new MediaItem{Id="order-source",Title="Order source",Path=Path.GetFullPath(path)},new PlaybackOptions(RenderBackend.D3D11,NvidiaSdk:true,UseGpuNext:true,GpuAdapter:adapter,Volume:0,StartSeconds:120,HdrOutput:"srgb",SuperResolutionMode:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Disabled));
        var frames=new List<object>();
        for(int i=0;i<3;i++)
        {
            var target=120+i/23.976025;
            if(i==0){await player.SeekAsync(TimeSpan.FromSeconds(target));for(int n=0;n<100&&player.IsSeekingObserved;n++)await Task.Delay(30);}
            else await player.FrameStepAsync();
            await Task.Delay(100);await player.ScreenshotAsync(Path.GetFullPath(Path.Combine(folder,$"source{i}.png")));
            frames.Add(new{i,target,actual=player.Snapshot.Position.TotalSeconds});
        }
        await File.WriteAllTextAsync(Path.Combine(folder,"source.json"),JsonSerializer.Serialize(frames));Console.WriteLine("PASS native SDR order fixture captured");
    }
}
