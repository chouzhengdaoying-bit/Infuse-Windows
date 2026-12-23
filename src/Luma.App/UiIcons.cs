using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
namespace Luma.App;

// Original stroke geometry for common UI symbols, drawn from the supplied visual reference.
internal static class UiIcons
{
    private const double StrokeScale = .8;
    private static readonly Dictionary<string,string> Paths = new()
    {
        ["crop"]="M5,2 L5,17 Q5,19 7,19 L22,19 M2,5 L17,5 Q19,5 19,7 L19,22",
        ["zoomStandard"]="M3,5 L21,5 Q22,5 22,6 L22,18 Q22,19 21,19 L3,19 Q2,19 2,18 L2,6 Q2,5 3,5 Z",
        ["zoomStretch"]="M3,5 L21,5 Q22,5 22,6 L22,18 Q22,19 21,19 L3,19 Q2,19 2,18 L2,6 Q2,5 3,5 Z M12,8 L12,16 M9.5,10.5 L12,8 L14.5,10.5 M9.5,13.5 L12,16 L14.5,13.5",
        ["zoomFit"]="M3,5 L21,5 Q22,5 22,6 L22,18 Q22,19 21,19 L3,19 Q2,19 2,18 L2,6 Q2,5 3,5 Z M4,9 L4,15 M20,9 L20,15",
        ["pip"]="M9,3 L19,3 Q22,3 22,6 L22,10 M22,18 L22,19 Q22,22 19,22 L5,22 Q2,22 2,19 L2,5 Q2,2 5,2 L7,2 M6,6 L11,11 M6,11 L11,11 L11,6 M13,13 L22,13 L22,21 L13,21 Z",
        ["display"]="M2,16 L2,4 Q2,2 4,2 L20,2 Q22,2 22,4 L22,16 L16,16 M8,16 L2,16 M12,16 L18,22 L6,22 Z",
        ["filmList"]="M2,3 L22,3 M2,8 L8,8 M2,13 L8,13 M2,18 L8,18 M12,7 L22,7 L22,21 L12,21 Z M15,7 L15,21 M19,7 L19,21 M12,11 L15,11 M19,11 L22,11 M12,17 L15,17 M19,17 L22,17",
        ["subtitle"]="M5,3 L19,3 Q22,3 22,6 L22,15 Q22,18 19,18 L10,18 L5,23 L5,18 Q2,18 2,15 L2,6 Q2,3 5,3 Z M6,8 L18,8 M6,12 L18,12",
        ["music"]="M8,18 L8,5 L21,2 L21,15 M8,8 L21,5 M8,18 C8,23 1,24 1,20 C1,17 5,16 8,18 M21,15 C21,20 14,21 14,17 C14,14 18,13 21,15",
        ["speed"]="M21,12 A9,9 0 1 1 12,3 M12,12 L18,6 M3,12 L5,12 M12,19 L12,21",
        ["video"]="M5,4 L15,4 Q18,4 18,7 L18,17 Q18,20 15,20 L5,20 Q2,20 2,17 L2,7 Q2,4 5,4 Z M18,9 L23,5 L23,19 L18,15",
        ["info"]="M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M12,11 L12,17 M12,7 L12,7.1",
        ["play"]="M7.5,4.2 Q6.5,3.6 6.5,5 L6.5,19 Q6.5,20.4 7.7,19.6 L19,12.9 Q20.4,12 19,11.1 Z",
        ["pause"]="M8,4 L8,20 M16,4 L16,20",
        ["folder"]="M2.5,8 L2.5,5.7 Q2.5,4 4.3,4 L8.3,4 Q9.5,4 10.4,5.1 L12,7 L19.7,7 Q21.5,7 21.5,8.8 L21.5,18.3 Q21.5,20 19.7,20 L4.3,20 Q2.5,20 2.5,18.3 L2.5,8 Z M2.5,8 L21.5,8",
        ["search"]="M16.2,16.2 L21.5,21.5 M18.5,10.8 A7.7,7.7 0 1 1 3.1,10.8 A7.7,7.7 0 1 1 18.5,10.8",
        ["gear"]="M9,2 L15,2 L16,5 L19,6 L22,9 L20,12 L21,15 L18,19 L15,18 L13,22 L9,21 L8,18 L4,17 L2,13 L4,10 L3,7 L6,4 L9,5 Z M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12",
        ["sort"]="M3,4 L18,4 M3,10 L13,10 M3,16 L8,16 M17,9 L17,21 M13,17 L17,21 L21,17",
        ["refresh"]="M20,9 A9,9 0 1 0 20,16 M20,3 L20,9 L14,9",
        ["grid"]="M3,3 L9,3 L9,9 L3,9 Z M15,3 L21,3 L21,9 L15,9 Z M3,15 L9,15 L9,21 L3,21 Z M15,15 L21,15 L21,21 L15,21 Z",
        ["list"]="M8,5 L21,5 M8,12 L21,12 M8,19 L21,19 M3,5 L3.1,5 M3,12 L3.1,12 M3,19 L3.1,19",
        ["more"]="M4,12 L4.1,12 M12,12 L12.1,12 M20,12 L20.1,12",
        ["plus"]="M12,3 L12,21 M3,12 L21,12",
        ["close"]="M5,5 L19,19 M19,5 L5,19",
        ["check"]="M4,12 L10,18 L21,5",
        ["minus"]="M5,12 L19,12",
        ["reorder"]="M4,6 L20,6 M4,12 L20,12 M4,18 L20,18",
        ["trash"]="M4,6 L20,6 M9,6 L9,3 L15,3 L15,6 M6,6 L7,21 L17,21 L18,6 M10,10 L10,17 M14,10 L14,17",
        ["star"]="M12,2 L15,9 L22,9 L17,14 L19,22 L12,17 L5,22 L7,14 L2,9 L9,9 Z",
        ["network"]="M9,2.5 L15,2.5 Q16,2.5 16,3.5 L16,6.5 Q16,7.5 15,7.5 L9,7.5 Q8,7.5 8,6.5 L8,3.5 Q8,2.5 9,2.5 Z M3,16 L8,16 Q9,16 9,17 L9,20 Q9,21 8,21 L3,21 Q2,21 2,20 L2,17 Q2,16 3,16 Z M16,16 L21,16 Q22,16 22,17 L22,20 Q22,21 21,21 L16,21 Q15,21 15,20 L15,17 Q15,16 16,16 Z M12,7.5 L12,12 M5.5,16 L5.5,13 Q5.5,12 6.5,12 L17.5,12 Q18.5,12 18.5,13 L18.5,16",
        ["sliders"]="M2,5 L12,5 M16,5 L22,5 M2,12 L5,12 M9,12 L22,12 M2,19 L15,19 M19,19 L22,19 M12,3 L16,3 L16,7 L12,7 Z M5,10 L9,10 L9,14 L5,14 Z M15,17 L19,17 L19,21 L15,21 Z",
        ["library"]="M5,4 L19,4 L19,20 L5,20 Z M1,5 L1,19 M23,5 L23,19 M9,8 L15,12 L9,16 Z",
        ["sync"]="M20,8 A8,8 0 0 0 6,5 M6,1 L6,5 L10,5 M4,16 A8,8 0 0 0 18,19 M18,23 L18,19 L14,19",
        ["metadata"]="M4,3 L20,3 L20,21 L4,21 Z M4,9 L9,5 L14,9 L17,6 L20,9 M8,13 L16,13 M8,17 L14,17",
        ["versions"]="M7,2 L21,2 L21,17 M3,6 L17,6 L17,22 L3,22 Z M7,10 L13,14 L7,18 Z",
        ["playback"]="M3,4 L12,12 L3,20 Z M16,4 L16,20 M21,4 L21,20",
        ["volume"]="M3,9 L7,9 L12,4 L12,20 L7,15 L3,15 Z M16,8 A5,5 0 0 1 16,16 M19,4 A10,10 0 0 1 19,20",
        ["volumeMute"]="M3,9 L7,9 L12,4 L12,20 L7,15 L3,15 Z M3,2 L22,22",
        ["headphones"]="M3,13 L3,11 A9,9 0 0 1 21,11 L21,13 M4,11 L6,11 Q7,11 7,12 L7,19 Q7,20 6,20 L4,20 Q3,20 3,19 L3,12 Q3,11 4,11 Z M18,11 L20,11 Q21,11 21,12 L21,19 Q21,20 20,20 L18,20 Q17,20 17,19 L17,12 Q17,11 18,11 Z",
        ["globe"]="M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M2,12 L22,12 M12,2 C5,7 5,17 12,22 C19,17 19,7 12,2",
        ["ban"]="M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M5,19 L19,5",
        ["share"]="M6,11 L18,5 M6,13 L18,19 M7,12 A2,2 0 1 1 3,12 A2,2 0 1 1 7,12 M21,4 A2,2 0 1 1 17,4 A2,2 0 1 1 21,4 M21,20 A2,2 0 1 1 17,20 A2,2 0 1 1 21,20",
        ["help"]="M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M7,7 L9,9 M15,15 L17,17 M7,17 L9,15 M15,9 L17,7 M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12",
        ["mail"]="M2,4 L22,4 L22,20 L2,20 Z M2,4 L12,13 L22,4 M2,20 L9,11 M22,20 L15,11",
        ["external"]="M13,3 L21,3 L21,11 M21,3 L10,14 M10,4 L4,4 L4,21 L20,21 L20,15",
        ["chevron"]="M9,5 L16,12 L9,19",
        ["back"]="M15.25,5.5 L9.15,11.1 Q8.25,12 9.15,12.9 L15.25,18.5",
        ["pencil"]="M5,17 L6,11 L17,2 L22,7 L11,18 L5,17 Z M14,5 L19,10 M3,22 L21,22",
        ["lock"]="M5,10 L19,10 L19,22 L5,22 Z M8,10 L8,6 A4,4 0 0 1 16,6 L16,10 M12,15 L12,18",
        ["select"]="M3,3 L21,3 L21,21 L3,21 Z M7,12 L11,16 L17,8",
        ["panel"]="M3,3 L21,3 L21,21 L3,21 Z M9,3 L9,21 M5,7 L6,7 M5,12 L6,12 M5,17 L6,17",
        ["trakt"]="M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M5,9 L11,16 L20,7 M6,13 L11,19 L21,10 M9,8 L12,11 L18,5",
        ["download"]="M12,2 L12,18 M6,12 L12,18 L18,12 M3,21 L21,21",
        ["usb"]="M12,21 L12,5 M9,8 L12,3 L15,8 M12,14 L6,11 L6,7 M12,18 L18,14 L18,9 M4,4 L8,4 L8,7 L4,7 Z M16,6 L20,6 L20,9 L16,9 Z",
        ["eye"]="M2,12 C7,3 17,3 22,12 C17,21 7,21 2,12 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12",
        ["eyeSlash"]="M2,12 C7,3 17,3 22,12 C17,21 7,21 2,12 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12 M3,21 L21,3",
        ["bookmark"]="M6.5,3.5 L17.5,3.5 Q19,3.5 19,5 L19,20 Q19,21.2 18,20.5 L12,16.3 L6,20.5 Q5,21.2 5,20 L5,5 Q5,3.5 6.5,3.5 Z",
        ["trailer"]="M3,8 L21,8 L21,21 L3,21 Z M3,3 L21,3 L21,8 L3,8 Z M6,3 L9,8 M12,3 L15,8 M18,3 L21,8 M10,11 L16,15 L10,19 Z",
        ["shuffle"]="M2,5 L6,5 C12,5 12,19 18,19 L22,19 M18,15 L22,19 L18,23 M2,19 L6,19 C12,19 12,5 18,5 L22,5 M18,1 L22,5 L18,9",
        ["playlist"]="M2,4 L18,4 M2,10 L13,10 M2,16 L9,16 M18,13 L18,23 M13,18 L23,18",
        ["person"]="M17,7 A5,5 0 1 1 7,7 A5,5 0 1 1 17,7 M3,23 L3,20 C3,12 21,12 21,20 L21,23",
        ["gpu"]="M3,6 L21,6 L21,18 L3,18 Z M9,12 A3,3 0 1 1 15,12 A3,3 0 1 1 9,12 M1,9 L3,9 M1,15 L3,15 M21,9 L23,9 M21,15 L23,15",
        ["full"]="M3,9 L3,3 L9,3 M15,3 L21,3 L21,9 M21,15 L21,21 L15,21 M9,21 L3,21 L3,15",
        ["rewind"]="M7,5.3 A9,9 0 1 1 3.7,9.2 M7,1.8 L3.4,5.3 L7.5,7.5",
        ["forward"]="M17,5.3 A9,9 0 1 0 20.3,9.2 M17,1.8 L20.6,5.3 L16.5,7.5"
    };
    public static FrameworkElement Draw(string name, double size = 26, string color = "#111111", bool filled = false)
    {
        var data = name == "gear" ? SmoothGear : Paths.TryGetValue(name, out var value) ? value : Paths["folder"];
        color = UiTheme.Foreground(color);
        var fill = filled && name is "play" or "star" or "folder" or "gear" or "person" ? color : "Transparent";
        var weight = StrokeScale * (name == "more" ? 2.5 : Math.Clamp(1.65 * 24 / size, .85, 1.65));
        var path = XamlReader.Load(FormattableString.Invariant($"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{data}' Stroke='{color}' Fill='{fill}' StrokeThickness='{weight}' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'/>"));
        var canvas = new Canvas { Width=24, Height=24 }; canvas.Children.Add((UIElement)path);
        return new Viewbox { Width=size, Height=size, Child=canvas, Stretch=Stretch.Uniform };
    }
    private static readonly string SmoothGear = GearPath();
    private static readonly string NavigationGear = GearPath(true);
    private static readonly string PlaybackGear = GearPath(innerRadius:4.6);
    private static double InterfaceStroke(string name)=>StrokeScale*(name=="more"?3.8:name=="back"?3.4:2.15);
    public static FrameworkElement DrawPlayback(string name,double size=26,string color="#FFFFFF",bool filled=false)
        =>DrawPlayback(name,size,UiTheme.TextBrush(color),filled);
    public static FrameworkElement DrawPlayback(string name,double size,SolidColorBrush color,bool filled=false)
    {
        // Playback uses the same stroke specification as the detail controls.
        // Foreground screens and casting triangles are separate filled shapes,
        // so the outlines do not show through their overlapping silhouettes.
        const string screen="M4,4.6 L20,4.6 Q21.8,4.6 21.8,6.4 L21.8,17.6 Q21.8,19.4 20,19.4 L4,19.4 Q2.2,19.4 2.2,17.6 L2.2,6.4 Q2.2,4.6 4,4.6 Z";
        var data=name switch
        {
            "crop"=>"M2,5.3 L16.6,5.3 Q18.6,5.3 18.6,7.3 L18.6,15.4 M5.2,8.4 L5.2,17 Q5.2,19 7.2,19 L22,19",
            "zoomStandard"=>screen,
            "zoomStretch"=>screen+" M12,8 L12,16 M9.6,10.4 L12,8 L14.4,10.4 M9.6,13.6 L12,16 L14.4,13.6",
            "zoomFit"=>screen,
            "pip"=>"M8.3,18.6 L4.2,18.6 Q2.2,18.6 2.2,16.6 L2.2,6.6 Q2.2,4.6 4.2,4.6 L19.8,4.6 Q21.8,4.6 21.8,6.6 L21.8,10.7 M6.1,8.4 L9.4,11.7 M9.4,8.3 L9.4,11.7 L6,11.7",
            "display"=>"M7.3,16.4 L4,16.4 Q2.2,16.4 2.2,14.6 L2.2,5.2 Q2.2,3.4 4,3.4 L20,3.4 Q21.8,3.4 21.8,5.2 L21.8,14.6 Q21.8,16.4 20,16.4 L16.7,16.4",
            "filmList"=>"M2,3.7 L22,3.7 M2,8.8 L6.3,8.8 M2,13.8 L6.3,13.8 M2,18.8 L6.3,18.8 M11,8 L20.6,8 Q22,8 22,9.4 L22,19.1 Q22,20.5 20.6,20.5 L11,20.5 Q9.6,20.5 9.6,19.1 L9.6,9.4 Q9.6,8 11,8 Z M12.6,8 L12.6,20.5 M19,8 L19,20.5 M9.6,12.1 L12.6,12.1 M19,12.1 L22,12.1 M9.6,16.3 L12.6,16.3 M19,16.3 L22,16.3",
            "gear"=>PlaybackGear,
            _=>Paths.TryGetValue(name,out var value)?value:Paths["folder"]
        };
        var solid=filled&&name is "play" or "star" or "folder" or "gear" or "person";
        var canvas=new Canvas{Width=24,Height=24};
        void Shape(string geometry,bool fill,double weight)
        {
            var path=(Microsoft.UI.Xaml.Shapes.Path)XamlReader.Load(FormattableString.Invariant($"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='F0 {geometry}' StrokeThickness='{weight}' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' IsHitTestVisible='False'/>"));
            if(weight>0)path.Stroke=color;
            if(fill)path.Fill=color;
            canvas.Children.Add(path);
        }
        Shape(data,solid,solid?0:InterfaceStroke(name));
        if(name=="crop")Shape("M4.35,1.35 L6.05,1.35 L6.05,3.05 L4.35,3.05 Z M17.75,20.95 L19.45,20.95 L19.45,22.65 L17.75,22.65 Z",true,0);
        if(name=="zoomFit")Shape("M3.4,5.5 L20.6,5.5 L20.6,7 L3.4,7 Z M3.4,17 L20.6,17 L20.6,18.5 L3.4,18.5 Z M2.3,10.3 L3.9,10.3 L3.9,13.7 L2.3,13.7 Z",true,0);
        if(name=="pip")Shape("M12.1,12.3 L21.7,12.3 Q22.5,12.3 22.5,13.1 L22.5,19.7 Q22.5,20.5 21.7,20.5 L12.1,20.5 Q11.3,20.5 11.3,19.7 L11.3,13.1 Q11.3,12.3 12.1,12.3 Z",true,0);
        if(name=="display")Shape("M11.6,15.7 Q12,15.2 12.4,15.7 L18,21.5 Q18.5,22.1 17.7,22.1 L6.3,22.1 Q5.5,22.1 6,21.5 Z",true,0);
        return new Viewbox{Width=size,Height=size,Child=canvas,Stretch=Stretch.Uniform,IsHitTestVisible=false};
    }
    public static FrameworkElement DrawNavigation(string name,double size,string color,bool selected=false)
    {
        // The reference changes shape as well as colour on selection: solid
        // folder/gear, and a heavier open play mark with the same narrow bounds.
        var data=name switch
        {
            "play"=>"M5.9,15.5 L5.9,3.7 Q5.9,2.4 7.1,3.3 L17.6,11.1 Q18.8,12 17.6,12.9 L7.1,20.7",
            "folder" when selected=>"M1.2,9 L1.2,5 Q1.2,2.8 3.4,2.8 L8.2,2.8 Q9.4,2.8 10.5,3.9 L13.4,6.3 L20.6,6.3 Q22.8,6.3 22.8,8.5 L22.8,18.8 Q22.8,21 20.6,21 L3.4,21 Q1.2,21 1.2,18.8 Z",
            "folder"=>"M1.2,9 L1.2,5 Q1.2,2.8 3.4,2.8 L8.2,2.8 Q9.4,2.8 10.5,3.9 L13.4,6.3 L20.6,6.3 Q22.8,6.3 22.8,8.5 L22.8,18.8 Q22.8,21 20.6,21 L3.4,21 Q1.2,21 1.2,18.8 Z M1.2,12.2 L22.8,12.2",
            "search"=>"M18.4,10.4 A7.7,7.7 0 1 1 3,10.4 A7.7,7.7 0 1 1 18.4,10.4",
            "gear"=>NavigationGear,
            _=>Paths["folder"]
        };
        var foreground=UiTheme.Foreground(color);
        var solid=selected&&name is "folder" or "gear";
        var weight=solid?0:StrokeScale*(name=="play"?(selected?2.4:1.5):(selected?2.5:2.1));
        var fill=solid?foreground:"Transparent";
        var canvas=new Canvas{Width=24,Height=24};
        canvas.Children.Add((UIElement)XamlReader.Load(FormattableString.Invariant($"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='F0 {data}' Stroke='{foreground}' Fill='{fill}' StrokeThickness='{weight}' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'/>")));
        if(name=="search")canvas.Children.Add((UIElement)XamlReader.Load(FormattableString.Invariant($"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='M15.4,17 L17,15.4 L22,20.4 Q23,21.4 22,22.4 Q21,23.4 20,22.4 Z' Fill='{foreground}'/>")));
        // Match visible extents, not just the 24x24 canvases. Preserve the
        // narrow play silhouette and the folder's naturally wider aspect.
        var opticalScale=name=="play"?1.12:name is "gear" or "search"?1.02:1;
        foreach(FrameworkElement shape in canvas.Children)shape.RenderTransform=new ScaleTransform{ScaleX=opticalScale,ScaleY=opticalScale,CenterX=12,CenterY=12};
        return new Viewbox{Width=size,Height=size,Child=canvas,Stretch=Stretch.Uniform};
    }
    public static FrameworkElement DrawDetailAction(string name,double size,string color,bool filled=false)
    {
        var data=name switch
        {
            "eye"=>"M2,12 C7.5,4.4 16.5,4.4 22,12 C16.5,19.6 7.5,19.6 2,12 Z M15.2,12 A3.2,3.2 0 1 1 8.8,12 A3.2,3.2 0 1 1 15.2,12",
            "star"=>"M12,2.5 L14.9,8.6 L21.6,9.5 L16.8,14.2 L17.9,20.9 L12,17.7 L6.1,20.9 L7.2,14.2 L2.4,9.5 L9.1,8.6 Z",
            "gear"=>SmoothGear,
            _=>Paths.TryGetValue(name,out var value)?value:Paths["folder"]
        };
        var weight=InterfaceStroke(name);
        var foreground=UiTheme.Foreground(color);
        var fill=filled?foreground:"Transparent";
        var canvas=new Canvas{Width=24,Height=24};
        canvas.Children.Add((UIElement)XamlReader.Load(FormattableString.Invariant($"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{data}' Stroke='{foreground}' Fill='{fill}' StrokeThickness='{weight}' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'/>")));
        return new Viewbox{Width=size,Height=size,Child=canvas,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    }
    private static string GearPath(bool navigation=false,double innerRadius=3.6)
    {
        // Eight flat tooth crowns with rounded shoulders and valleys. A
        // sinusoidal radial outline has pointed crowns even after smoothing.
        var scale=navigation?1: .96;
        string P(double tangent,double radius,int tooth)
        {
            var angle=tooth*Math.PI/4;
            return FormattableString.Invariant($"{12+scale*(tangent*Math.Cos(angle)+radius*Math.Sin(angle)):0.###},{12+scale*(tangent*Math.Sin(angle)-radius*Math.Cos(angle)):0.###}");
        }
        var path=new System.Text.StringBuilder("M"+P(-.65,10,0));
        for(int i=0;i<8;i++)
        {
            path.Append(" L"+P(.65,10,i));
            path.Append(" C"+P(1.48,10,i)+" "+P(1.68,9.52,i)+" "+P(1.94,8.76,i));
            path.Append(" C"+P(2.16,8.10,i)+" "+P(2.38,7.67,i)+" "+P(3.0615,7.391,i));
            path.Append(" C"+P(-2.38,7.67,i+1)+" "+P(-2.16,8.10,i+1)+" "+P(-1.94,8.76,i+1));
            path.Append(" C"+P(-1.68,9.52,i+1)+" "+P(-1.48,10,i+1)+" "+P(-.65,10,i+1));
        }
        return path+FormattableString.Invariant($" Z M{12+innerRadius},12 A{innerRadius},{innerRadius} 0 1 1 {12-innerRadius},12 A{innerRadius},{innerRadius} 0 1 1 {12+innerRadius},12");
    }
}
