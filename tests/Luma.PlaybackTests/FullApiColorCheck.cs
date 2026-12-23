using Luma.Core;
using Luma.Infrastructure;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class FullApiColorCheck
{
    internal static async Task RunAsync(string path,string report)
    {
        SetProcessDpiAwarenessContext((nint)(-4));
        using var window=new PlaybackTestWindow.MessageWindow(true);window.Resize(3840,2160);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var frames=new List<byte[]>();var rows=new List<object>();var positions=new List<double>();
        var item=new MediaItem{Id="full-api-color",Title="API color comparison",Path=Path.GetFullPath(path)};
        foreach(var d3d in new[]{false,true})
        {
            await player.OpenAsync(item,new(RenderBackend.D3D11,UseGpuNext:!d3d,NvidiaSdk:true,NvidiaVfg:true,
                FrameMultiplier:3,VfgQuality:"high",GpuAdapter:adapter,Volume:0,StartSeconds:120,Subtitles:false,
                HdrOutput:"srgb",DisplayHdrEnabled:true,SuperResolutionMode:VideoEnhancementMode.Enabled,RtxHdrMode:VideoEnhancementMode.Enabled,
                Presentation:new("audio",1)));
            await player.SetAsync("scale","bilinear");await player.SetAsync("cscale","bilinear");await player.SetAsync("dscale","bilinear");
            var restart=player.PlaybackRestarts;await player.SeekAsync(TimeSpan.FromSeconds(120));
            for(int i=0;i<160&&(player.PlaybackRestarts<=restart||player.IsSeeking);i++)await Task.Delay(25);
            if(player.PlaybackRestarts<=restart||player.IsSeeking)throw new Exception("Paused comparison seek did not settle");
            var position=double.Parse(player.Read("time-pos")!,CultureInfo.InvariantCulture);positions.Add(position);
            var capture=player.CaptureFrame(640,reducedReadback:false);frames.Add(capture.Bgra);
            rows.Add(new{d3d,position,capture.Width,capture.Height,capture.SourceWidth,capture.SourceHeight,adapterVerified=player.GpuAdapterVerified,
                vsr=player.RtxSdkVsrFrames,hdr=player.SourceTrueHdrFrames,metadata=player.Read("vf-metadata/winfuse_vfg")});
            File.WriteAllBytes(report+(d3d?".d3d11.bgra":".gpu-next.bgra"),capture.Bgra);
            if(!player.GpuAdapterVerified||player.RtxSdkVsrFrames==0||player.MotionInterpolationFailure!=null||player.RtxSdkFailure!=null)
                throw new Exception("Color check did not exercise actual SDK enhancement path");
            await player.CloseAsync();
        }
        if(frames[0].Length!=frames[1].Length||Math.Abs(positions[0]-positions[1])>.001)throw new Exception("Rendered frame dimensions or source timestamps differ");
        var differences=frames[0].Zip(frames[1]).Where((_,i)=>i%4!=3).Select(x=>Math.Abs((int)x.First-x.Second)).Order().ToArray();
        var mean=differences.Average();var p99=differences[(differences.Length-1)*99/100];
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{rows,mean,p99,max=differences[^1],scope="Actual full-enhancement original frame at exact source seek. SDR readback of HDR mapping; renderer color/tone mapping can differ."},new JsonSerializerOptions{WriteIndented=true}));
        if(mean>=6||p99>=30)throw new Exception($"Full API color deviation: mean={mean:F3}, p99={p99}");
        Console.WriteLine($"PASS full API rendered color: mean={mean:F3}/255, p99={p99}, max={differences[^1]}");
    }
    [DllImport("user32.dll")]private static extern bool SetProcessDpiAwarenessContext(nint value);
}
