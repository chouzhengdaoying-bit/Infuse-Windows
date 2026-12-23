using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Runtime.InteropServices;

internal static class SourceHdrCheck
{
    public static async Task RunAsync(string sdr,string hdr,string report,bool full=false)
    {
        if(full)SetProcessDpiAwarenessContext((nint)(-4));
        using var window=new PlaybackTestWindow.MessageWindow(full);if(!full)window.Resize(1280,720);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var options=new PlaybackOptions(RenderBackend.D3D11,NvidiaSdk:true,UseGpuNext:true,GpuAdapter:adapter,Volume:0,StartSeconds:120,
            HdrOutput:"srgb",SuperResolutionMode:full?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Enabled,DisplayHdrEnabled:true);
        var media=new MediaItem{Id="source-hdr",Title="Source HDR",Path=Path.GetFullPath(sdr)};
        async Task ExactFrame()
        {
            var revision=player.PlaybackRestarts;await player.SeekAsync(TimeSpan.FromSeconds(120));
            for(int i=0;i<160&&(player.PlaybackRestarts<=revision||player.IsSeeking);i++)await Task.Delay(25);
            Assert(player.PlaybackRestarts>revision&&!player.IsSeeking,"Exact comparison frame did not become ready");
        }
        static double Position(MpvPlayerController p)=>double.Parse(p.Read("time-pos")!,CultureInfo.InvariantCulture);
        await player.OpenAsync(media,options);await ExactFrame();
        var reference=player.CaptureFrame(640,reducedReadback:false);var referencePts=Position(player);
        await player.CloseAsync();await player.OpenAsync(media,options with {NvidiaVfg=true,VfgQuality="high",FrameMultiplier=3});await ExactFrame();
        var sourcePts=Position(player);
        for(int step=0;step<5&&sourcePts<referencePts-.001;step++)
        {
            var before=sourcePts;await player.FrameStepAsync();
            for(int wait=0;wait<80&&Math.Abs(sourcePts-before)<.001;wait++){await Task.Delay(25);sourcePts=Position(player);}
        }
        var converted=player.CaptureFrame(640,reducedReadback:false);
        Assert(reference.Width==converted.Width&&reference.Height==converted.Height&&Math.Abs(sourcePts-referencePts)<.001,"Color comparison has different source frames");
        var differences=converted.Bgra.Zip(reference.Bgra).Where((_,i)=>i%4!=3).Select(x=>Math.Abs((int)x.First-x.Second)).Order().ToArray();
        var mean=differences.Average();var p99=differences[(int)((differences.Length-1)*.99)];
        Console.WriteLine($"Original color: source={sourcePts:F6}, reference={referencePts:F6}, mean={mean:F4}, p99={p99}");
        File.WriteAllBytes(report+".reference.bgra",reference.Bgra);File.WriteAllBytes(report+".source.bgra",converted.Bgra);
        Assert(mean<6&&p99<30,$"HDR original-frame color changed: mean={mean:F4}, p99={p99}");
        Console.WriteLine("Phase: play first");await player.PlayAsync();await WaitAsync(()=>player.SourceTrueHdrFrames>12&&player.VfgGeneratedFrames>24,player);
        Assert(player.DriverHdrAccepted&&VideoEnhancementPolicy.IsHdr(player.Read("video-out-params/gamma"))==true,"Source conversion did not produce HDR pixels");
        Console.WriteLine("Phase: configure auto");await player.ConfigureEnhancementsAsync(full?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled,VideoEnhancementMode.Automatic,true,true);
        await player.ResizeOutputAsync(full?3840:1280,full?2160:720);
        Assert(player.Enhancements.RtxHdr&&player.Read("vf")?.Contains("truehdr=yes")==true,"Converted output was mistaken for native HDR after resize");
        var pre=player.SourceTrueHdrFrames;await player.PauseAsync();var position=player.Snapshot.Position;
        var generated=player.VfgGeneratedFrames;await Task.Delay(300);
        Assert(Math.Abs((player.Snapshot.Position-position).TotalSeconds)<.1&&player.Read("vf")?.Contains("truehdr=yes")==true,"Pause changed position or removed warmed models");
        Console.WriteLine("Phase: paused seek");var seekRevision=player.PlaybackRestarts;var watch=Stopwatch.StartNew();await player.SeekAsync(TimeSpan.FromSeconds(150));
        for(int i=0;i<160&&(player.PlaybackRestarts<=seekRevision||player.IsSeeking||Math.Abs(Position(player)-150)>1);i++)await Task.Delay(25);
        var seekMs=watch.Elapsed.TotalMilliseconds;
        Assert(player.PlaybackRestarts>seekRevision&&!player.IsSeeking&&Math.Abs(Position(player)-150)<1,$"Paused seek did not complete: {seekMs:F2} ms, position={Position(player):F6}, seeking={player.IsSeeking}, pause={player.Read("pause")}, vf={player.Read("vf")}, meta={player.Read("vf-metadata/winfuse_vfg")}");
        await player.PlayAsync();await WaitAsync(()=>player.VfgGeneratedFrames>generated+20,player);
        Console.WriteLine("Phase: disable HDR");await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Disabled,true);
        await WaitAsync(()=>player.SourceTrueHdrFrames==0&&!player.DriverHdrAccepted&&VideoEnhancementPolicy.IsHdr(player.Read("video-out-params/gamma"))!=true,player);
        Assert(VideoEnhancementPolicy.IsHdr(player.Read("video-out-params/gamma"))!=true,"Disabling TrueHDR retained PQ conversion");
        Console.WriteLine("Phase: enable HDR");await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Enabled,true);
        await WaitAsync(()=>player.SourceTrueHdrFrames>8&&player.DriverHdrAccepted,player);
        var sdrMetadata=player.Read("vf-metadata/winfuse_vfg");await player.CloseAsync();
        Console.WriteLine("Phase: native HDR open");await player.OpenAsync(media with {Path=Path.GetFullPath(hdr)},options with {NvidiaVfg=true});await player.PlayAsync();
        await WaitAsync(()=>player.VfgGeneratedFrames>12,player);
        Assert(VideoEnhancementPolicy.IsHdr(player.Read("video-dec-params/gamma"))==true&&player.SourceTrueHdrFrames==0&&!player.DriverHdrAccepted,"Native HDR was converted again");
        var hdrMetadata=player.Read("vf-metadata/winfuse_vfg");await player.CloseAsync();
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{full,referencePts,sourcePts,mean,p99,max=differences[^1],width=converted.Width,height=converted.Height,outputWidth=converted.SourceWidth,outputHeight=converted.SourceHeight,seekMs,pre,sdrMetadata,hdrMetadata,
            scope="Actual original-frame rendered SDR readback, original versus source TrueHDR; GPU generation, pause retention, seek, toggle, and native HDR bypass."},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"PASS source TrueHDR: original color mean {mean:F4}/255, p99 {p99}; warm paused seek {seekMs:F2} ms; toggle and native HDR bypass");
    }
    [DllImport("user32.dll")]private static extern bool SetProcessDpiAwarenessContext(nint context);
    private static void Assert(bool valid,string message){if(!valid)throw new Exception(message);}
    private static async Task WaitAsync(Func<bool> ready,MpvPlayerController player)
    {
        for(int i=0;i<120&&!ready()&&player.RtxSdkFailure==null&&player.MotionInterpolationFailure==null;i++)await Task.Delay(50);
        Assert(ready()&&player.RtxSdkFailure==null&&player.MotionInterpolationFailure==null,"Enhancement failed: "+player.RtxSdkFailure+" / "+player.MotionInterpolationFailure);
    }
}
