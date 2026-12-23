using System.Globalization;
namespace Luma.Core;

public enum VideoEnhancementMode { Automatic, Enabled, Disabled }
public record VideoEnhancementDecision(bool SuperResolution,bool RtxHdr,double Scale)
{
    // TrueHDR uses the VFX SDK. This D3D11 VSR filter does not call
    // the retired RTX Video HDR implementation.
    public string Filter => !SuperResolution?"":"d3d11vpp=scaling-mode=nvidia:scale="+
        Scale.ToString("0.####",CultureInfo.InvariantCulture);
}
public static class VideoEnhancementPolicy
{
    public static readonly string[] Choices=["自动","开启","关闭"];
    public static VideoEnhancementMode Mode(string value)=>value switch{"开启"=>VideoEnhancementMode.Enabled,"关闭"=>VideoEnhancementMode.Disabled,_=>VideoEnhancementMode.Automatic};
    public static bool? IsHdr(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        var text=value.ToLowerInvariant();
        if(text.Contains("hdr")||text.Contains("dolby vision")||text.Contains("dovi")||text.Contains("pq")||text.Contains("2084")||text.Contains("hlg"))return true;
        if(text.Contains("sdr")||text.Contains("1886")||text.Contains("709")||text.Contains("srgb")||text.Contains("gamma")||text.Contains("linear"))return false;
        return null;
    }
    public static VideoEnhancementDecision Resolve(VideoEnhancementMode vsr,VideoEnhancementMode hdr,bool nvidia,int width,int height,bool? sourceHdr,int outputWidth=0,int outputHeight=0,bool displayHdrEnabled=false)
    {
        var knownSize=width>0&&height>0;
        var below4k=knownSize&&Math.Max(width,height)<3840&&Math.Min(width,height)<2160;
        var superResolution=nvidia&&(vsr==VideoEnhancementMode.Enabled||vsr==VideoEnhancementMode.Automatic&&below4k);
        // Native HDR is never sent through SDR-to-HDR conversion, even in manual mode.
        var rtxHdr=nvidia&&sourceHdr!=true&&(hdr==VideoEnhancementMode.Enabled||hdr==VideoEnhancementMode.Automatic&&sourceHdr==false&&displayHdrEnabled);
        // Cap the intermediate surface at 4K instead of multiplying every source by two.
        var scale=superResolution&&knownSize?Math.Clamp(Math.Min(3840.0/Math.Max(width,height),2160.0/Math.Min(width,height)),1,2):superResolution?2:1;
        if(superResolution&&knownSize&&outputWidth>0&&outputHeight>0)
            scale=Math.Min(scale,Math.Clamp(Math.Min(outputWidth/(double)width,outputHeight/(double)height),1,2));
        // d3d11vpp bypasses identical input/output surfaces; a tiny scale change keeps VSR active.
        if(superResolution&&scale==1)scale=1.001;
        return new(superResolution,rtxHdr,scale);
    }
}
