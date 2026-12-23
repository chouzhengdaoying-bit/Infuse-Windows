using Luma.Core;
using Luma.Infrastructure;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class BlackLevelCheck
{
    internal static async Task RunAsync(string fixtures, string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        SetProcessDpiAwarenessContext((nint)(-4));
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        using var window=new PlaybackTestWindow.MessageWindow();
        var route=window.MoveToGpu(adapter);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var rows=new List<object>();
        var errors=new List<string>();
        foreach(var gpuNext in new[]{true,false})
        foreach(var nativeHdr in new[]{false,true})
        foreach(var enhancement in nativeHdr?new[]{0,2}:new[]{0,1,2,3})
        {
            var source=nativeHdr?"hdr":"sdr";
            var vfg=enhancement>=2;
            var trueHdr=(enhancement&1)==1;
            var tag=$"{source}-{(gpuNext?"gpu-next":"gpu")}-{enhancement}";
            var options=new PlaybackOptions(RenderBackend.D3D11,UseGpuNext:gpuNext,NvidiaSdk:true,NvidiaVfg:vfg,
                FrameMultiplier:3,VfgQuality:"high",GpuAdapter:adapter,GpuLuid:route.Luid,Volume:0,StartSeconds:1,Subtitles:false,
                HdrOutput:"pq",DisplayHdrEnabled:true,DisplayPeakNits:1000,
                SuperResolutionMode:VideoEnhancementMode.Disabled,
                RtxHdrMode:trueHdr?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled,
                Presentation:new("audio",1));
            await player.OpenAsync(new MediaItem{Id=tag,Title=tag,Path=Path.GetFullPath(Path.Combine(fixtures,source+".mkv"))},options);
            await player.PlayAsync();await Task.Delay(800);await player.PauseAsync();await Task.Delay(150);
            var frame=player.CaptureFrame(640,reducedReadback:false);
            var patches=new List<object>();var black=0d;var previous=-1d;
            for(int patch=0;patch<12;patch++)
            {
                var values=new List<int>();
                var x=(int)Math.Round((patch+.5)*frame.Width/12);
                for(int y=frame.Height/3;y<frame.Height*2/3;y++)
                for(int dx=-3;dx<=3;dx++)
                for(int c=0;c<3;c++)values.Add(frame.Bgra[(y*frame.Width+Math.Clamp(x+dx,0,frame.Width-1))*4+c]);
                var mean=values.Average();if(patch==0)black=mean;
                if(mean+1<previous)errors.Add(tag+": nonmonotonic neutral patches");previous=mean;
                patches.Add(new{patch,mean,min=values.Min(),max=values.Max()});
            }
            if(black>1)errors.Add(tag+$": black raised to {black:F3}/255");
            if(!player.GpuAdapterVerified||player.MotionInterpolationFailure!=null||player.RtxSdkFailure!=null)
                errors.Add(tag+": actual SDK/adapter path failed");
            if(vfg&&player.VfgGeneratedFrames==0)errors.Add(tag+": VFG was not exercised");
            if(trueHdr&&player.SourceTrueHdrFrames==0)errors.Add(tag+": source TrueHDR was not exercised");
            var properties=new Dictionary<string,string?>();
            foreach(var key in new[]{"video-dec-params","video-out-params","current-vo","d3d11-output-csp","d3d11-output-format","target-trc","target-prim","target-peak","target-contrast","vf-metadata/winfuse_vfg"})properties[key]=player.Read(key);
            rows.Add(new{tag,nativeHdr,gpuNext,vfg,trueHdr,black,patches,frame.Width,frame.Height,properties});
            File.WriteAllBytes(report+"."+tag+".bgra",frame.Bgra);
            Console.WriteLine($"BLACK {tag}: {black:F3}/255, VFG={player.VfgGeneratedFrames}, TrueHDR={player.SourceTrueHdrFrames}");
            await player.CloseAsync();
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=errors.Count==0,rows,errors,
            scope="Actual render target 8-bit readback of limited-range SDR/HDR neutral patches; verifies digital black and monotonicity, not physical monitor EOTF or DWM scanout."},new JsonSerializerOptions{WriteIndented=true}));
        if(errors.Count>0)throw new Exception(string.Join("; ",errors));
    }
    [DllImport("user32.dll")]private static extern bool SetProcessDpiAwarenessContext(nint value);
}
