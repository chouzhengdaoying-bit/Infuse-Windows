namespace Luma.Core;

public static class MotionInterpolationPolicy
{
    public static readonly string[] Choices = ["自动", "开启", "关闭"];
    public static bool IsAmd(string? name) => name?.Contains("AMD", StringComparison.OrdinalIgnoreCase) == true || name?.Contains("Radeon", StringComparison.OrdinalIgnoreCase) == true;
    public static bool Eligible(VideoEnhancementMode mode, double fps, int width, int height) =>
        mode != VideoEnhancementMode.Disabled && fps > 0 && width > 0 && height > 0 && Math.Max(width,height) <= 4096 && Math.Min(width,height) <= 2160 &&
        (mode == VideoEnhancementMode.Enabled || fps < 50);
    public static string? Adapter(VideoEnhancementMode mode, double fps, IReadOnlyList<GpuAdapter> adapters) =>
        (mode != VideoEnhancementMode.Disabled && (mode == VideoEnhancementMode.Enabled || fps < 50)
            ? adapters.FirstOrDefault(x => x.DeviceId.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) && GpuAdapterRules.IsPhysical(x))?.Name : null)
        ?? adapters.FirstOrDefault(x => x.IsNvidia)?.Name;
    // Small inputs need native search. 4K needs the super hierarchy; high/performance
    // produced duplicate frames while super/performance retains actual intermediate images.
    public const string Filter = "format=d3d11,@winfuse_frc:amf_frc=profile=high:mv-search=native:future-frame=yes:fallback=no";
    // This fixed native/future-frame configuration buffers two source frames.
    // Retiming is essential: the moving test pattern otherwise trails its PTS by 2/fps.
    // setpts passes D3D11 surfaces through without downloading or copying their pixels.
    public static string FilterFor(double fps,int width=0,int height=0)=>
        (Math.Min(width,height)>=1440?"format=d3d11,@winfuse_frc:amf_frc=profile=super:mv-search=performance:future-frame=yes:fallback=no":Filter)+
        ",@winfuse_frc_pts:lavfi=[setpts=PTS-"+(2/fps).ToString("R",System.Globalization.CultureInfo.InvariantCulture)+"/TB]";
}
