namespace Luma.Core;
public record FrameInterpolationDecision(string? Adapter,VideoEnhancementMode AmdMode,bool NvidiaVfg=false);
public static class FrameInterpolationSelection
{
    public const int MaximumMultiplier=3;
    public static int ClampMultiplier(int value)=>Math.Clamp(value,2,MaximumMultiplier);
    public static readonly string[] Choices=["自动","关闭","NVIDIA VFG","AMD 插帧"];
    public static string Normalize(string choice)=>choice=="NVIDIA Smooth Motion"?"NVIDIA VFG":choice;
    public static FrameInterpolationDecision ResolveForDisplay(string choice,double fps,IReadOnlyList<GpuAdapter> adapters,string? displayAdapter)
    {
        var connected=adapters.FirstOrDefault(x=>GpuAdapterRules.IsPhysical(x)&&string.Equals(x.Name,displayAdapter,StringComparison.OrdinalIgnoreCase));
        // Unknown topology must not silently choose a different vendor's SDK.
        if(connected==null)return new(displayAdapter,VideoEnhancementMode.Disabled,false);
        choice=Normalize(choice);
        if(MotionInterpolationPolicy.IsAmd(connected.Name))
            return new(connected.Name,choice=="关闭"?VideoEnhancementMode.Disabled:choice=="AMD 插帧"?VideoEnhancementMode.Enabled:VideoEnhancementMode.Automatic,false);
        var decision=Resolve(choice,fps,[connected]);
        return decision with{Adapter=connected.Name,AmdMode=VideoEnhancementMode.Disabled,NvidiaVfg=connected.IsNvidia&&decision.NvidiaVfg};
    }
    public static FrameInterpolationDecision Resolve(string choice,double fps,IReadOnlyList<GpuAdapter> adapters)
    {
        var nvidia=adapters.FirstOrDefault(x=>x.IsNvidia&&GpuAdapterRules.IsPhysical(x));
        var supported=nvidia!=null&&(nvidia.Name.Contains("RTX 40",StringComparison.OrdinalIgnoreCase)||nvidia.Name.Contains("RTX 50",StringComparison.OrdinalIgnoreCase));
        choice=Normalize(choice);
        var vfg=choice=="NVIDIA VFG"||choice=="自动"&&supported&&fps>0&&fps<50;
        var amd=choice=="AMD 插帧"?VideoEnhancementMode.Enabled:choice=="自动"&&!vfg?VideoEnhancementMode.Automatic:VideoEnhancementMode.Disabled;
        return new(vfg?nvidia?.Name:MotionInterpolationPolicy.Adapter(amd,fps,adapters),amd,vfg);
    }
}
