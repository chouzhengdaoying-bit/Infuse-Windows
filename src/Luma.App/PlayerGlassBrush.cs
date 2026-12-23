using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using System.Numerics;
using Windows.UI;
using System.Runtime.CompilerServices;

namespace Luma.App;

// In direct mode D3D11 filters the video in place. The fallback uses one full-size
// frame. The foreground is always drawn separately from the optical surface.
internal sealed class PlayerGlassBrush(Compositor compositor, double amount, bool panel = false) : XamlCompositionBrushBase
{
    // Use the shared readable body for every surface. Keep foreground content
    // outside this effect so labels and symbols stay opaque.
    private const float TintOpacity = GlassMaterialProfile.TintOpacity;
    private static readonly ConditionalWeakTable<Compositor,CompositionEffectFactory> factories=new();
    private CompositionEffectBrush? effect;
    private CompositionBackdropBrush? backdrop;
    private CompositionSurfaceBrush? video;
    private ICompositionSurface? videoSurface;
    private Matrix3x2 videoTransform;
    private bool sourceBound;
    private VideoGlassLens? lens;
    private CanvasBitmap? opticalBitmap;
    private CompositionGraphicsDevice? opticalGraphics;
    private Matrix3x2 opticalTransform;
    private double opticalWidth,opticalHeight,opticalRadius;
    private long opticalRevision;
    private float? opticalMotion;
    private float opticalEdgeWidth;
    private double opticalScale=1;
    private Windows.UI.Color? opticalBackground;
    private float pressure;
    private bool selected;
    internal bool IsPanel=>panel;
    internal float Blur=>moving?0:GlassMaterialProfile.Blur(strength,pressure,panel);
    private bool directVideo;
    private bool connected;
    internal (double Strength,bool Moving,float Pressure,bool DirectVideo,bool Selected,Color Tint) HdrState=>(strength,moving,pressure,directVideo,selected,MaterialTint());
    internal (CanvasBitmap Bitmap,Matrix3x2 Transform,float? Motion,float EdgeWidth,long Revision,Color? Uniform,Color? Background)? HdrOpticalSource=>opticalBitmap is {} bitmap?(bitmap,opticalTransform,opticalMotion,opticalEdgeWidth,opticalRevision,bitmap.SizeInPixels.Width==1&&bitmap.SizeInPixels.Height==1?opticalBackground:null,opticalBackground):null;
    private Color MaterialTint()
    {
        var dark=UiTheme.Dark;var alpha=GlassMaterialProfile.TintAlpha(strength,panel);
        var tint=dark?Color.FromArgb(alpha,32,35,38):Color.FromArgb(alpha,255,255,255);
        return selected?Color.FromArgb(dark?(byte)236:(byte)32,0,0,0):tint;
    }
    internal void SetDirectVideo(bool value){if(directVideo==value)return;directVideo=value;if(value)ReleaseVideo();ApplyStrength(strength,repaint:false);}
    internal (float Depth,float Spread,float Blur,float Readability) DirectOptics
    {
        get
        {
            var depth=GlassLensProfile.Displacement(strength,moving);var spread=GlassLensProfile.Dispersion(moving);
            if(!moving){depth+=(GlassLensProfile.Displacement(strength,true)-depth)*pressure;spread+=(GlassLensProfile.Dispersion(true)-spread)*pressure;}
            var readability=panel?GlassMaterialProfile.PanelReadability:GlassMaterialProfile.Readability;
            return(Math.Min(depth,10),Math.Min(spread,.85f),Blur,UiTheme.Dark?readability:-readability);
        }
    }
    internal void SetSelected(bool value){selected=value;ApplyStrength(strength,repaint:false);}
    internal bool HasRefraction => directVideo||opticalBitmap!=null&&(UiTheme.HdrGlassActive||videoSurface!=null&&effect!=null);
    internal void RefreshNativeBacking()
    {
        if(!connected&&effect==null&&lens==null&&videoSurface==null)return;
        ReleaseComposition();lens?.Dispose();lens=null;videoSurface=null;sourceBound=false;
        if(connected&&UiTheme.NativeGlassEnabled)OnConnected();
    }
    internal float Pressure => pressure;
    internal long OpticalPaints {get;private set;}
    internal object OpticalState => new{bitmap=opticalBitmap!=null,surface=videoSurface!=null,connectedEffect=effect!=null,composition=CompositionBrush!=null};
    private bool moving;
    public void SetMoving(bool value){if(moving==value)return;moving=value;SetStrength(strength);}
    internal void SetPressure(float value)
    {value=Math.Clamp(value,0,1);if(Math.Abs(value-pressure)<.0001f)return;pressure=value;SetStrength(strength);}
    public void SetGeometry(double width,double height,double radius)
    {
        opticalWidth=width;opticalHeight=height;opticalRadius=radius;Repaint();
    }
    public void PaintVideo(CanvasBitmap bitmap,CompositionGraphicsDevice graphics,Matrix3x2 transform,double width,double height,double radius,long revision,float? motionRefraction=null,Windows.UI.Color? background=null,float edgeWidth=GlassMaterialProfile.ContactWidth,double rasterScale=1)
    {
        if(width<1||height<1)return;
        if(opticalGraphics!=null&&!ReferenceEquals(opticalGraphics,graphics)){lens?.Dispose();lens=null;}
        opticalBitmap=bitmap;opticalGraphics=graphics;opticalTransform=transform;
        opticalWidth=width;opticalHeight=height;opticalRadius=radius;opticalRevision=revision;opticalMotion=motionRefraction;opticalBackground=background;
        opticalEdgeWidth=edgeWidth;opticalScale=rasterScale;
        Repaint();
    }
    private void Repaint()
    {
        if(!UiTheme.NativeGlassEnabled)return;
        if(GlassRenderWork.IsStopping||opticalBitmap==null||opticalGraphics==null||opticalWidth<1||opticalHeight<1)return;
        lens??=new VideoGlassLens(opticalGraphics);
        var surface=lens.Paint(opticalBitmap,opticalTransform,opticalWidth,opticalHeight,opticalRadius,strength,opticalRevision,moving,opticalMotion,pressure,opticalBackground,opticalEdgeWidth,opticalScale);
        SetVideo(surface,lens.SurfaceTransform);
        OpticalPaints++;
    }
    public void ReleaseVideo(){opticalBitmap=null;opticalGraphics=null;SetVideo(null,Matrix3x2.Identity);lens?.Dispose();lens=null;}
    private double strength = Math.Clamp(amount, 0, 1);

