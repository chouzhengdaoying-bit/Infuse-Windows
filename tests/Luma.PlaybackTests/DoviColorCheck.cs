using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;

// Compare the same original frame with libplacebo's own RPU reconstruction.
// This catches a working-but-wrong-color interpolation path, which counters alone miss.
internal static class DoviColorCheck
{
    public static async Task RunAsync(string path,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow();window.Resize(640,360);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        var route=window.MoveToGpu(adapter,640,360);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var item=new MediaItem{Id="dovi-color",Title="Dolby Vision color check",Path=Path.GetFullPath(path)};
        var options=new PlaybackOptions(RenderBackend.D3D11,NvidiaSdk:true,UseGpuNext:true,GpuAdapter:adapter,GpuLuid:route.Luid,Volume:0,StartSeconds:120,HdrOutput:"srgb",
            SuperResolutionMode:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Disabled);
        async Task ExactFrame()
        {
            var revision=player.PlaybackRestarts;
            // Wait for the exact core frame, retaining the reconstruction filter.
            await player.SetAsync("time-pos","120");
            for(int i=0;i<100&&(player.PlaybackRestarts<=revision||player.IsSeeking);i++)await Task.Delay(50);
            if(player.PlaybackRestarts<=revision||player.IsSeeking)throw new Exception("Exact color frame did not become ready");
        }
        await player.OpenAsync(item,options);await ExactFrame();
        var reference=player.CaptureFrame(640,reducedReadback:false);var second=double.Parse(player.Read("time-pos")!,System.Globalization.CultureInfo.InvariantCulture);
        await player.CloseAsync();
        await player.OpenAsync(item,options with{NvidiaVfg=true});await ExactFrame();
        var first=double.Parse(player.Read("time-pos")!,System.Globalization.CultureInfo.InvariantCulture);
        // An exact seek can land on the intermediate just before the next
        // original. Step that output until the original reference PTS is reached.
        for(int step=0;step<4&&first<second-.001;step++)
        {
            var previous=first;await player.FrameStepAsync();
            for(int wait=0;wait<60&&Math.Abs(first-previous)<.001;wait++)
            {await Task.Delay(50);first=double.Parse(player.Read("time-pos")!,System.Globalization.CultureInfo.InvariantCulture);}
        }
        var transformed=player.CaptureFrame(640,reducedReadback:false);
        if(player.Read("vf")?.Contains("vfg")!=true)throw new Exception("Color comparison lost its reconstruction filter");
        Console.WriteLine($"VFG frame {first}, {transformed.Width}x{transformed.Height}; reference frame {second}, {reference.Width}x{reference.Height}");
        if(transformed.Width!=reference.Width||transformed.Height!=reference.Height||Math.Abs(first-second)>.001)
            throw new Exception("Color comparison must use identical dimensions and original frame timestamps");
        var differences=transformed.Bgra.Zip(reference.Bgra).Where((_,i)=>i%4!=3).Select(x=>Math.Abs((int)x.First-x.Second)).ToArray();
        Array.Sort(differences);var mean=differences.Average();var p99=differences[(int)((differences.Length-1)*.99)];
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{source=Path.GetFileName(path),first,second,mean,p99,max=differences[^1],samples=differences.Length,
            scope="Original frame, SDR rendered readback versus gpu-next/libplacebo reference; permits chroma reconstruction and 10-bit quantization differences."},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"Color delta mean {mean:F4}/255, p99 {p99}, original PTS {first}");
        if(mean>6||p99>30)throw new Exception("Dolby Vision original-frame colors diverged from gpu-next reference; inspect report");
    }
}
