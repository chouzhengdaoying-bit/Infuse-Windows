using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class RtxSdkCheck
{
    public static async Task RunAsync(string path,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow();window.Resize(2560,1440);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        NvidiaPlaybackProfile.PrepareVfg(Environment.ProcessPath!);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var records=new List<object>();
        var media=new MediaItem{Id="rtx-sdk-check",Title="RTX SDK check",Path=Path.GetFullPath(path),OriginalLanguage="en"};
        for(int cycle=0;cycle<3;cycle++)
        {
            await player.OpenAsync(media,new(RenderBackend.D3D11,NvidiaSdk:true,GpuAdapter:adapter,Volume:0,StartSeconds:120,AudioLanguage:"en",SubtitleLanguage:"en",SuperResolutionMode:VideoEnhancementMode.Automatic,RtxHdrMode:VideoEnhancementMode.Automatic));
            await player.PlayAsync();await Task.Delay(cycle==0?12000:2500);
            Assert(player.NvidiaSdkRequested&&player.GpuAdapterVerified,"Smooth Motion driver/device unavailable");
            Assert(player.RtxSdkFailure==null,"SDK error: "+player.RtxSdkFailure);
            Assert(player.DriverSuperResolutionAccepted==player.Enhancements.SuperResolution&&player.DriverHdrAccepted==player.Enhancements.RtxHdr,"Automatic SDK enhancements disagree with source policy");
            if(cycle==0)
            {
                var automatic=new{player.Enhancements,vsr=player.RtxSdkVsrFrames,hdr=player.RtxSdkHdrFrames};
                await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Disabled,true);await Task.Delay(700);
                var offVsr=player.RtxSdkVsrFrames;var offHdr=player.RtxSdkHdrFrames;await Task.Delay(700);
                Assert(!player.DriverSuperResolutionAccepted&&!player.DriverHdrAccepted&&offVsr==player.RtxSdkVsrFrames&&offHdr==player.RtxSdkHdrFrames,"Disabled SDK continues processing");
                await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Enabled,VideoEnhancementMode.Disabled,true);
                for(int i=0;i<60&&!player.DriverSuperResolutionAccepted&&player.RtxSdkFailure==null;i++)await Task.Delay(100);
                Assert(player.DriverSuperResolutionAccepted&&!player.DriverHdrAccepted,$"VSR-only setting failed: {player.RtxSdkFailure}, vsr={player.RtxSdkVsrFrames}, hdr={player.RtxSdkHdrFrames}");
                var sourceHdr=VideoEnhancementPolicy.IsHdr(player.Read("video-dec-params/gamma"));
                await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Disabled,VideoEnhancementMode.Enabled,true);
                for(int i=0;i<60&&player.DriverHdrAccepted!=(sourceHdr!=true)&&player.RtxSdkFailure==null;i++)await Task.Delay(100);
                Assert(!player.DriverSuperResolutionAccepted&&player.DriverHdrAccepted==(sourceHdr!=true),"HDR-only setting failed or native HDR was converted");
                await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Enabled,VideoEnhancementMode.Enabled,true);await Task.Delay(1500);
                Assert(player.DriverSuperResolutionAccepted&&player.DriverHdrAccepted==(sourceHdr!=true),"Combined setting failed");
                await player.PauseAsync();await Task.Delay(200);
                foreach(var time in new[]{300,600,900})
                {
                    var revision=player.PlaybackRestarts;await player.SeekAsync(TimeSpan.FromSeconds(time));
                    for(int n=0;n<400&&(player.IsSeeking||player.PlaybackRestarts<=revision);n++)await Task.Delay(10);
                    Assert(!player.IsSeeking&&player.PlaybackRestarts>revision,"SDK seek did not present");
                    Assert(player.CaptureFrame(320).Bgra.Any(x=>x!=0),"SDK seek image blank");
                }
                window.Resize(960,540);await player.PlayAsync();await Task.Delay(700);window.Resize(2560,1440);await Task.Delay(700);
                Assert(player.RtxSdkFailure==null,"SDK resize error");records.Add(new{cycle,automatic,toggleSeekResize=true});
            }
            var close=Stopwatch.StartNew();await player.CloseAsync().WaitAsync(TimeSpan.FromSeconds(10));
            records.Add(new{cycle,closeMs=close.Elapsed.TotalMilliseconds,privateMiB=Process.GetCurrentProcess().PrivateMemorySize64/1048576.0});
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(records,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine("PASS RTX SDK automatic policy, independent switches, seek, resize and three reopen/close cycles");
    }
    private static void Assert(bool pass,string message){if(!pass)throw new Exception(message);}
}
