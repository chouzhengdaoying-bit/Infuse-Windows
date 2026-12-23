namespace Luma.App;

// Shared contact optics and highlight. A reading surface scatters more
// background detail than a compact control, including while a row is held.
internal static class GlassMaterialProfile
{
    // Transparency belongs to the tint. Fading the entire filtered layer
    // would blend the unfiltered page text back over the lens in linear HDR.
    internal const float TintOpacity=.96f;
    internal const float ContactWidth=7;
    internal const double Highlight=.90;
    internal const float Readability=.5f;
    internal const float PanelReadability=.85f;
    internal static byte TintAlpha(double strength,bool panel=false)
    {
        var level=Math.Clamp(strength,0,1);
        return (byte)Math.Round(panel?118+34*level:72+40*level);
    }
    internal static float Blur(double strength,float pressure,bool panel=false)
    {
        var level=(float)Math.Clamp(strength,0,1);
        pressure=Math.Clamp(pressure,0,1);
        return panel?(30+14*level*level)*(1-.08f*pressure)
                    :(float)(18+14*Math.Pow(Math.Clamp(strength,0,1),2))*(1-.9f*pressure);
    }
}
