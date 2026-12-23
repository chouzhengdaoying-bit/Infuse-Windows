using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class DoviCheck
{
    public static async Task RunAsync(string path,string report,bool defaultD3d11=false)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow(true);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        var route=window.MoveToGpu(adapter,3840,2160);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var item=new MediaItem{Id="dovi-check",Title="Dolby Vision check",Path=Path.GetFullPath(path)};
        await player.OpenAsync(item,new(RenderBackend.D3D11,UseGpuNext:!defaultD3d11,NvidiaSdk:true,GpuAdapter:adapter,GpuLuid:route.Luid,Volume:0,StartSeconds:120,NvidiaVfg:true,
            SuperResolutionMode:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Automatic,DisplayHdrEnabled:true));
        await player.PlayAsync();await Task.Delay(6000);
        var generated=player.VfgGeneratedFrames;var metadata=player.Read("vf-metadata/winfuse_vfg");
        ulong.TryParse(player.Read("vf-metadata/winfuse_vfg/dovi-el-reconstructed"),out var elReconstructed);
        var source=player.Read("video-dec-params/colormatrix");var filtered=player.Read("video-out-params/colormatrix");
        var beforeSeek=new{generated,metadata,source,filtered,elReconstructed,fps=player.Read("estimated-vf-fps"),drops=player.Read("frame-drop-count"),error=player.MotionInterpolationFailure};
        await player.PauseAsync();await player.SeekAsync(TimeSpan.FromSeconds(150));await player.WaitForSeekFiltersAsync();
        await player.PlayAsync();await Task.Delay(2500);
        var image=player.CaptureFrame(320,reducedReadback:false);
        var data=new{beforeSeek,afterSeek=new{generated=player.VfgGeneratedFrames,metadata=player.Read("vf-metadata/winfuse_vfg"),position=player.Snapshot.Position.TotalSeconds,error=player.MotionInterpolationFailure},
            nativeHdr=player.Read("video-dec-params/gamma"),trueHdrAccepted=player.DriverHdrAccepted,open=player.OpenTimings,defaultD3d11,api=player.Read("gpu-api"),vo=player.VideoOutput,
            nonblank=image.Bgra.Where((_,i)=>i%4!=3).Any(x=>x>32),privateMiB=Process.GetCurrentProcess().PrivateMemorySize64/1048576.0};
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(data));
        if(source!="dolbyvision"||filtered!="bt.2020-ncl"||generated<24||metadata?.Contains("Dolby Vision RPU")!=true||!data.nonblank||player.MotionInterpolationFailure!=null||player.DriverHdrAccepted)
            throw new Exception("Dolby Vision reconstruction/interpolation regression; inspect report");
        if(Path.GetFileName(report).Contains("p7")&&elReconstructed<24)throw new Exception("FEL regression did not actually reconstruct the enhancement layer");
        if(defaultD3d11&&(player.Read("gpu-api")!="d3d11"||player.VideoOutput!="gpu-next"))throw new Exception("Unprobed Dolby Vision did not select its compatible renderer");
    }
}
