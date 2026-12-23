using Luma.Core;
namespace Luma.Infrastructure;
public sealed partial class MpvPlayerController
{
    public bool AmdSdkRequested{get;private set;}
    public bool AmdSuperResolutionActive{get;private set;}
    public bool AmdHdrActive{get;private set;}
    public ulong AmdSuperResolutionFrames{get;private set;}
    public ulong AmdHdrFrames{get;private set;}
    public string? AmdSdkFailure{get;private set;}
    public Task ConfigureAmdEnhancementsAsync(VideoEnhancementMode sr,VideoEnhancementMode hdr,bool displayHdr)
    {
        lock(gate)
        {
            if(handle==0||!AmdSdkRequested)return Task.CompletedTask;
            Check(mpv_set_property_string(handle,"glsl-shader-opts",AmdVideoSdk.Options(sr,hdr,displayHdr)),"AMD AMF enhancement settings");
        }
        return Task.CompletedTask;
    }
    private void ReadAmdSdkStatusLocked()
    {
        var status=AmdVideoSdk.Read();AmdSuperResolutionFrames=status.SrFrames;AmdHdrFrames=status.HdrFrames;
        AmdSuperResolutionActive=(status.Active&1)!=0&&status.SrFrames>0;AmdHdrActive=(status.Active&2)!=0&&status.HdrFrames>0;
        if(status.Error!=0)AmdSdkFailure=$"AMD AMF unavailable (0x{status.Error:X8}); original rendering retained.";
    }
}
