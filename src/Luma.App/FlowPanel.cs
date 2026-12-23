using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
namespace Luma.App;

// Variable-width items retain their full text instead of adopting the first item's width.
internal sealed class FlowPanel : Panel
{
    public double Spacing { get; set; } = 14;
    protected override Size MeasureOverride(Size availableSize)
    {
        var width=availableSize.Width;double x=0,y=0,height=0,max=0;
        foreach(var child in Children)
        {
            child.Measure(new Size(width,double.PositiveInfinity));var size=child.DesiredSize;
            if(x>0&&x+size.Width>width){max=Math.Max(max,x-Spacing);y+=height+Spacing;height=0;x=0;}
            x+=size.Width+Spacing;height=Math.Max(height,size.Height);
        }
        return new Size(Math.Max(max,Math.Max(0,x-Spacing)),y+height);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        double x=0,y=0,height=0;
        foreach(var child in Children)
        {
            var size=child.DesiredSize;
            if(x>0&&x+size.Width>finalSize.Width){y+=height+Spacing;height=0;x=0;}
            child.Arrange(new Rect(x,y,size.Width,size.Height));x+=size.Width+Spacing;height=Math.Max(height,size.Height);
        }
        return finalSize;
    }
}