    public void SetStrength(double value)=>ApplyStrength(value);
    private void ApplyStrength(double value,bool repaint=true)
    {
        strength = Math.Clamp(value, 0, 1);
        var body=MaterialTint();
        FallbackColor=moving?Color.FromArgb(0,0,0,0):Color.FromArgb((byte)Math.Round(body.A*TintOpacity),body.R,body.G,body.B);
        effect?.Properties.InsertScalar("Blur.BlurAmount", Blur);
        effect?.Properties.InsertScalar("Visibility.Opacity", directVideo||selected?0:1);
        effect?.Properties.InsertColor("Tint.Color",moving?Color.FromArgb(0,0,0,0):body);
        if(effect!=null)
        {
            CompositionBrush=effect;
        }
        if(repaint)Repaint();
    }
    public void SetVideo(ICompositionSurface? surface,Matrix3x2 transform)
    {
        if(sourceBound&&ReferenceEquals(videoSurface,surface)&&videoTransform==transform)return;
        videoSurface=surface;videoTransform=transform;
        if(effect==null)return;
        if(surface!=null){video??=compositor.CreateSurfaceBrush();video.Surface=surface;video.Stretch=CompositionStretch.None;video.HorizontalAlignmentRatio=video.VerticalAlignmentRatio=0;video.TransformMatrix=transform;effect.SetSourceParameter("Backdrop",video);}
        else if(backdrop!=null){effect.SetSourceParameter("Backdrop",backdrop);if(video!=null)video.Surface=null;}
        sourceBound=true;
    }

    protected override void OnConnected()
    {
        connected=true;
        if(!UiTheme.NativeGlassEnabled)return;
        if (CompositionBrush != null) return;
        try
        {
            var factory=factories.GetValue(compositor,owner=>
            {
            var blur = new GaussianBlurEffect
            {
                Name = "Blur", BlurAmount = Blur,
                BorderMode = EffectBorderMode.Hard,
                Optimization = EffectOptimization.Quality,
                Source = new CompositionEffectSourceParameter("Backdrop")
            };
            var tint=new ColorSourceEffect{Name="Tint",Color=MaterialTint()};
            var glass=new CompositeEffect
            {
                Mode=CanvasComposite.SourceOver,
                Sources=
                {
                    new OpacityEffect{Name="Visibility",Opacity=1,Source=blur},
                    new OpacityEffect{Opacity=TintOpacity,Source=tint}
                }
            };
            return owner.CreateEffectFactory(glass, ["Blur.BlurAmount","Tint.Color","Visibility.Opacity"]);
            });
            effect = factory.CreateBrush();
            backdrop = compositor.CreateBackdropBrush();
            effect.SetSourceParameter("Backdrop", backdrop);
            CompositionBrush = effect;
            SetVideo(videoSurface,videoTransform);
            SetStrength(strength);
        }
        catch (Exception ex) when(ex is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            StartupTrace.Mark("glass-material-connect-failed",new{error=ex.Message,hresult=ex.HResult});
            OnDisconnected();
            SetStrength(strength);
        }
    }

    protected override void OnDisconnected()
    {connected=false;ReleaseComposition();}
    private void ReleaseComposition()
    {
        sourceBound=false;
        // A Popup disconnects temporarily when changing the window presenter.
        // Keep its surface alive for OnConnected; ReleaseVideo owns final cleanup.
        try{CompositionBrush=null;}
        catch(ObjectDisposedException){connected=false;}
        effect?.Dispose(); effect = null;
        video?.Dispose();video=null;
        backdrop?.Dispose(); backdrop = null;
    }
}
