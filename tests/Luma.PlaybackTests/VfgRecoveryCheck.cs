using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class VfgRecoveryCheck
{
    internal static async Task RunAsync(string path,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        var runtimeSha256=PlaybackRuntimeIdentity.Read();
        using var window=new PlaybackTestWindow.MessageWindow(true);
        var connected=WindowsDisplayAdapter.ForWindow(window.Handle);
        if(connected?.Vendor!=0x10de)throw new InvalidOperationException("Recovery test requires an NVIDIA-connected display");
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var options=new PlaybackOptions(RenderBackend.D3D11,GpuAdapter:connected.Name,NvidiaSdk:true,NvidiaVfg:true,
            FrameMultiplier:3,VfgQuality:"high",Volume:0,StartSeconds:120,HdrOutput:"pq",DisplayHdrEnabled:true,
            SuperResolutionMode:VideoEnhancementMode.Automatic,RtxHdrMode:VideoEnhancementMode.Automatic,Presentation:new("audio",1));
        await player.OpenAsync(new MediaItem{Id="recovery",Title="Recovery",Path=Path.GetFullPath(path)},options);
        await player.PlayAsync();await Task.Delay(1200);
        var beforeSeek=player.VfgGeneratedFrames;
        await player.SeekAsync(TimeSpan.FromSeconds(140));
        var clock=Stopwatch.StartNew();var samples=new List<object>();
        while(clock.Elapsed.TotalSeconds<7)
        {
            await Task.Delay(250);
            samples.Add(new{milliseconds=clock.Elapsed.TotalMilliseconds,generated=player.VfgGeneratedFrames,seeking=player.IsSeeking,
                metadata=player.LastVfgMetadata,error=player.MotionInterpolationFailure});
            if(player.MotionInterpolationFailure!=null)break;
        }
        var passed=!player.IsSeeking&&player.MotionInterpolationFailure==null&&player.VfgGeneratedFrames>beforeSeek+20;
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed,runtimeSha256,connected,beforeSeek,afterSeek=player.VfgGeneratedFrames,
            sourceSize=player.Read("video-dec-params"),filters=player.Read("vf"),lastMetadata=player.LastVfgMetadata,samples},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"{(passed?"PASS":"FAIL")} High 3x allocation/seek recovery: {beforeSeek} -> {player.VfgGeneratedFrames}");
        if(!passed)throw new Exception("High 3x failed to resume generation after seek: "+player.MotionInterpolationFailure);
    }
}
