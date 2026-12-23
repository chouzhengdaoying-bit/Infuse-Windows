using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

static class MotionInterpolationCheck
{
    private static double N(MpvPlayerController player,string property)=>double.TryParse(player.Read(property),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)?value:0;
    private static async Task<object> PatternAsync(MpvPlayerController player)
    {
        var frames=new List<(double Time,double Center,int Width)>();
        for(var i=0;i<14;i++)
        {
            await player.FrameStepAsync();await Task.Delay(100);
            var frame=player.CaptureFrame(640);var count=0;long sum=0;var min=640;var max=0;
            for(var y=120;y<240;y++)for(var x=0;x<640;x++)if(frame.Bgra[(y*640+x)*4]>190){count++;sum+=x;min=Math.Min(min,x);max=Math.Max(max,x);}
            if(count<6000)throw new Exception("Moving pattern disappeared");
            frames.Add((N(player,"time-pos"),(double)sum/count,max-min+1));
        }
        var measured=frames.Skip(2).ToArray();
        var displacements=measured.Zip(measured.Skip(1),(a,b)=>b.Center-a.Center).ToArray();
        if(displacements.Any(x=>x<2||x>4)||measured.Any(x=>x.Width<88||x.Width>91))throw new Exception("Generated frames are stale, duplicated or blended rather than motion compensated");
        if(measured.Zip(measured.Skip(1),(a,b)=>b.Time-a.Time).Any(x=>Math.Abs(x-1.0/48)>.002))throw new Exception("Interpolated timing is not 48 fps");
        var timestampErrors=measured.Select(x=>Math.Abs(x.Center-(84.5+x.Time*144))/144).ToArray();
        if(timestampErrors.Max()>.006)throw new Exception("Generated image content does not match the playback timestamp");
        return new{frames=measured.Select(x=>new{x.Time,x.Center,x.Width}),minimumMovement=displacements.Min(),maximumMovement=displacements.Max(),maximumImageTimestampErrorSeconds=timestampErrors.Max()};
    }
    public static async Task RunAsync(string mediaPath,string reportPath)
    {
        var fixture=Path.Combine(Path.GetTempPath(),"winfuse-motion-"+Guid.NewGuid().ToString("N")+".y4m");
        try
        {
            await using(var file=File.Create(fixture))
            {
                await file.WriteAsync(System.Text.Encoding.ASCII.GetBytes("YUV4MPEG2 W640 H360 F24:1 Ip A1:1 C420jpeg\n"));
                var plane=new byte[640*360*3/2];
                for(var n=0;n<72;n++)
                {
                    for(var y=0;y<360;y++)for(var x=0;x<640;x++)plane[y*640+x]=(byte)(35+((x/24+y/24)%2)*10);
                    Array.Fill(plane,(byte)128,640*360,640*360/2);
                    for(var y=140;y<220;y++)for(var x=0;x<90;x++)plane[y*640+40+n*6+x]=(byte)(210+(x%9<3?15:0));
                    await file.WriteAsync("FRAME\n"u8.ToArray());await file.WriteAsync(plane);
                }
            }
            using var host=new NativeVideoHost(0);host.Resize(0,0,1280,720);host.Show(false);
            await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
            var options=new PlaybackOptions(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:.5,GpuAdapter:"AMD Radeon(TM) 890M Graphics",OutputWidth:1280,OutputHeight:720,MotionInterpolationMode:VideoEnhancementMode.Automatic,
                AudioDevice:Environment.GetEnvironmentVariable("WINFUSE_QA_RESOURCE_AUDIO_DEVICE")??"auto");
            await player.OpenAsync(new(){Id="pattern",Title="pattern",Path=fixture},options);await player.PlayAsync();await Task.Delay(200);await player.PauseAsync();await Task.Delay(200);
            var pattern=await PatternAsync(player);
            await player.SeekAsync(TimeSpan.FromSeconds(.25));await player.WaitForSeekFiltersAsync();await Task.Delay(250);var afterSeek=await PatternAsync(player);
            await player.ConfigureMotionInterpolationAsync(VideoEnhancementMode.Disabled);await Task.Delay(150);
            var before=N(player,"time-pos");await player.FrameStepAsync();await Task.Delay(200);
            if(Math.Abs(N(player,"time-pos")-before-1.0/24)>.003||player.MotionInterpolationActive)throw new Exception("Disabling interpolation did not restore source frames");
            await player.CloseAsync();
            var media=new MediaItem{Id="real",Title=Path.GetFileName(mediaPath),Path=mediaPath,OriginalLanguage="en"};
            var cpu=Process.GetCurrentProcess().TotalProcessorTime;var watch=Stopwatch.StartNew();
            await player.OpenAsync(media,options with{StartSeconds=120,AudioLanguage="en,eng",SubtitleLanguage="en,eng",SuperResolutionMode=VideoEnhancementMode.Automatic,RtxHdrMode=VideoEnhancementMode.Automatic});
            await player.PlayAsync();await Task.Delay(30000);
            var fps=N(player,"estimated-vf-fps");var source=player.SourceFrameRate;var drops=N(player,"frame-drop-count");
            if(!player.MotionInterpolationActive||Math.Abs(fps-source*2)>1||drops>0)throw new Exception($"Real interpolation failed: {player.MotionInterpolationStatus}, {source:F3} -> {fps:F3}, drops={drops}, {player.MotionInterpolationFailure}");
            if(player.Enhancements.SuperResolution||player.Enhancements.RtxHdr)throw new Exception("NVIDIA filters applied to AMD interpolation device");
            var format=player.Read("video-out-params/hw-pixelformat");var transfer=player.Read("video-out-params/gamma");
            var audio=PlaybackLanguages.Preferred(player.AudioTracks,"en,eng",player.AudioId);
            if(audio!=null&&audio.Id!=player.AudioId)throw new Exception("Original-language audio lost");
            await player.PauseAsync();await Task.Delay(250);var paused=N(player,"time-pos");await Task.Delay(200);if(Math.Abs(N(player,"time-pos")-paused)>.05)throw new Exception("Interpolation pause failed");
            var seek=Stopwatch.StartNew();await player.SeekAsync(TimeSpan.FromSeconds(300));
            for(var i=0;i<50&&(player.IsSeeking||Math.Abs(N(player,"time-pos")-300)>1);i++)await Task.Delay(20);
            seek.Stop();if(Math.Abs(N(player,"time-pos")-300)>1)throw new Exception("Interpolated seek failed");await player.WaitForSeekFiltersAsync();
            var external=fixture+".srt";await File.WriteAllTextAsync(external,"1\n00:04:59,000 --> 00:05:10,000\nInterpolation subtitle check\n");await player.AddSubtitleAsync(external);await Task.Delay(250);File.Delete(external);
            if(player.Read("sub-text")?.Contains("Interpolation subtitle check")!=true)throw new Exception("Subtitle missing after interpolated seek");
            await player.SetSpeedAsync(2);await player.PlayAsync();await Task.Delay(350);
            if(player.Read("vf")?.Contains("amf_frc")==true||N(player,"speed")!=2)throw new Exception("2x speed did not suspend interpolation");
            await player.SetSpeedAsync(1);await Task.Delay(3500);if(!player.MotionInterpolationActive)throw new Exception("Interpolation failed to resume after speed change");
            var status=player.MotionInterpolationStatus;
            await player.SetAsync("vf","format=gray,amf_frc");await Task.Delay(1500);
            if(player.MotionInterpolationFailure==null||player.MotionInterpolationActive||player.Snapshot.State!=PlaybackState.Playing||player.Read("vf")?.Contains("amf_frc")==true)throw new Exception("Failed interpolation filter did not fall back to normal playback");
            var process=Process.GetCurrentProcess();var result=new{version="0.6.7",device=player.GpuAdapter,pattern,afterSeek,real=new{file=Path.GetFileName(mediaPath),sourceFps=source,outputFps=fps,drops,format,transfer,seekMilliseconds=seek.Elapsed.TotalMilliseconds,status,sessionCpuPercent=(process.TotalProcessorTime-cpu).TotalSeconds/watch.Elapsed.TotalSeconds/Environment.ProcessorCount*100,privateMiBAfterFallback=process.PrivateMemorySize64/1048576.0,failureFallback=player.MotionInterpolationStatus},checks=new[]{"actual motion-compensated generated images","48 fps timing","no blend trails","fresh frames after seek","off restores source cadence","real media 2x output without dropped frames","HDR pixel format retained","original audio","external subtitle after seek","temporary 2x speed suspends and restores interpolation","failed filter restores normal playback"}};
            // Closing during queued seeks must not retarget the newly opened file.
            await player.ConfigureMotionInterpolationAsync(VideoEnhancementMode.Automatic);
            var queued=player.SeekAsync(TimeSpan.FromSeconds(600));var queuedAgain=player.SeekAsync(TimeSpan.FromSeconds(900));
            await player.CloseAsync();await player.OpenAsync(media,options with{StartSeconds=30,MotionInterpolationMode=VideoEnhancementMode.Disabled});
            await Task.WhenAll(queued,queuedAgain);await Task.Delay(200);
            if(Math.Abs(N(player,"time-pos")-30)>1||player.Snapshot.State!=PlaybackState.Paused)throw new Exception("Old queued seek changed reopened file");
            var report=JsonSerializer.SerializeToNode(result)!;report["queuedSeekReopen"]=true;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);await File.WriteAllTextAsync(reportPath,report.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine($"PASS AMD hardware interpolation: {source:F3} -> {fps:F3} fps, zero drops, {format}/{transfer}; generated motion, seek, subtitle, speed and off verified. Report: {reportPath}");
        }
        finally{File.Delete(fixture);}
    }
}
