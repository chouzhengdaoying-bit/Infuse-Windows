using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;
using System.Runtime.InteropServices;

internal static class PresentationBenchmark
{
    public static async Task RunAsync(string path,string report,string mode)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        var runtimeSha256=PlaybackRuntimeIdentity.Read();
        if(mode.Contains("physical"))SetProcessDpiAwarenessContext((nint)(-4));
        using var window=new PlaybackTestWindow.MessageWindow(mode.StartsWith("vfg",StringComparison.Ordinal));
        if(mode.Contains("physical"))window.Resize(3840,2160);
        (int X,int Y,int Width,int Height)? secondary=mode.Contains("secondary")?window.MoveToSecondary():null;
        if(!mode.StartsWith("vfg",StringComparison.Ordinal))window.Resize(2560,1440);
        var connected=WindowsDisplayAdapter.ForWindow(window.Handle);
        if(connected?.Vendor!=0x10de)throw new InvalidOperationException("NVIDIA benchmark must run on a display physically connected to NVIDIA");
        var adapter=connected.Name;
        var vfg=mode.StartsWith("vfg",StringComparison.Ordinal);
        var multiplier=mode.Length>3&&int.TryParse(mode.AsSpan(3,1),out var requested)?FrameInterpolationSelection.ClampMultiplier(requested):2;
        var profile=Stopwatch.StartNew();if(vfg)NvidiaPlaybackProfile.PrepareVfg(Environment.ProcessPath!);else NvidiaPlaybackProfile.PrepareVfg(Environment.ProcessPath!);profile.Stop();
        var preparation=Stopwatch.StartNew();if(mode=="prepared")MpvPlayerController.PrepareVfgRuntime(Environment.ProcessPath!);preparation.Stop();
        var presentation=mode switch
        {
            "fifo"=>new VideoPresentationOptions("audio",2),
            "fifo3" or "vfg-fifo3"=>new VideoPresentationOptions("audio",3),
            "vfg-fifo1"=>new VideoPresentationOptions("audio",1),
            "prepared"=>new VideoPresentationOptions("audio",2),
            "core-prepared"=>new VideoPresentationOptions("audio",2),
            "media-prepared"=>new VideoPresentationOptions("audio",2),
            "mailbox"=>new VideoPresentationOptions("audio",2),
            "display"=>new VideoPresentationOptions("display-resample",2),
            _=>vfg?new VideoPresentationOptions("audio",mode.Contains("high")?1:2):null
        };
        if(mode.Contains("queue2"))presentation=new("audio",2);
        if(mode.Contains("queue3"))presentation=new("audio",3);
        if(mode.Contains("queue1"))presentation=new("audio",1);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var item=new MediaItem{Id="presentation-benchmark",Title="Presentation benchmark",Path=Path.GetFullPath(path),OriginalLanguage="en"};
        var enableVsr=!mode.Contains("novsr");var enableHdr=!mode.Contains("nohdr");
        var options=new PlaybackOptions(RenderBackend.D3D11,GpuAdapter:adapter,Volume:0,StartSeconds:120,
            AudioLanguage:mode.Contains("auto-language")?"auto":"en,eng",SubtitleLanguage:mode.Contains("auto-language")?"auto":"en,eng",Subtitles:!mode.Contains("nosub"),HdrOutput:mode.Contains("pq")?"pq":"srgb",OutputWidth:2560,OutputHeight:1440,
            SuperResolutionMode:enableVsr?VideoEnhancementMode.Automatic:VideoEnhancementMode.Disabled,RtxHdrMode:enableHdr?VideoEnhancementMode.Automatic:VideoEnhancementMode.Disabled,Presentation:presentation,DisplayHdrEnabled:true,
            UseGpuNext:vfg&&!mode.Contains("d3d11"),NvidiaVfg:vfg,FrameMultiplier:multiplier,VfgQuality:mode.Contains("medium")?"medium":mode.Contains("high")?"high":"low",TrueHdrBeforeInterpolation:!mode.Contains("legacyhdr"),NvidiaSdk:true);
        if(mode is "core-prepared" or "vfg-core-prepared")
        {
            preparation.Restart();await player.PrepareAsync(options);preparation.Stop();
            if(player.Snapshot.State!=PlaybackState.Closed||player.Snapshot.Position!=TimeSpan.Zero||player.AudioTracks.Count!=0)
                throw new Exception("Empty core preparation must not start a media session");
        }
        if(mode is "media-prepared" or "vfg-media-prepared")
        {
            preparation.Restart();await player.PreloadAsync(item,options);preparation.Stop();
            await Task.Delay(200);var position=double.Parse(player.Read("time-pos")!,System.Globalization.CultureInfo.InvariantCulture);await Task.Delay(700);
            if(player.Read("pause")!="yes"||double.Parse(player.Read("volume")!,System.Globalization.CultureInfo.InvariantCulture)!=0||Math.Abs(double.Parse(player.Read("time-pos")!,System.Globalization.CultureInfo.InvariantCulture)-position)>.01)
                throw new Exception("Candidate preload played media or audio before opening");
        }
        var opening=Stopwatch.StartNew();
        await player.OpenAsync(item,options);
        opening.Stop();
        if(mode.Contains("api-compare"))
        {
            await player.SetAsync("scale","bilinear");await player.SetAsync("cscale","bilinear");await player.SetAsync("dscale","bilinear");
        }
        if(mode.Contains("clock"))await player.SetAsync("vf",$"@winfuse_vfg:vfg=multiplier={multiplier}:quality={options.VfgQuality}"+(enableHdr?":truehdr=yes":"")+":deadline=yes");
        // Diagnostic: consume every requested phase, rather than assuming a
        // budget-limited run measures the throughput of the requested factor.
        if(mode.Contains("deadline-off"))await player.SetAsync("vf",$"@winfuse_vfg:vfg=multiplier={multiplier}:quality={options.VfgQuality}"+(enableHdr?":truehdr=yes":"")+":deadline=no");
        if(mode.Contains("noaudio"))await player.SelectAudioAsync("no");
        if(mode.Contains("half-speed"))await player.SetSpeedAsync(.5);
        var warmup=Stopwatch.StartNew();await player.PlayAsync();await Task.Delay(2500);
        double LivePosition()=>double.Parse(player.Read("time-pos")??"0",System.Globalization.CultureInfo.InvariantCulture);
        // Audio-track reconfiguration and High model warmup can outlast a
        // fixed delay. Keep their drop count, then measure an advancing clock.
        while(LivePosition()<120+(mode.Contains("half-speed")?.5:1)&&warmup.Elapsed.TotalSeconds<15)await Task.Delay(50);
        warmup.Stop();
        var begin=LivePosition();var drops=player.Read("frame-drop-count");
        var initialVfgMetadata=player.Read("vf-metadata/winfuse_vfg");
        using var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;
        await File.WriteAllTextAsync(report+".ready",Environment.ProcessId.ToString());
        var steady=Stopwatch.StartNew();await Task.Delay(22000);steady.Stop();
        var end=LivePosition();process.Refresh();
        var finalVfgMetadata=player.Read("vf-metadata/winfuse_vfg");
        static ulong Counter(string? json,string name)
        {
            try{using var document=JsonDocument.Parse(json??"{}");return document.RootElement.TryGetProperty(name,out var value)&&ulong.TryParse(value.ToString(),out var count)?count:0;}
            catch(JsonException){return 0;}
        }
        var initialPairs=Counter(initialVfgMetadata,"pairs");var finalPairs=Counter(finalVfgMetadata,"pairs");
        var initialGenerated=Counter(initialVfgMetadata,"generated");var finalGenerated=Counter(finalVfgMetadata,"generated");
        var generatedPerPair=finalPairs>initialPairs&&finalGenerated>=initialGenerated?(finalGenerated-initialGenerated)/(double)(finalPairs-initialPairs):0;
        var targetMultiplierSatisfied=vfg&&generatedPerPair>=.99*(multiplier-1);
        var data=new {mode,runtimeSha256,quality=options.VfgQuality,secondary=secondary is {} area?new{area.X,area.Y,area.Width,area.Height}:null,presentation,profileMilliseconds=profile.Elapsed.TotalMilliseconds,preparationMilliseconds=preparation.Elapsed.TotalMilliseconds,reusedCore=player.LastOpenReusedCore,reusedMedia=player.LastOpenReusedMedia,openingMilliseconds=opening.Elapsed.TotalMilliseconds,openingPhases=player.OpenTimings,
            connected,sourceFps=player.Read("container-fps"),displayHz=player.Read("display-fps"),sync=player.Read("video-sync"),syncActive=player.Read("display-sync-active"),
            begin,end,wallSeconds=steady.Elapsed.TotalSeconds,warmupMilliseconds=warmup.Elapsed.TotalMilliseconds,warmupVoDrops=drops,initialDrops=drops,finalDrops=player.Read("frame-drop-count"),decoderDrops=player.Read("decoder-frame-drop-count"),
            driverLoaded=player.NvidiaSdkRequested,vfgGenerated=player.VfgGeneratedFrames,vrr=player.VariableRefresh,adapterVerified=player.GpuAdapterVerified,vsrFrames=player.RtxSdkVsrFrames,hdrFrames=player.RtxSdkHdrFrames,
            vsrAccepted=player.DriverSuperResolutionAccepted,hdrAccepted=player.DriverHdrAccepted,sourceHdrFrames=player.SourceTrueHdrFrames,skippedInterpolationFrames=player.VfgSkippedFrames,speed=player.Snapshot.Speed,sdkError=player.RtxSdkFailure,
            vfgMetadata=finalVfgMetadata,initialVfgMetadata,generatedPerPair,targetMultiplierSatisfied,observedDiagnostics=player.ObservedDiagnostics,avSync=player.Read("avsync"),mistimed=player.Read("mistimed-frame-count"),
            cpuCorePercent=(process.TotalProcessorTime-cpu).TotalSeconds/steady.Elapsed.TotalSeconds*100,privateMiB=process.PrivateMemorySize64/1048576.0,
            outputWidth=player.Read("osd-dimensions/w"),outputHeight=player.Read("osd-dimensions/h"),decoder=player.Decoder,vo=player.VideoOutput,api=player.Read("gpu-api"),
            filters=player.Read("vf"),interpolationFailure=player.MotionInterpolationFailure,enhancements=player.Enhancements,sourceGamma=player.Read("video-dec-params/gamma"),enhancementDiagnostics=player.EnhancementDiagnostics};
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(data));
        if(mode.Contains("core-prepared")&&!data.reusedCore)throw new Exception("Prepared core was not reused");
        if(mode.Contains("media-prepared")&&!data.reusedMedia)throw new Exception("Prepared media was not reused");
        if(mode.Contains("require-target")&&!targetMultiplierSatisfied)throw new Exception("The requested multiplier target was not actually generated");
        if((vfg?data.vfgGenerated<100:!data.driverLoaded)||!data.adapterVerified||(enableVsr&&!data.vsrAccepted)||(enableHdr&&!data.hdrAccepted)||data.sdkError!=null||end-begin<20*data.speed||data.initialDrops!=data.finalDrops||data.decoderDrops!="0")
            throw new Exception("Combined presentation benchmark did not exercise all three features successfully");
    }
    [DllImport("user32.dll")]private static extern bool SetProcessDpiAwarenessContext(nint context);
}
