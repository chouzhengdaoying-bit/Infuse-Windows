using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;

internal static class CorePreparationCheck
{
    public static async Task RunAsync(string path,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow();window.Resize(640,360);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var item=new MediaItem{Id="core-check",Title="Core preparation check",Path=Path.GetFullPath(path),OriginalLanguage="en"};
        var options=new PlaybackOptions(RenderBackend.D3D11,NvidiaSdk:true,UseGpuNext:true,NvidiaVfg:true,GpuAdapter:adapter,Volume:0,HdrOutput:"srgb",
            SuperResolutionMode:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Disabled);
        using(var canceled=new CancellationTokenSource())
        {
            canceled.Cancel();try{await player.PrepareAsync(options,canceled.Token);throw new Exception("Preparation ignored cancellation");}catch(OperationCanceledException){}
        }
        await player.PrepareAsync(options);
        if(player.Snapshot.State!=PlaybackState.Closed||player.AudioTracks.Count!=0||player.Read("path")!=null)
            throw new Exception("Preparation loaded media before opening");
        await player.OpenAsync(item,options with{StartSeconds=75,Speed=1.25,AudioLanguage="en,eng",Subtitles=false,HttpHeaders=[],OutputWidth=1280,OutputHeight=720});
        if(!player.LastOpenReusedCore||player.SubtitleId!="no"||Math.Abs(double.Parse(player.Read("speed")!,System.Globalization.CultureInfo.InvariantCulture)-1.25)>.001)
            throw new Exception("Mutable playback settings did not reach the reused core");
        await player.PlayAsync();await Task.Delay(700);
        if(player.Snapshot.Position.TotalSeconds<75.3||player.Snapshot.State!=PlaybackState.Playing)throw new Exception("Prepared playback did not resume at requested position");
        await player.CloseAsync();await player.PrepareAsync(options);
        await player.OpenAsync(item,options with{Stereo=true,StartSeconds=120});
        if(player.LastOpenReusedCore)throw new Exception("Changed audio configuration reused an incompatible core");
        await player.CloseAsync();await player.PrepareAsync(options);
        using var second=new PlaybackTestWindow.MessageWindow();second.Resize(640,360);player.AttachWindow(second.Handle);
        await player.OpenAsync(item,options with{StartSeconds=120});
        if(player.LastOpenReusedCore)throw new Exception("Changed HWND reused a window-bound core");
        await player.CloseAsync();await player.PrepareAsync(options);
        await using var gateway=new NfsPlaybackGateway((_,_,_)=>File.OpenRead(item.Path));
        var networkItem=await gateway.RegisterAsync(new("test-nfs","Test NFS",SourceKind.Nfs,"nfs://localhost/media"),
            item with{RemoteId="movie.mkv"},new("",""),default);
        await player.OpenAsync(networkItem,options with{StartSeconds=120});
        if(!player.LastOpenReusedCore||player.Read("cache")!="yes"||double.Parse(player.Read("demuxer-readahead-secs")!,System.Globalization.CultureInfo.InvariantCulture)!=20)
            throw new Exception("Network playback did not reuse the empty core with network cache settings");
        await player.PlayAsync();await Task.Delay(700);
        if(player.Snapshot.Position.TotalSeconds<120.3)throw new Exception("Prepared network playback did not advance");
        var networkOpen=player.OpenTimings;
        await Task.WhenAll(player.CloseAsync(),player.CloseAsync(),player.CloseAsync());
        if(player.Snapshot.State!=PlaybackState.Closed)throw new Exception("Concurrent close left the core open");
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new {cancellation=true,emptyPreparation=true,reusedCore=true,emptyHeadersCompatible=true,resumeSpeedLanguageSubtitles=true,audioMismatchRecreated=true,windowMismatchRecreated=true,networkCoreReused=true,networkOpen,concurrentClose=true},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS empty preparation, cancellation, mutable settings, audio/window mismatch, network reuse and concurrent close");
    }
}
