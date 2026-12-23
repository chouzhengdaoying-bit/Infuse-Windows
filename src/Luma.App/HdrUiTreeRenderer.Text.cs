using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.CompilerServices;

namespace Luma.App;

internal sealed partial class HdrUiTreeRenderer
{
    // A label's typography and layout are unchanged during glass animation.
    // Read native XAML properties when they change rather than on every frame.
    // The callback owns only this state, never a renderer or a page reference.
    private static readonly ConditionalWeakTable<TextBlock,TextState> textStates=new();
    internal static void ReleaseTextStates()
    {
        foreach(var entry in textStates)
        {
            // Retired page elements may already have been closed by XAML.
            // Their weak cache entry must not prevent live callbacks draining.
            foreach(var (property,token) in entry.Value.Tokens)
                Retire(()=>entry.Key.UnregisterPropertyChangedCallback(property,token));
            Retire(()=>entry.Key.SizeChanged-=entry.Value.Resized);
            entry.Value.Tokens.Clear();
        }
        textStates.Clear();
        static void Retire(Action action)
        {
            try{action();}
            catch(ObjectDisposedException){}
            catch(System.Runtime.InteropServices.COMException ex)when(ex.HResult==unchecked((int)0x80000013)){}
        }
    }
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
    private sealed class TextState
    {
        internal bool Dirty=true,Shadow;
        internal TextKey Key;
        internal Thickness Padding;
        internal double Width,Height;
        internal readonly List<(DependencyProperty Property,long Token)> Tokens=[];
        internal void Resized(object sender,SizeChangedEventArgs args)=>Dirty=true;
        internal TextState(TextBlock text)
        {
            foreach(var property in new[]{TextBlock.TextProperty,TextBlock.FontFamilyProperty,TextBlock.FontSizeProperty,TextBlock.FontWeightProperty,TextBlock.TextWrappingProperty,TextBlock.TextTrimmingProperty,TextBlock.TextAlignmentProperty,TextBlock.LineHeightProperty,TextBlock.MaxLinesProperty,TextBlock.PaddingProperty,FrameworkElement.MarginProperty,FrameworkElement.HorizontalAlignmentProperty})
                Tokens.Add((property,text.RegisterPropertyChangedCallback(property,(_,_)=>Dirty=true)));
            text.SizeChanged+=Resized;
        }
        internal void Read(TextBlock text)
        {
            if(!Dirty)return;Dirty=false;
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
