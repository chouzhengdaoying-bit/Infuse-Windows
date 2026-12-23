using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Luma.App;

internal sealed partial class HdrUiTreeRenderer
{
    private readonly record struct InputKey(string Text,string Font,float Size,ushort Weight,float Width,TextWrapping Wrap,TextAlignment Align,FlowDirection Direction);
    private readonly Dictionary<InputKey,CanvasTextLayout> inputLayouts=[];
    internal long InputPaints {get;private set;}
    internal long SelectionPaints {get;private set;}
    internal object InputLayoutState=>inputLayouts.Select(x=>new{x.Key,x.Value.LayoutBounds,x.Value.DrawBounds,lines=x.Value.LineMetrics.Length}).ToArray();
    private void ReleaseInputLayouts(){foreach(var layout in inputLayouts.Values)layout.Dispose();inputLayouts.Clear();}
    private void DrawInput(CanvasDrawingSession drawing,TextBox box,float opacity)
    {
        if(box.Foreground is not SolidColorBrush foreground){Unsupported.Add("input foreground");return;}
        var text=box.Text??"";var focused=box.FocusState!=FocusState.Unfocused;
        var viewport=Descendants(box).OfType<ScrollViewer>().FirstOrDefault();
        var width=(float)Math.Max(1,viewport?.ViewportWidth is >0?viewport.ViewportWidth:box.ActualWidth-box.Padding.Left-box.Padding.Right);
        var key=new InputKey(text,box.FontFamily.Source,(float)box.FontSize,box.FontWeight.Weight,width,box.TextWrapping,box.TextAlignment,box.FlowDirection);
        if(!inputLayouts.TryGetValue(key,out var layout))
        {
            if(inputLayouts.Count>=32)ReleaseInputLayouts();
            using var format=new CanvasTextFormat{FontFamily=key.Font,FontSize=key.Size,FontWeight=new(){Weight=key.Weight},WordWrapping=key.Wrap==TextWrapping.NoWrap?CanvasWordWrapping.NoWrap:CanvasWordWrapping.Wrap,
                HorizontalAlignment=key.Align switch{TextAlignment.Center=>CanvasHorizontalAlignment.Center,TextAlignment.Right=>CanvasHorizontalAlignment.Right,_=>CanvasHorizontalAlignment.Left},
                Direction=key.Direction==FlowDirection.RightToLeft?CanvasTextDirection.RightToLeftThenTopToBottom:CanvasTextDirection.LeftToRightThenTopToBottom};
            layout=new(device,text,format,width,100000);inputLayouts.Add(key,layout);
        }
        var origin=new Point(box.Padding.Left,box.Padding.Top);
        var contentOrigin=(viewport?.Content as FrameworkElement)?.TransformToVisual(box).TransformPoint(new(0,0))??origin;
        var scale=box.XamlRoot?.RasterizationScale??1;
        if(text.Length>0)
        {
            // Native geometry includes TextBox padding, scrolling and baseline.
            // Keep its input/selection owner and draw only glyphs into FP16.
            var first=box.GetRectFromCharacterIndex(0,false);var caret=layout.GetCaretPosition(0,false);
            // WinUI's RichEdit geometry is in physical pixels relative to
            // its content viewport, rather than padded TextBox DIPs.
            origin=new(contentOrigin.X+first.X/scale-caret.X,contentOrigin.Y+first.Y/scale-caret.Y);
        }
        var clip=new Rect(Math.Max(0,box.Padding.Left-1),Math.Max(0,box.Padding.Top-1),Math.Max(1,box.ActualWidth-box.Padding.Left-box.Padding.Right+2),Math.Max(1,box.ActualHeight-box.Padding.Top-box.Padding.Bottom+2));
        using var visible=drawing.CreateLayer(1,clip);
        var start=Math.Clamp(box.SelectionStart,0,text.Length);var length=Math.Clamp(box.SelectionLength,0,text.Length-start);
        var regions=length>0?layout.GetCharacterRegions(start,length):[];
        if(length>0)
        {
            var highlight=Color(box.SelectionHighlightColor.Color,opacity*(focused?1:.45f));
            foreach(var region in regions){var area=region.LayoutBounds;area.X+=origin.X;area.Y+=origin.Y;drawing.FillRectangle(area,highlight);}
            SelectionPaints++;
        }
        var ink=Color(foreground.Color,opacity);drawing.DrawTextLayout(layout,(float)origin.X,(float)origin.Y,ink);
        if(length>0&&focused)
        {
            var selected=Color(Microsoft.UI.Colors.White,opacity);
            foreach(var region in regions)
            {
                var area=region.LayoutBounds;area.X+=origin.X;area.Y+=origin.Y;
                using var selection=drawing.CreateLayer(1,area);drawing.DrawTextLayout(layout,(float)origin.X,(float)origin.Y,selected);
            }
        }
        if(focused&&length==0&&!box.IsReadOnly&&DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()%1000<600)
        {
            var caret=text.Length==0?new Rect(0,0,0,box.FontSize*1.35*scale):start==text.Length?box.GetRectFromCharacterIndex(start-1,true):box.GetRectFromCharacterIndex(start,false);
            caret=new(contentOrigin.X+caret.X/scale,contentOrigin.Y+caret.Y/scale,0,caret.Height/scale);
            drawing.FillRectangle((float)caret.X,(float)caret.Y,1,(float)Math.Max(1,caret.Height),ink);
        }
        InputPaints++;Primitives++;
    }
}
