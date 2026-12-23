using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Luma.App;

// Use live brushes so a system appearance change also recolors the active
// popup and its retained parent, without replacing focus, playback or layout.
internal static class PlayerPalette
{
    internal static readonly SolidColorBrush Ink = new();
    internal static readonly SolidColorBrush Secondary = new();
    internal static readonly SolidColorBrush Symbol = new();
    internal static readonly SolidColorBrush Separator = new();
    internal static readonly SolidColorBrush Track = new();
    internal static readonly SolidColorBrush SwitchOff = new();
    internal static readonly SolidColorBrush Warning = new();
    internal static readonly SolidColorBrush Accent = new();
    internal static readonly SolidColorBrush Video = UiTheme.Raw("#FFFFFF");
    internal static readonly SolidColorBrush VideoDim = UiTheme.Raw("#E6FFFFFF");

    internal static void Update(bool dark,Color accent)
    {
        Ink.Color=UiTheme.Color(dark?"#FFFFFF":"#111216");
        Secondary.Color=UiTheme.Color(dark?"#E3E4E9":"#303139");
        Symbol.Color=UiTheme.Color(dark?"#E1E3E7":"#24252B");
        Separator.Color=UiTheme.Color(dark?"#30FFFFFF":"#27000000");
        Track.Color=UiTheme.Color(dark?"#45FFFFFF":"#4510141A");
        SwitchOff.Color=UiTheme.Color(dark?"#55555C":"#9C9DA3");
        Warning.Color=UiTheme.Color(dark?"#FFD6A0":"#682900");
        Accent.Color=ReadableAccent(accent,dark);
    }

    // Keep the chosen hue. The foreground sits on a translucent surface, so
    // an orange intended for solid fills may need a lighter or darker shade.
    private static Color ReadableAccent(Color color,bool dark)
    {
        static double Linear(byte value)
        {
            var v=value/255d;
            return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);
        }
        static double Luminance(Color c)=>.2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);
        for(var step=0;step<=32;step++)
        {
            byte Adjust(byte value)=>(byte)Math.Round(value+((dark?255:0)-value)*(step/32d));
            var next=Color.FromArgb(255,Adjust(color.R),Adjust(color.G),Adjust(color.B));
            if(dark?Luminance(next)>=.53:Luminance(next)<=.092)return next;
        }
        return dark?Microsoft.UI.Colors.White:Microsoft.UI.Colors.Black;
    }
}
