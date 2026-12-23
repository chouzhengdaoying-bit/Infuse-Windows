using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Xaml;
using System.Numerics;

namespace Luma.App;

internal sealed partial class HdrUiTreeRenderer
{
    private CanvasGeometry Contour(double width,double height,CornerRadius corners)
    {
        var w=(float)width;var h=(float)height;var limit=Math.Min(w,h)/2;
        var tl=(float)Math.Min(limit,corners.TopLeft);var tr=(float)Math.Min(limit,corners.TopRight);var br=(float)Math.Min(limit,corners.BottomRight);var bl=(float)Math.Min(limit,corners.BottomLeft);
        if(tl==tr&&tr==br&&br==bl)return CanvasGeometry.CreateRoundedRectangle(device,0,0,w,h,tl,tl);
        using var path=new CanvasPathBuilder(device);
        void Arc(Vector2 point,float radius){if(radius>0)path.AddArc(point,radius,radius,0,CanvasSweepDirection.Clockwise,CanvasArcSize.Small);else path.AddLine(point);}
        path.BeginFigure(tl,0);path.AddLine(w-tr,0);Arc(new(w,tr),tr);path.AddLine(w,h-br);Arc(new(w-br,h),br);path.AddLine(bl,h);Arc(new(0,h-bl),bl);path.AddLine(0,tl);Arc(new(tl,0),tl);path.EndFigure(CanvasFigureLoop.Closed);
        return CanvasGeometry.CreatePath(path);
    }
}
