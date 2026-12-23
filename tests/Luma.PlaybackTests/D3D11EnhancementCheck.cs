using Luma.Core;
using Luma.Infrastructure;
using System.Runtime.InteropServices;
using System.Text.Json;
internal static class D3D11EnhancementCheck
{
    internal static async Task RunAsync(string sdr,string hdr,string report)
    {
        SetProcessDpiAwarenessContext((nint)(-4));
        using var window=new PlaybackTestWindow.MessageWindow(true);window.Resize(3840,2160);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        var route=window.MoveToGpu(adapter,3840,2160);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var options=new PlaybackOptions(RenderBackend.D3D11,NvidiaSdk:true,GpuAdapter:adapter,GpuLuid:route.Luid,Volume:0,StartSeconds:120,
            DisplayHdrEnabled:true,HdrOutput:"pq",SuperResolutionMode:VideoEnhancementMode.Enabled,RtxHdrMode:VideoEnhancementMode.Automatic,Presentation:new("audio",1));
        var item=new MediaItem{Id="d3d-enhancement",Title="D3D11 enhancement check",Path=Path.GetFullPath(sdr)};
        var rows=new List<object>();
        void Assert(bool value,string message){if(!value)throw new Exception(message+"; vf="+player.Read("vf")+"; meta="+player.Read("vf-metadata/winfuse_vfg")+"; pos="+player.Read("time-pos")+"; vsr="+player.RtxSdkVsrFrames+"; hdr="+player.SourceTrueHdrFrames+"; generated="+player.VfgGeneratedFrames+"; "+player.RtxSdkFailure+" / "+player.MotionInterpolationFailure);}
        async Task Wait(Func<bool> ready){for(int i=0;i<200&&!ready();i++)await Task.Delay(25);Assert(ready(),"Enhancement did not become active");}
        void Record(string phase)=>rows.Add(new{phase,vo=player.VideoOutput,decoder=player.Decoder,api=player.Read("gpu-api"),filters=player.Read("vf"),vsr=player.RtxSdkVsrFrames,hdr=player.SourceTrueHdrFrames,generated=player.VfgGeneratedFrames,position=player.Snapshot.Position.TotalSeconds});
        await player.OpenAsync(item,options);await player.PlayAsync();await Wait(()=>player.SourceTrueHdrFrames>12&&player.DriverSuperResolutionAccepted&&player.DriverHdrAccepted);
        Assert(player.Decoder=="nvdec"&&player.Read("gpu-api")=="d3d11"&&player.Read("vf")?.Contains("multiplier=1")==true&&player.VfgGeneratedFrames==0,"Standalone TrueHDR loaded interpolation or used a different renderer");Record("standalone");
        await player.PauseAsync();var paused=player.Snapshot.Position;await Task.Delay(300);
        Assert(Math.Abs((player.Snapshot.Position-paused).TotalSeconds)<.1,"Standalone pause advanced");await player.PlayAsync();
        await player.ConfigureVfgAsync(true,3,"high");await Wait(()=>player.VfgGeneratedFrames>24&&player.DriverHdrAccepted);Record("High3");
        bool PassThrough()
        {
            using var metadata=JsonDocument.Parse(player.Read("vf-metadata/winfuse_vfg")??"{}");
            return metadata.RootElement.TryGetProperty("speed-passthrough",out var flag)&&flag.GetString()=="yes";
        }
        var filtersBefore=player.Read("vf");
        await player.SetSpeedAsync(2);
        await Wait(()=>PassThrough()&&!player.MotionInterpolationActive&&player.DriverHdrAccepted);
        ulong Generated()
        {
            using var metadata=JsonDocument.Parse(player.Read("vf-metadata/winfuse_vfg")??"{}");
            return ulong.Parse(metadata.RootElement.GetProperty("generated").ToString());
        }
        var generatedAtSpeed=Generated();
        var convertedAtSpeed=player.SourceTrueHdrFrames;
        await Wait(()=>player.SourceTrueHdrFrames>=convertedAtSpeed+10);
        Assert(generatedAtSpeed>0&&generatedAtSpeed==Generated()&&player.Read("vf")==filtersBefore,
            "Fast playback did not suspend generation while retaining the model");
        Record("speed2");
        await player.SetSpeedAsync(1);await Wait(()=>!PassThrough()&&player.Read("vf")==filtersBefore&&player.VfgGeneratedFrames>generatedAtSpeed+12&&player.DriverHdrAccepted);Record("speed1");
        await player.ConfigureVfgAsync(false);await Wait(()=>player.Read("vf")?.Contains("multiplier=1")==true&&player.DriverHdrAccepted);Record("interpolationOff");
        await player.PauseAsync();await Task.Delay(300);var beforeCapture=NativeVsrFrames();
        for(int i=0;i<4;i++)player.CaptureFrame(640,reducedReadback:true);
        Console.WriteLine($"Light captures: SDK VSR before={beforeCapture}, after={NativeVsrFrames()}");
        Assert(NativeVsrFrames()==beforeCapture,"Reduced glass capture invoked SDK VSR");
        player.CaptureFrame(640,reducedReadback:false);
        Assert(NativeVsrFrames()>beforeCapture,"Full quality screenshot bypassed SDK VSR");
        Record("lightCaptureBypass");await player.PlayAsync();
        await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Enabled,VideoEnhancementMode.Disabled,true);
        await Wait(()=>player.SourceTrueHdrFrames==0&&!player.DriverHdrAccepted&&player.DriverSuperResolutionAccepted);Record("HdrOff");
        await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Enabled,VideoEnhancementMode.Automatic,true,false);await Task.Delay(200);
        Assert(!player.Enhancements.RtxHdr&&player.SourceTrueHdrFrames==0,"Auto HDR enabled on an SDR display");
        await player.ConfigureEnhancementsAsync(VideoEnhancementMode.Enabled,VideoEnhancementMode.Enabled,true,false);
        await Wait(()=>player.SourceTrueHdrFrames>8&&player.DriverHdrAccepted);Record("manualHdr");
        await player.CloseAsync();await player.OpenAsync(item with{Path=Path.GetFullPath(hdr)},options);await player.PlayAsync();
        await Wait(()=>player.RtxSdkVsrFrames>8&&player.DriverSuperResolutionAccepted);
        Assert(player.SourceTrueHdrFrames==0&&!player.DriverHdrAccepted&&player.Read("gpu-api")=="d3d11","Native HDR was converted or same-size VSR bypassed");Record("nativeHdrSameSizeVsr");
        await player.CloseAsync();await File.WriteAllTextAsync(report,JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS D3D11/NVDEC standalone TrueHDR, High3, pause, 2x speed, interpolation/HDR toggles and native HDR same-size SDK VSR");
    }
    [DllImport("user32.dll")]private static extern bool SetProcessDpiAwarenessContext(nint value);
    [StructLayout(LayoutKind.Sequential)]private struct SdkStatus{public uint Size,Active,Error,Reserved;public ulong Vsr,Hdr;}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int ReadSdk(ref SdkStatus value);
    private static ulong NativeVsrFrames(){var value=new SdkStatus{Size=(uint)Marshal.SizeOf<SdkStatus>()};var module=GetModuleHandle("winfuse-rtx.dll");if(module==0)throw new Exception("SDK module not loaded");var read=Marshal.GetDelegateForFunctionPointer<ReadSdk>(NativeLibrary.GetExport(module,"WinfuseRtxGetStatus"));if(read(ref value)!=1)throw new Exception("SDK status unavailable");return value.Vsr;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]private static extern nint GetModuleHandle(string name);
}
