using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using System.Numerics;

namespace Luma.App;

// Copy only the dock-sized portion of the page. Glyphs are captured separately
// from the glass, preventing the moving lens from sampling its own output.
internal sealed class NavigationGlassSource : IDisposable
{
    private const float Padding=36,Scale=2;
    private readonly CanvasDevice device=UiCanvasDevice.Current;
    private readonly CompositionGraphicsDevice graphics;
    private readonly CanvasRenderTarget backdrop,combined;
    private CanvasBitmap? chrome;
    private Matrix3x2 chromeTransform;
    private long revision;
    private bool disposed;
    internal CanvasDevice Device=>device;
    public NavigationGlassSource(Compositor compositor)
    {
        graphics=CanvasComposition.CreateCompositionGraphicsDevice(compositor,device);
        backdrop=new(device,(float)(GlassNavigation.DockWidth+Padding*2)*Scale,(float)(GlassNavigation.DockHeight+Padding*2)*Scale,96);
        combined=new(device,backdrop.SizeInPixels.Width,backdrop.SizeInPixels.Height,96);
        using(var drawing=backdrop.CreateDrawingSession())drawing.Clear(UiTheme.Page);
        Combine();
    }
    public void SetBackdrop(CanvasBitmap bitmap,Matrix3x2 transform)
    {
        if(disposed)return;
        using(var drawing=backdrop.CreateDrawingSession())
        {
            drawing.Clear(UiTheme.Page);
            using var image=new Transform2DEffect{Source=bitmap,InterpolationMode=CanvasImageInterpolation.Linear,
                TransformMatrix=transform*Matrix3x2.CreateTranslation(Padding,Padding)*Matrix3x2.CreateScale(Scale)};
            drawing.DrawImage(image);
        }
        Combine();
    }
    public void SetChrome(CanvasBitmap bitmap,Matrix3x2 transform)
    {
        if(disposed){bitmap.Dispose();return;}
        chrome?.Dispose();chrome=bitmap;
        chromeTransform=transform*Matrix3x2.CreateTranslation(Padding,Padding)*Matrix3x2.CreateScale(Scale);
        Combine();
        if(StartupTrace.LocalQa)
        {
            StartupTrace.Mark("dock-atlas",new{width=bitmap.SizeInPixels.Width,height=bitmap.SizeInPixels.Height,m11=transform.M11,m22=transform.M22,x=transform.M31,y=transform.M32});
        }
    }
    private void Combine()
    {
        // Filter only the page when it changes. The moving lens should not
        // reintroduce sharp page text during the handoff or blur the tab ink.
        using var softPage=new GaussianBlurEffect
        {
            Source=backdrop,BlurAmount=Scale*GlassMaterialProfile.Blur(UiTheme.GlassStrength,.72f),
            BorderMode=EffectBorderMode.Hard,Optimization=EffectOptimization.Quality
        };
        using var drawing=combined.CreateDrawingSession();
        drawing.Clear(UiTheme.Page);drawing.DrawImage(softPage);
        if(chrome!=null)
        {
            using var image=new Transform2DEffect{Source=chrome,TransformMatrix=chromeTransform,InterpolationMode=CanvasImageInterpolation.Linear};
            drawing.DrawImage(image);
        }
        revision++;
    }
    public void Paint(PlayerGlassBrush brush,float x,float y,double width,double height,double radius,Vector2 stretch,float motionRefraction=1)
    {
        if(disposed)return;
        var top=y+(float)height*(1-stretch.Y)/2;
        // Flex the boundary without stretching the covered glyphs themselves.
        brush.PaintVideo(combined,graphics,Matrix3x2.CreateScale(1/Scale)*Matrix3x2.CreateTranslation(-Padding-x,-Padding-top)*Matrix3x2.CreateScale(1/stretch.X,1/stretch.Y),width,height,radius,revision,motionRefraction,edgeWidth:GlassMaterialProfile.ContactWidth);
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;chrome?.Dispose();backdrop.Dispose();combined.Dispose();graphics.Dispose();chrome=null;
    }
    internal async Task<object> CheckGlyphOpticsQaAsync(float x,float y,float width,float height,float radius,Vector2 stretch,bool contacting)
    {
        if(!StartupTrace.LocalQa||chrome==null)throw new InvalidOperationException("A rendered glyph atlas is required");
        const float pixelsPerDip=2;
        var top=y+height*(1-stretch.Y)/2;
        var transform=Matrix3x2.CreateScale(1/Scale)*Matrix3x2.CreateTranslation(-Padding-x,-Padding-top)*Matrix3x2.CreateScale(1/stretch.X,1/stretch.Y)*Matrix3x2.CreateScale(pixelsPerDip);
        var w=(int)Math.Ceiling(width*pixelsPerDip);var h=(int)Math.Ceiling(height*pixelsPerDip);var r=(int)Math.Round(radius*pixelsPerDip);
        using var original=new CanvasRenderTarget(device,w,h,96);using var actual=new CanvasRenderTarget(device,w,h,96);using var ink=new CanvasRenderTarget(device,w,h,96);
        using(var drawing=original.CreateDrawingSession()){drawing.Clear(Microsoft.UI.Colors.Transparent);using var image=new Transform2DEffect{Source=combined,TransformMatrix=transform,InterpolationMode=CanvasImageInterpolation.Linear};drawing.DrawImage(image);}
        using(var drawing=ink.CreateDrawingSession()){drawing.Clear(Microsoft.UI.Colors.Transparent);using var image=new Transform2DEffect{Source=chrome,TransformMatrix=chromeTransform*transform,InterpolationMode=CanvasImageInterpolation.Linear};drawing.DrawImage(image);}
        using(var drawing=actual.CreateDrawingSession()){drawing.Clear(Microsoft.UI.Colors.Transparent);using var effect=new GlassRefraction();effect.Draw(drawing,combined,transform,w,h,r,.65,true,pixelsPerDip,1,edgeWidth:7);}
        var baseline=original.GetPixelBytes();var output=actual.GetPixelBytes();var mask=ink.GetPixelBytes();var glyphPixels=0;var changed=0;var maximum=0;
        for(var py=0;py<h;py++)for(var px=0;px<w;px++)
        {
            var i=(py*w+px)*4;if(mask[i+3]<180)continue;
            var p=new Vector2(px+.5f-w/2f,py+.5f-h/2f);var q=Vector2.Abs(p)-new Vector2(w/2f-r,h/2f-r);
            var distance=Vector2.Max(q,Vector2.Zero).Length()+Math.Min(Math.Max(q.X,q.Y),0)-r;
            if(distance>0)continue;
            glyphPixels++;var error=0;for(var channel=0;channel<4;channel++)error=Math.Max(error,Math.Abs(output[i+channel]-baseline[i+channel]));
            if(error>3)changed++;maximum=Math.Max(maximum,error);
        }
        if(glyphPixels<50)throw new InvalidOperationException("Glyph optical fixture is empty");
        if(contacting?changed<5:changed>3)throw new InvalidOperationException($"Glyph lens contact={contacting}, changed={changed}/{glyphPixels}, error={maximum}");
        var tag=contacting?"edge":"centre";await original.SaveAsync(Path.Combine(AppContext.BaseDirectory,$"dock-{tag}-original-qa.png"),CanvasBitmapFileFormat.Png);await actual.SaveAsync(Path.Combine(AppContext.BaseDirectory,$"dock-{tag}-optics-qa.png"),CanvasBitmapFileFormat.Png);
        return new{contacting,glyphPixels,changed,maximum,edgeWidthDip=7,readback="local QA only"};
    }
}
