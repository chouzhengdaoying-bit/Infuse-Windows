using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Luma.App;

internal sealed partial class HdrUiTreeRenderer
{
    internal static string WrapText(TextBlock text,string source,float width)
    {
        using var format=new Microsoft.Graphics.Canvas.Text.CanvasTextFormat
        {
            FontFamily=text.FontFamily.Source,FontSize=(float)text.FontSize,FontWeight=text.FontWeight,
            WordWrapping=Microsoft.Graphics.Canvas.Text.CanvasWordWrapping.Wrap
        };
        using var layout=new Microsoft.Graphics.Canvas.Text.CanvasTextLayout(UiCanvasDevice.Current,source,format,width,100000);
        var lines=layout.LineMetrics;
        if(lines.Length<=1)return source;
        var wrapped=new System.Text.StringBuilder(source.Length+lines.Length);var offset=0;
        foreach(var line in lines)
        {
            var count=(int)line.CharacterCount;
            wrapped.Append(source,offset,count);offset+=count;
            if(offset<source.Length&&line.TerminalNewlineCount==0)wrapped.Append('\n');
        }
        return wrapped.ToString();
    }
    // Read the current label each frame. Cache immutable DirectWrite layouts
    // by key, without attaching per-label dependency property callbacks.
    private readonly struct TextState
    {
        internal readonly bool Shadow;
        internal readonly TextKey Key;
        internal readonly Thickness Padding;
        internal readonly double Width,Height;
        internal TextState(TextBlock text)
        {
            Padding=text.Padding;Height=text.ActualHeight;
            var slot=Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot(text);
            Width=text.HorizontalAlignment==HorizontalAlignment.Stretch?Math.Max(text.ActualWidth,slot.Width-text.Margin.Left-text.Margin.Right):text.ActualWidth;
            var height=Math.Max(0,Height-Padding.Top-Padding.Bottom);
            var wrapping=text.MaxLines==1||text.LineHeight>0&&height<=text.LineHeight+.01?TextWrapping.NoWrap:text.TextWrapping;
            Key=new(text.Text,text.FontFamily.Source,(float)text.FontSize,text.FontWeight.Weight,wrapping,text.TextTrimming,text.TextAlignment,(float)Math.Max(0,Width)+.25f,(float)height,(float)text.LineHeight,(float)Math.Max(0,text.BaselineOffset-Padding.Top));
            Shadow=Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(text) is Grid{Name:"PlayerGlyphContrast"};
        }
    }
}
