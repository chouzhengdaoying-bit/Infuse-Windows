using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using System.Numerics;
using Windows.Foundation;
using Windows.Graphics.DirectX;

namespace Luma.App;

// DisplacementMap is not supported by Composition. Rasterize this bounded GPU
// effect into a reusable surface; rebuild the normal map only after a resize.
internal sealed class VideoGlassLens(CompositionGraphicsDevice graphics):IDisposable
{
    private CompositionDrawingSurface? surface;
    private readonly GlassRefraction refraction=new();
    private (int Width,int Height,int Radius) geometry;
    private long paintedRevision=-1;
    private Matrix3x2 paintedTransform;
    private double paintedStrength=-1;
    private bool paintedMoving;
    private float? paintedMotionRefraction;
    private float paintedPressure=-1;
    private float paintedEdgeWidth=-1;
    private double paintedScale;
    private Windows.UI.Color? paintedBackground;
    public Matrix3x2 SurfaceTransform {get;private set;}=Matrix3x2.Identity;
    public ICompositionSurface Paint(CanvasBitmap bitmap,Matrix3x2 videoTransform,double width,double height,double radius,double strength,long revision,bool moving=false,float? motionRefraction=null,float pressure=0,Windows.UI.Color? background=null,float edgeWidth=0,double rasterScale=1)
    {
        var scale=Math.Max(width<=512&&height<=128?2:1,rasterScale);
        var w=Math.Max(1,(int)Math.Ceiling(width*scale));var h=Math.Max(1,(int)Math.Ceiling(height*scale));
        var r=(int)Math.Round(Math.Min(radius,Math.Min(width,height)/2)*scale);
        if(surface==null||geometry!=(w,h,r))
        {
            geometry=(w,h,r);
            if(surface==null)surface=graphics.CreateDrawingSurface(new Size(w,h),Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized,Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
            else CanvasComposition.Resize(surface,new Size(w,h));
            paintedRevision=-1;
        }
        if(paintedRevision==revision&&paintedScale==scale&&paintedTransform==videoTransform&&paintedStrength==strength&&paintedMoving==moving&&paintedMotionRefraction==motionRefraction&&paintedPressure==pressure&&paintedBackground==background&&paintedEdgeWidth==edgeWidth)return surface!;
        using(var drawing=CanvasComposition.CreateDrawingSession(surface!))
        {drawing.Clear(background??Microsoft.UI.Colors.Transparent);refraction.Draw(drawing,bitmap,videoTransform*Matrix3x2.CreateScale((float)scale),w,h,r,strength,moving,(float)scale,motionRefraction,pressure,edgeWidth);}
        paintedRevision=revision;paintedTransform=videoTransform;paintedStrength=strength;paintedMoving=moving;paintedMotionRefraction=motionRefraction;paintedPressure=pressure;paintedBackground=background;
        paintedEdgeWidth=edgeWidth;paintedScale=scale;
        SurfaceTransform=Matrix3x2.CreateScale((float)(1/scale));return surface!;
    }
    public void Dispose(){refraction.Dispose();surface?.Dispose();surface=null;}
}
