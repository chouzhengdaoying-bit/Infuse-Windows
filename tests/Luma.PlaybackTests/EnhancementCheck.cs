using System.Diagnostics;
using System.Text.Json;
using Luma.Core;
using Luma.Infrastructure;
using Luma.App;

internal static class EnhancementCheck
{
    public static async Task RunAsync(string path,string reportPath)
    {
        using var host=new NativeVideoHost(0);host.Resize(0,0,640,360);host.Show(false);
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        var item=new MediaItem{Id="enhancement-check",Title="enhancement-check",Path=Path.GetFullPath(path)};
        await player.OpenAsync(item,new(RenderBackend.D3D11,Volume:0,StartSeconds:120,Composition:true,HdrOutput:"srgb",GpuAdapter:"NVIDIA GeForce RTX 4060 Laptop GPU",SuperResolutionMode:VideoEnhancementMode.Automatic,RtxHdrMode:VideoEnhancementMode.Automatic));
        await player.PlayAsync();await Task.Delay(1200);await player.PauseAsync();await Task.Delay(300);
        var width=int.Parse(player.Read("video-dec-params/w")!);var height=int.Parse(player.Read("video-dec-params/h")!);var gamma=player.Read("video-dec-params/gamma");
        var expected=VideoEnhancementPolicy.Resolve(VideoEnhancementMode.Automatic,VideoEnhancementMode.Automatic,true,width,height,VideoEnhancementPolicy.IsHdr(gamma),1280,720);
        if(player.Enhancements!=expected)throw new Exception("Runtime automatic enhancement differs from real decoded source");
        var automatic=new{width,height,gamma,decision=player.Enhancements,filter=player.Read("vf"),outputWidth=player.Read("video-out-params/w"),outputGamma=player.Read("video-out-params/gamma"),driverVsrAccepted=player.DriverSuperResolutionAccepted,driverHdrAccepted=player.DriverHdrAccepted,driverMessages=player.EnhancementDiagnostics};
        await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Enabled,VideoEnhancementMode.Enabled,true);await player.PlayAsync();
        for(int i=0;i<60&&(!player.DriverSuperResolutionAccepted||player.Enhancements.RtxHdr&&!player.DriverHdrAccepted);i++)await Task.Delay(100);
        if(!player.DriverSuperResolutionAccepted||player.Enhancements.RtxHdr&&!player.DriverHdrAccepted)throw new Exception("D3D11 enhancement driver acceptance failed");
        var manual=new{vsr=player.DriverSuperResolutionAccepted,hdr=player.DriverHdrAccepted,player.Enhancements};await player.PauseAsync();
        await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Disabled,true);await Task.Delay(300);
        if(player.Enhancements.Filter!=""||player.Read("vf") is {} filters&&filters!=""&&filters!="[]")throw new Exception("Disabling enhancements did not remove the filter");
        using var process=Process.GetCurrentProcess();var frames=new List<object>();
        var temporary=Path.Combine(Path.GetTempPath(),"Winfuse-frame-benchmark-"+Guid.NewGuid().ToString("N")+".jpg");
        try
        {
            for(int i=0;i<3;i++)
            {
                var cpu=process.TotalProcessorTime;var timer=Stopwatch.StartNew();await player.ScreenshotAsync(temporary);timer.Stop();
                frames.Add(new{method="JPEG",wallMilliseconds=timer.Elapsed.TotalMilliseconds,cpuMilliseconds=(process.TotalProcessorTime-cpu).TotalMilliseconds,bytes=new FileInfo(temporary).Length});
                cpu=process.TotalProcessorTime;timer.Restart();var frame=player.CaptureFrame(480);timer.Stop();
                if(frame.Width>480||frame.Height>480||frame.Bgra.Length!=frame.Width*frame.Height*4||frame.Bgra.Where((_,index)=>index%4==3).Any(alpha=>alpha!=255))throw new Exception("Reduced raw frame is invalid");
                frames.Add(new{method="raw480",wallMilliseconds=timer.Elapsed.TotalMilliseconds,cpuMilliseconds=(process.TotalProcessorTime-cpu).TotalMilliseconds,bytes=frame.Bgra.Length});
            }
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
        var report=JsonSerializer.Serialize(new{automatic,manual,frames},new JsonSerializerOptions{WriteIndented=true});await File.WriteAllTextAsync(reportPath,report);Console.WriteLine(report);
    }
}
