namespace Luma.App;

// One optical material for navigation, toolbars, dialogs and playback. Control
// roles do not change opacity, blur, refraction or contrast adaptation.
internal static class GlassMaterialProfile
{
    internal const float Opacity=.96f;
    internal const float ContactWidth=7;
    internal const double Highlight=.90;
    internal const float Readability=.5f;
    // Readability comes from local backdrop blur, not an almost opaque grey fill.
    // Navigation, popovers and video controls share the same material density.
    internal static byte TintAlpha(double strength)=>(byte)Math.Round(72+40*Math.Clamp(strength,0,1));
    internal static float Blur(double strength,float pressure)=>(float)(18+14*Math.Pow(Math.Clamp(strength,0,1),2))*(1-.9f*Math.Clamp(pressure,0,1));
}
