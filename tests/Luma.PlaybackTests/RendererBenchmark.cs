using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class RendererBenchmark
{
    internal static async Task RunAsync(string path,string report,string mode)
    {
        SetProcessDpiAwarenessContext((nint)(-4));
        using var window=new PlaybackTestWindow.MessageWindow(true);
        var adapter=(await new WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        // Same executable/profile, no driver frame generation, same vsync request.
        NvidiaPlaybackProfile.PrepareVfg(Environment.ProcessPath!);
        var nextRenderer=mode.StartsWith("gpu-next",StringComparison.Ordinal);
        var sr=mode.Contains("vsr");var hdr=mode.Contains("hdr10");
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var options=new PlaybackOptions(RenderBackend.D3D11,NvidiaSdk:true,UseGpuNext:nextRenderer,GpuAdapter:adapter,Volume:0,StartSeconds:120,
            HdrOutput:hdr?"pq":"srgb",DisplayHdrEnabled:true,Subtitles:false,AudioLanguage:"en,eng",
            SuperResolutionMode:sr?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Disabled,
            OutputWidth:3840,OutputHeight:2160,Presentation:new("audio",1));
        var opening=Stopwatch.StartNew();await player.OpenAsync(new(){Id="renderer-compare",Title="Renderer comparison",Path=Path.GetFullPath(path)},options);opening.Stop();
        // Explicit common scaling removes defaults as a renderer comparison variable.
        await player.SetAsync("scale","bilinear");await player.SetAsync("cscale","bilinear");await player.SetAsync("dscale","bilinear");
        await player.PlayAsync();await Task.Delay(2500);
        if(sr)for(int i=0;i<100&&!player.DriverSuperResolutionAccepted;i++)await Task.Delay(50);
        var begin=player.Snapshot.Position.TotalSeconds;var initialDrops=player.ObservedDiagnostics.FrameDrops;
        using var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;var steady=Stopwatch.StartNew();
        await File.WriteAllTextAsync(report+".ready",Environment.ProcessId.ToString());await Task.Delay(22000);steady.Stop();
        var end=player.Snapshot.Position.TotalSeconds;
        var data=new {mode,source=hdr?"4K HDR10":"1080p SDR",openingMilliseconds=opening.Elapsed.TotalMilliseconds,openingPhases=player.OpenTimings,
            begin,end,wallSeconds=steady.Elapsed.TotalSeconds,initialDrops,finalDrops=player.ObservedDiagnostics.FrameDrops,
            decoderDrops=player.Read("decoder-frame-drop-count"),sourceFps=player.SourceFrameRate,decoder=player.Decoder,vo=player.VideoOutput,
            api=player.Read("gpu-api"),sync=player.Read("video-sync"),queue=player.Read("swapchain-depth"),
            outputWidth=player.Read("osd-dimensions/w"),outputHeight=player.Read("osd-dimensions/h"),outputGamma=player.Read("video-out-params/gamma"),
            adapterVerified=player.GpuAdapterVerified,vsrAccepted=player.DriverSuperResolutionAccepted,vsrFrames=player.RtxSdkVsrFrames,
            hdrAccepted=player.DriverHdrAccepted,vfgRequested=player.NvidiaVfgRequested,sdkError=player.RtxSdkFailure,
            voPasses=player.Read("vo-passes"),cpuCorePercent=(process.TotalProcessorTime-cpu).TotalSeconds/steady.Elapsed.TotalSeconds*100,
            privateMiB=process.PrivateMemorySize64/1048576d,vrr=player.VariableRefresh,
            scope=sr?"VSR provider differs: D3D11 SDK quality 1 versus D3D11 driver; quality equivalence is not asserted.":"No enhancements, same source/target, bilinear scaling, hardware decode on the same NVIDIA adapter; decoder APIs differ."};
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(data));
        if(!data.adapterVerified||end-begin<20||data.initialDrops!=data.finalDrops||data.decoderDrops!="0"||sr&&!data.vsrAccepted||data.hdrAccepted||data.vfgRequested)
            throw new Exception("Renderer comparison feature, timing or zero-drop assertion failed; inspect report");
    }
    [DllImport("user32.dll")]private static extern bool SetProcessDpiAwarenessContext(nint context);
}
