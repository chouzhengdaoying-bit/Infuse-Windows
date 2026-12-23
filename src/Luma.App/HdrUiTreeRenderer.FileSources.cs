using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
namespace Luma.App;
internal sealed partial class HdrUiTreeRenderer
{
    private readonly Dictionary<(int Width,int Height),CanvasRenderTarget> fileSourceShadows=[];
    private CanvasRenderTarget FileSourceShadow(double width,double height)
    {
        var key=((int)Math.Ceiling(width),(int)Math.Ceiling(height));
        if(fileSourceShadows.TryGetValue(key,out var cached))return cached;
        // Source cards have only two sizes. Cache their small local shadows;
        // no screen capture or per-frame shadow allocation is required.
        using var shape=new CanvasCommandList(device);
        using(var ds=shape.CreateDrawingSession())ds.FillRoundedRectangle(20,20,key.Item1,key.Item2,22,22,Windows.UI.Color.FromArgb(28,0,0,0));
        using var blur=new GaussianBlurEffect{Source=shape,BlurAmount=7,BorderMode=EffectBorderMode.Soft};
        var image=new CanvasRenderTarget(device,key.Item1+40,key.Item2+40,96);
        using(var ds=image.CreateDrawingSession()){ds.Clear(Microsoft.UI.Colors.Transparent);ds.DrawImage(blur);}
        fileSourceShadows.Add(key,image);return image;
    }
}
