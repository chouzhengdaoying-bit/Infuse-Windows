using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Composition;
using Windows.UI;
namespace Luma.App;

internal static class UiTheme
{
    private static bool hdrGlassActive;
    internal static bool HdrGlassActive=>hdrGlassActive;
    internal static bool NativeGlassEnabled=>!hdrGlassActive&&(!StartupTrace.LocalQa||Environment.GetEnvironmentVariable("WINFUSE_QA_NO_XAML_GLASS")!="1");
    internal static void SetHdrGlass(bool enabled,bool refresh=true)
    {
        if(hdrGlassActive==enabled)return;hdrGlassActive=enabled;
        if(!refresh)return;
        // The visible FP16 scene owns its material textures. Do not keep a
        // second, hidden XAML composition material alive for every popup.
        // A weak WinRT wrapper can outlive its native XAML peer. Calling
        // GetHashCode on that peer during a GPU switch throws. These are
        // managed brush instances, so identity is the right key.
        glassBrushes.RemoveAll(reference=>!reference.TryGetTarget(out _));
        var brushes=glassHosts.Select(x=>x.Value.Brush).Concat(glassBrushes.Select(x=>x.TryGetTarget(out var brush)?brush:null)).OfType<PlayerGlassBrush>().Distinct<PlayerGlassBrush>(ReferenceEqualityComparer.Instance).ToArray();
        foreach(var brush in brushes)brush.RefreshNativeBacking();
        GlassRimBrush.RefreshDevice();
    }
    internal static void RefreshDisplaySurfaces()
    {
        foreach(var entry in glassHosts)entry.Value.RefreshDisplaySurface();
        GlassRimBrush.RefreshDevice();
    }
    public static bool Dark { get; set; }
    public static FontFamily TextFont { get; } = new("Microsoft YaHei UI");
    public static FontFamily DisplayFont { get; } = new("Microsoft YaHei UI");
    private static readonly Dictionary<string,string> DarkColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#FAFAFA"]="#000000", ["#FFFFFF"]="#101012", ["#F2F2F6"]="#08080A",
        ["#EEEEEF"]="#323238", ["#E5E5E7"]="#34343A", ["#E9E9E9"]="#34343A",
        ["#EDEDED"]="#323238", ["#F4F4F5"]="#25252A", ["#F2F2F3"]="#29292F",
        ["#E7E7E9"]="#38383F", ["#F0F0F2"]="#29292F", ["#F0F0F1"]="#29292F",
        ["#E3E3E6"]="#34343B", ["#DDDDDF"]="#36363D", ["#DEDEE1"]="#36363D",
        ["#DEDEE2"]="#36363D", ["#E9E9ED"]="#36363D", ["#D9D9DE"]="#4B4B55",
        ["#111111"]="#F2F2F5", ["#56565B"]="#BDBDC6", ["#8B8B90"]="#9696A3",
        ["#E5E7EB"]="#2C2D35", ["#B4BAC5"]="#666B7C", ["#D3D3D6"]="#47474F",
        ["#FFF0DC"]="#483120"
    };
    public static string Resolve(string hex) => Dark && DarkColors.TryGetValue(hex,out var value) ? value : !Dark&&hex.Equals("#FAFAFA",StringComparison.OrdinalIgnoreCase)?"#FFFFFF":hex;
    public static string Foreground(string hex) => hex.Equals("#FFFFFF",StringComparison.OrdinalIgnoreCase) ? hex : Resolve(hex);
    public static Color Color(string hex)
    {
        var h=hex.TrimStart('#');var offset=h.Length==8?2:0;
        return Windows.UI.Color.FromArgb(offset==2?Convert.ToByte(h[..2],16):(byte)255,Convert.ToByte(h.Substring(offset,2),16),Convert.ToByte(h.Substring(offset+2,2),16),Convert.ToByte(h.Substring(offset+4,2),16));
    }
    public static SolidColorBrush Raw(string hex) => new(Color(hex));
    public static SolidColorBrush Brush(string hex) => Raw(Resolve(hex));
    public static SolidColorBrush TextBrush(string hex) => Raw(Foreground(hex));
    public static SolidColorBrush AccentSurface(string hex)
    {
        var accent=Color(hex);var page=Page;var amount=Dark?.20:.10;
        return new(Windows.UI.Color.FromArgb(255,(byte)(page.R*(1-amount)+accent.R*amount),(byte)(page.G*(1-amount)+accent.G*amount),(byte)(page.B*(1-amount)+accent.B*amount)));
    }
    public static Color Page => Color(Resolve("#FAFAFA"));
    private static Compositor? glassCompositor;
    private static readonly List<WeakReference<PlayerGlassBrush>> glassBrushes=[];
    public static double GlassStrength { get; private set; } = .65;
    public static void ConfigureGlass(Compositor compositor,double strength)
    {
        glassCompositor=compositor;GlassStrength=Math.Clamp(strength,0,1);
        glassBrushes.RemoveAll(reference=>!reference.TryGetTarget(out _));
        foreach(var reference in glassBrushes)if(reference.TryGetTarget(out var brush))brush.SetStrength(GlassStrength);
    }
    public static Brush Glass(bool panel=false)
    {
        if(glassCompositor==null)return Raw(Dark?"#C8202326":"#C8FFFFFF");
        var brush=new PlayerGlassBrush(glassCompositor,GlassStrength,panel:panel);
        glassBrushes.Add(new(brush));return brush;
    }
    public static void GlassRim(FrameworkElement host,double? strength=null)=>GlassRimBrush.Attach(host,strength);
    public static void KeyboardFocus(Button button)
    {
        button.UseSystemFocusVisuals=false;
        double? original=null;var emphasized=false;
        button.GotFocus+=(_,_)=>
        {
            if(button.FocusState!=FocusState.Keyboard)return;
            original=GlassRimBrush.Strength(button);emphasized=true;
            GlassRim(button,Math.Min(1,(original??.2)+.35));
        };
        button.LostFocus+=(_,_)=>{if(emphasized){GlassRim(button,original??0);emphasized=false;}};
    }
    public static event Action<FrameworkElement,PlayerGlassBrush>? GlassHostCreated;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement,GlassHostBinding> glassHosts=new();
    internal static IEnumerable<(FrameworkElement Host,PlayerGlassBrush Brush)> LoadedGlassHosts => glassHosts.Where(x=>IsGlassHostLoaded(x.Key)).Select(x=>(x.Key,x.Value.Brush));
    internal static bool IsGlassHostLoaded(FrameworkElement host)
    {try{return host.IsLoaded;}catch(ObjectDisposedException){return false;}}
    internal static bool HasUniformGlass(FrameworkElement host)=>glassHosts.TryGetValue(host,out var binding)&&binding.Uniform!=null;
    internal static bool GlassHasRim(FrameworkElement host)=>glassHosts.TryGetValue(host,out var binding)&&binding.HasRim;
    public static void TrackGlass(FrameworkElement host,Brush? background=null,bool rim=true,FrameworkElement? inputHost=null,Color? uniform=null,bool interactive=true)
    {
        background??=host is Border border?border.Background:host is Control control?control.Background:host is Panel panel?panel.Background:null;
        if(background is not PlayerGlassBrush brush)return;
        if(rim)GlassRim(host);
        var binding=glassHosts.GetValue(host,key=>new(key,brush,(element,material)=>GlassHostCreated?.Invoke(element,material)));
        binding.HasRim=rim;
        binding.Update(brush,uniform);
        if(interactive)GlassInteraction.Attach(inputHost??host,brush);
    }
    public static void ApplyGlass(Microsoft.UI.Xaml.Controls.Control control,double radius)
    {
        var brush=Glass();control.Background=brush;control.CornerRadius=new(radius);
        if(control is Button)
        {
            if(!Microsoft.UI.Xaml.Application.Current.Resources.ContainsKey("GlassSurfaceButton"))
                Microsoft.UI.Xaml.Application.Current.Resources["GlassSurfaceButton"]=UiStyles.GlassButton();
            control.Style=(Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["GlassSurfaceButton"];
        }
        control.Shadow=new Microsoft.UI.Xaml.Media.ThemeShadow();control.Translation=new System.Numerics.Vector3(0,0,4);
        if(brush is PlayerGlassBrush material)control.SizeChanged+=(_,_)=>material.SetGeometry(control.ActualWidth,control.ActualHeight,radius);
        TrackGlass(control,brush);
    }
    public static TextBlock Label(string value,double size=15,bool bold=false,string color="#111111") => new()
    {
        Text=UiStrings.Get(value),FontSize=size,FontFamily=TextFont,FontWeight=bold?Microsoft.UI.Text.FontWeights.Bold:Microsoft.UI.Text.FontWeights.Normal,
        Foreground=TextBrush(color),TextWrapping=Microsoft.UI.Xaml.TextWrapping.Wrap,CharacterSpacing=0,
        LineHeight=size*1.5,LineStackingStrategy=Microsoft.UI.Xaml.LineStackingStrategy.BlockLineHeight,
        Padding=new Microsoft.UI.Xaml.Thickness(2,1,2,2)
    };
    public static TextBlock RawLabel(string value,double size=15,bool bold=false,string color="#111111")
    {var label=Label("",size,bold,color);label.Text=value;return label;}
}
