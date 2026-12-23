using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class AudioClockInterpolationCheck
{
    internal static async Task RunAsync(string source,string stalledDevice,string workingDevice,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow();
        var connected=WindowsDisplayAdapter.ForWindow(window.Handle);
        if(connected?.Vendor!=0x10de)throw new InvalidOperationException("This check requires an NVIDIA display");
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var options=new PlaybackOptions(RenderBackend.D3D11,GpuAdapter:connected.Name,NvidiaSdk:true,NvidiaVfg:true,
            FrameMultiplier:3,VfgQuality:"high",Volume:0,StartSeconds:30,HdrOutput:"pq",DisplayHdrEnabled:true,
            SuperResolutionMode:VideoEnhancementMode.Automatic,RtxHdrMode:VideoEnhancementMode.Automatic,
            Presentation:new("audio",1),AudioDevice:stalledDevice);
        var samples=new List<object>();
        object Sample(string stage)=>new{stage,position=player.Snapshot.Position.TotalSeconds,player.VfgGeneratedFrames,
            player.MotionInterpolationFailure,player.MotionInterpolationActive,filters=player.Read("vf"),
            device=player.AudioDevice,clockRate=player.PlaybackClockRate,clockAbnormal=player.PlaybackClockAbnormal};
        await player.OpenAsync(new MediaItem{Id="audio-clock-interpolation",Title="Audio clock interpolation",Path=Path.GetFullPath(source)},options)
            .WaitAsync(TimeSpan.FromSeconds(30));
        await player.PlayAsync();var clock=Stopwatch.StartNew();var startPosition=player.Snapshot.Position.TotalSeconds;
        while(clock.Elapsed.TotalSeconds<19){await Task.Delay(1000);samples.Add(Sample("stalled-audio"));}
        var stalledPosition=player.Snapshot.Position.TotalSeconds;
        var reproducedStall=Math.Abs(stalledPosition-startPosition)<1;
        var retainedDuringStall=player.Read("vf")?.Contains("@winfuse_vfg:",StringComparison.Ordinal)==true&&player.MotionInterpolationFailure==null;
        var clockDiagnosed=player.PlaybackClockAbnormal;
        samples.Add(Sample("before-explicit-device-change"));
        await player.SetAsync("audio-device",workingDevice);
        var generatedBeforeRecovery=player.VfgGeneratedFrames;
        await Task.Delay(8500);samples.Add(Sample("recovered-audio"));
        var recoveredPosition=player.Snapshot.Position.TotalSeconds;
        var recovered=player.MotionInterpolationFailure==null&&recoveredPosition>stalledPosition+5&&player.VfgGeneratedFrames>generatedBeforeRecovery+20;
        await player.CloseAsync();
        var passed=reproducedStall&&retainedDuringStall&&clockDiagnosed&&recovered;
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed,reproducedStall,retainedDuringStall,clockDiagnosed,recovered,
            startPosition,stalledPosition,recoveredPosition,stalledDevice,workingDevice,runtime=PlaybackRuntimeIdentity.Read(),samples,
            scope="Own muted native session. Actual non-draining endpoint followed by an explicit per-player endpoint change; no system default changes. Not an FPS or audible quality test."},new JsonSerializerOptions{WriteIndented=true}));
        if(!passed)throw new InvalidOperationException($"Audio-stall interpolation check failed: stall={reproducedStall}, retained={retainedDuringStall}, clock={clockDiagnosed}, recovered={recovered}");
        Console.WriteLine("PASS stalled audio does not disable interpolation; explicit endpoint change restores clock and generated frames");
    }
}
