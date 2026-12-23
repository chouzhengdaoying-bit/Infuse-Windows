using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
internal static class GpuRecreationCheck
{
    public static async Task RunAsync(string path,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Native GPU recreation requires Windows.");
        using var host=new PlaybackTestWindow.MessageWindow();
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        var media=new MediaItem{Id="gpu-switch",Title="GPU switch",Path=Path.GetFullPath(path),OriginalLanguage="en"};
        var amd=WindowsDisplayAdapter.FindAll().First(x=>x.Vendor==0x1002);
        var options=new PlaybackOptions(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120,GpuAdapter:amd.Name,GpuLuid:amd.Luid,AudioLanguage:"en,eng",SubtitleLanguage:"en,eng",MotionInterpolationMode:VideoEnhancementMode.Automatic);
        var adapters=await new WindowsNvidiaCapabilityDetector().DetectAsync();
        var nvidia=adapters.Adapters.FirstOrDefault(x=>x.IsNvidia)?.Name;
        var amdDisplay=host.MoveToGpu(options.GpuAdapter!);
        await player.OpenAsync(media,options);if(!player.GpuAdapterVerified)throw new Exception("Live swap-chain adapter was not verified");
        var audio=player.AudioTracks.LastOrDefault()?.Id??"auto";await player.SelectAudioAsync(audio);await player.SetSpeedAsync(1.25);await player.SetVolumeAsync(.35);
        var sub=Path.Combine(Path.GetTempPath(),"Winfuse-gpu-switch-"+Guid.NewGuid()+".srt");await File.WriteAllTextAsync(sub,"1\n00:01:50,000 --> 00:03:00,000\nGPU switch external subtitle\n");
        try
        {
            await player.AddSubtitleAsync(sub,"External test","en");await Task.Delay(200);var position=player.Snapshot.Position.TotalSeconds;var timer=Stopwatch.StartNew();
            await player.CloseAsync();var otherDisplay=host.MoveToGpu(nvidia??options.GpuAdapter!);await player.OpenAsync(media,options with{StartSeconds=position,Speed=1.25,Volume=.35,GpuAdapter=otherDisplay.Name,GpuLuid=otherDisplay.Luid,MotionInterpolationMode=VideoEnhancementMode.Disabled});
            if(nvidia!=null&&(!player.GpuAdapterVerified||player.GpuAdapter!=nvidia))throw new Exception("Cross-vendor swap-chain did not use the requested NVIDIA GPU");
            await player.SelectAudioAsync(audio);await player.AddSubtitleAsync(sub,"External test","en");await Task.Delay(250);
            if(player.Snapshot.State!=PlaybackState.Paused||Math.Abs(player.Snapshot.Position.TotalSeconds-position)>.15||Math.Abs(player.Snapshot.Speed-1.25)>.001||Math.Abs(player.Snapshot.Volume-.35)>.001||player.AudioId!=audio||player.Read("sub-text")?.Contains("GPU switch external subtitle")!=true)throw new Exception("Decoder recreation lost paused playback state or tracks");
            var paused=new{milliseconds=timer.Elapsed.TotalMilliseconds,position,adapter=player.GpuAdapter,verified=player.GpuAdapterVerified,audio=player.AudioId,speed=player.Snapshot.Speed,volume=player.Snapshot.Volume,externalSubtitle=true};
            await player.PlayAsync();await Task.Delay(400);position=player.Snapshot.Position.TotalSeconds;
            timer.Restart();await player.CloseAsync();host.MoveToGpu(options.GpuAdapter!);await player.OpenAsync(media,options with{StartSeconds=position,Speed=1,Volume=.35});await player.SelectAudioAsync(audio);await player.AddSubtitleAsync(sub,"External test","en");await player.PlayAsync();await Task.Delay(1000);
            if(player.Snapshot.State!=PlaybackState.Playing||player.Snapshot.Position.TotalSeconds<position+.5||player.AudioId!=audio||!player.GpuAdapterVerified||player.GpuAdapter!=options.GpuAdapter)throw new Exception("Decoder recreation failed to resume on the original AMD GPU");
            if(player.VariableRefresh!=null||player.NvidiaSdkRequested||player.NvidiaVfgRequested||player.Decoder.Contains("nvdec",StringComparison.OrdinalIgnoreCase))throw new Exception("NVIDIA state leaked onto the AMD output");
            var resumed=new{milliseconds=timer.Elapsed.TotalMilliseconds,position=player.Snapshot.Position.TotalSeconds,adapter=player.GpuAdapter,verified=player.GpuAdapterVerified};
            await player.CloseAsync();bool unavailableRejected=false;
            try{await player.OpenAsync(media,options with{GpuAdapter="Winfuse test missing adapter"});}catch(Exception ex) when(ex is IOException or InvalidOperationException){unavailableRejected=true;}
            if(!unavailableRejected)throw new Exception("An unavailable requested GPU was silently reported as active");
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.38",pid=Environment.ProcessId,amdDisplay,otherDisplay,paused,resumed,unavailableRejected,crossVendor=nvidia!=null?"verified AMD to NVIDIA to AMD, each on its physically connected display, in one process":"not tested: NVIDIA is absent from the system device list"},new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine("PASS live DXGI adapter, in-process recreation, paused/playing state, manual audio, external subtitle, volume/speed and unavailable adapter rejection");
        }
        finally{File.Delete(sub);}
    }
}
