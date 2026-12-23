using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System.Numerics;
using Windows.Foundation;
using XamlPath=Microsoft.UI.Xaml.Shapes.Path;

namespace Luma.App;

// XAML retains layout, input and accessibility. Raster
// primitives are drawn directly to FP16 by Direct2D/DirectWrite, without a
// RenderTargetBitmap/GetPixels round trip on each frame.
internal sealed partial class HdrUiTreeRenderer(CanvasDevice device,float whiteNits):IDisposable
{
    private sealed record ImageEntry(CanvasRenderTarget Bitmap,long Bytes);
    private readonly Dictionary<ImageSource,ImageEntry> images=[];
    private readonly Dictionary<Geometry,CanvasGeometry> geometries=[];
    private readonly Dictionary<TextKey,CanvasTextLayout> textLayouts=[];
    private readonly Dictionary<TextKey,CanvasCommandList> textShadowMasks=[];
    private readonly record struct RimKey(int Width,int Height,double Radius,double Scale,double Strength,bool Dark)
    {
        internal int Rows=>GlassRimProfile.PackedHeight(Height,Radius,Scale);
        internal long Bytes=>(long)Width*Rows*8;
    }
    private readonly Dictionary<RimKey,CanvasBitmap> rims=[];
    private readonly LinkedList<RimKey> rimRecency=new();
    private long rimBytes;
    private void RememberRim(RimKey key,CanvasBitmap bitmap)
    {
        // Evict only the cold entries. Clearing the entire cache when a
        // popover opens can evict the still-visible panel in the same frame.
        while(rimBytes+key.Bytes>RimBudget&&rimRecency.First is {} oldest)
        {
            var cold=oldest.Value;
            rims[cold].Dispose();rims.Remove(cold);rimRecency.RemoveFirst();
            rimBytes-=cold.Bytes;
        }
        rims.Add(key,bitmap);rimRecency.AddLast(key);rimBytes+=key.Bytes;
    }
    private readonly record struct ClipKey(double Width,double Height,CornerRadius Corners,Matrix3x2 Matrix,CanvasGeometry? Parent);
    private readonly Dictionary<ClipKey,CanvasGeometry> roundedContours=[];
    private CanvasGeometry RoundedClip(double width,double height,CornerRadius corners,Matrix3x2 matrix,CanvasGeometry? parent)
    {
        var key=new ClipKey(width,height,corners,matrix,parent);
        if(roundedContours.TryGetValue(key,out var cached))return cached;
        using var local=Contour(width,height,corners);var world=local.Transform(matrix);
        if(parent!=null){var intersection=world.CombineWith(parent,Matrix3x2.Identity,CanvasGeometryCombine.Intersect);world.Dispose();world=intersection;}
        roundedContours.Add(key,world);return world;
    }
    private void ReleaseRoundedContours(){foreach(var contour in roundedContours.Values)contour.Dispose();roundedContours.Clear();}
    // Retain one frame of WinRT wrappers across GC. We still traverse the live
    // XAML tree on every draw, including nodes that just changed theme or parent.
    private List<DependencyObject> currentTree=[],previousTree=[];
    private sealed record LayoutTransform(WeakReference<FrameworkElement> Parent,Vector3 Offset,Vector2 Size,Vector2 ParentSize,Matrix3x2 Matrix);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement,LayoutTransform> transforms=new();
    private static readonly DependencyProperty TransformProperty=UIElement.RenderTransformProperty;
    private static readonly object Unset=DependencyProperty.UnsetValue;
    private static Matrix3x2 MeasureLocal(FrameworkElement view,FrameworkElement parent)
    {
        var transform=view.TransformToVisual(parent);var origin=transform.TransformPoint(new(0,0));var x=transform.TransformPoint(new(1,0));var y=transform.TransformPoint(new(0,1));
        return new Matrix3x2((float)(x.X-origin.X),(float)(x.Y-origin.Y),(float)(y.X-origin.X),(float)(y.Y-origin.Y),(float)origin.X,(float)origin.Y);
    }
    private Matrix3x2 LocalTransform(FrameworkElement view,FrameworkElement parent,Vector2 size,Vector2 parentSize)
    {
        if(ReferenceEquals(view,parent))return Matrix3x2.Identity;
        var offset=view.ActualOffset;
        // RenderTransform's getter can materialize an identity transform. Only
        // cache a measured layout translation and never infer it from the DIP
        // offset. Fractional DPI and scroll offsets can change the exact matrix.
        var stable=parent is not (ScrollViewer or ScrollContentPresenter)&&
            !HdrCompositionState.IsDynamic(view)&&view.Translation==Vector3.Zero&&
            view.Scale==Vector3.One&&view.Rotation==0&&view.FlowDirection==parent.FlowDirection&&
            ReferenceEquals(view.ReadLocalValue(TransformProperty),Unset);
        if(stable&&transforms.TryGetValue(view,out var cached)&&
            cached.Parent.TryGetTarget(out var owner)&&ReferenceEquals(owner,parent)&&
            cached.Offset==offset&&cached.Size==size&&cached.ParentSize==parentSize)
            return cached.Matrix;

        var matrix=MeasureLocal(view,parent);
        transforms.Remove(view);
        if(stable&&Math.Abs(matrix.M31-offset.X)<=.0001f&&Math.Abs(matrix.M32-offset.Y)<=.0001f&&
            Math.Abs(matrix.M11-1)<=.0001f&&Math.Abs(matrix.M22-1)<=.0001f&&matrix.M21==0&&matrix.M12==0&&
            ReferenceEquals(VisualTreeHelper.GetParent(view),parent))
            transforms.Add(view,new(new(parent),offset,size,parentSize,matrix));
        return matrix;
    }
    private static Rect TransformBounds(Rect value,Matrix3x2 matrix)
    {
        var a=Vector2.Transform(new((float)value.Left,(float)value.Top),matrix);var b=Vector2.Transform(new((float)value.Right,(float)value.Top),matrix);
        var c=Vector2.Transform(new((float)value.Right,(float)value.Bottom),matrix);var d=Vector2.Transform(new((float)value.Left,(float)value.Bottom),matrix);
        var min=Vector2.Min(Vector2.Min(a,b),Vector2.Min(c,d));var max=Vector2.Max(Vector2.Max(a,b),Vector2.Max(c,d));return new(min.X,min.Y,Math.Max(0,max.X-min.X),Math.Max(0,max.Y-min.Y));
    }
    private const long RimBudget=16*1024*1024;
    internal long RimBytes=>rimBytes;
    private readonly ColorManagementProfile srgbProfile=new(CanvasColorSpace.Srgb);
    private readonly ColorManagementProfile scRgbProfile=new(CanvasColorSpace.ScRgb);
    private readonly record struct TextKey(string Text,string Family,float Size,ushort Weight,TextWrapping Wrap,TextTrimming Trim,TextAlignment Align,float Width,float Height,float LineHeight,float Baseline);
    internal HashSet<FrameworkElement> BackgroundExclusions {get;}=[];
    internal HashSet<string> Unsupported {get;}=[];
    internal int Primitives {get;private set;}
    internal long ImageBytes=>images.Values.Sum(x=>x.Bytes);
    internal object CacheState=>new{frameNodes=previousTree.Count,images=images.Count,imageBytes=ImageBytes,opticalBytes=OpticalBytes,rimBytes=RimBytes,geometries=geometries.Count,contours=roundedContours.Count,text=textLayouts.Count,shadows=textShadowMasks.Count,colors=colors.Count};
    // The input XAML branch is hidden in FP16 mode. Its animation facade can
    // lag the actual frame. Compare the matrices used for each material draw and
    // its later, independent bevel pass in the coordinate space of that frame.
    private readonly Dictionary<FrameworkElement,Matrix3x2>? materialDrawsQa=StartupTrace.LocalQa?new():null;
    private readonly Dictionary<FrameworkElement,Matrix3x2>? rimDrawsQa=StartupTrace.LocalQa?new():null;
    private readonly Dictionary<FrameworkElement,float>? materialOpacityQa=StartupTrace.LocalQa?new():null;
    internal float? DrawnOpacityQa(FrameworkElement host)=>materialOpacityQa?.GetValueOrDefault(host);
    internal Rect? DrawnContourQa(FrameworkElement host,FrameworkElement space,bool rim)
    {
        if(materialDrawsQa==null||!materialDrawsQa.TryGetValue(space,out var parent)||
            !Matrix3x2.Invert(parent,out var inverse)||
            !(rim?rimDrawsQa!:materialDrawsQa).TryGetValue(host,out var drawn))return null;
        return TransformBounds(new(0,0,host.ActualWidth,host.ActualHeight),drawn*inverse);
    }
    internal bool IsRimPrepared(FrameworkElement host)
    {
        if(GlassRimBrush.Strength(host) is not {} strength)return false;
        var scale=Math.Clamp(host.XamlRoot?.RasterizationScale??1,2,4);
        var radius=host switch{Border border=>border.CornerRadius.TopLeft,Control control=>control.CornerRadius.TopLeft,Grid grid=>grid.CornerRadius.TopLeft,_=>0};
        return rims.ContainsKey(new((int)Math.Ceiling(host.ActualWidth*scale),(int)Math.Ceiling(host.ActualHeight*scale),radius,scale,strength,UiTheme.Dark));
    }
    internal Matrix3x2 LocalMatrixQa(FrameworkElement view,FrameworkElement parent)=>LocalTransform(view,parent,view.ActualSize,parent.ActualSize);
    internal bool IsImagePrepared(ImageSource? source)=>source!=null&&images.ContainsKey(source);
    internal object TextLayoutState=>textLayouts.Select(x=>new{x.Key.Text,x.Key.Width,x.Key.Height,x.Key.LineHeight,x.Key.Baseline,layout=x.Value.LayoutBounds,ink=x.Value.DrawBounds,lines=x.Value.LineMetrics.Length}).ToArray();
    internal void ReleaseUnderlay()
    {
        snapshot?.Dispose();snapshot=null;refraction.ReleaseGeometry();
    }
    private const long ImageBudget=48*1024*1024;
    private float white=(float)((HdrDisplayProfile.Positive(whiteNits)??80)/80);
    private CanvasRenderTarget? snapshot;
    private readonly GlassRefraction refraction=new(keepRecent:true);
    private static float Linear(byte value)
    {var v=value/255f;return v<=.04045f?v/12.92f:MathF.Pow((v+.055f)/1.055f,2.4f);}
    private readonly Dictionary<Vector4,CanvasSolidColorBrush> colors=[];
    private readonly List<ICanvasBrush> frameBrushes=[];
    private readonly CanvasStrokeStyle roundedStroke=new(){StartCap=CanvasCapStyle.Round,EndCap=CanvasCapStyle.Round,LineJoin=CanvasLineJoin.Round};
    private CanvasSolidColorBrush Color(Windows.UI.Color value,float opacity)
    {
        var key=new Vector4(Linear(value.R)*white,Linear(value.G)*white,Linear(value.B)*white,value.A/255f*opacity);
        if(!colors.TryGetValue(key,out var brush)){brush=CanvasSolidColorBrush.CreateHdr(device,key);colors.Add(key,brush);}return brush;
    }
    private void ReleaseFrameBrushes(){foreach(var brush in frameBrushes)brush.Dispose();frameBrushes.Clear();}
    private void ReleaseColors(){foreach(var brush in colors.Values)brush.Dispose();colors.Clear();}
    private ICanvasBrush? MaterialBrush(Brush? source,float opacity,double width,double height)
    {
        // Transparent XAML hit targets have no pixels to contribute. Keep
        // their input tree, but omit full-window no-op GPU fills.
        if(source==null||opacity<=0||source.Opacity<=0)return null;
        if(source is SolidColorBrush solid)return solid.Color.A==0?null:Color(solid.Color,opacity*(float)solid.Opacity);
        if(source is LinearGradientBrush gradient)
        {
            var stops=gradient.GradientStops.Select(stop=>new CanvasGradientStopHdr{Position=(float)stop.Offset,Color=new(Linear(stop.Color.R)*white,Linear(stop.Color.G)*white,Linear(stop.Color.B)*white,stop.Color.A/255f*opacity*(float)gradient.Opacity)}).ToArray();
            if(stops.Length==0||stops.All(stop=>stop.Color.W==0))return null;
            var edge=gradient.SpreadMethod switch{GradientSpreadMethod.Reflect=>CanvasEdgeBehavior.Mirror,GradientSpreadMethod.Repeat=>CanvasEdgeBehavior.Wrap,_=>CanvasEdgeBehavior.Clamp};
            var brush=CanvasLinearGradientBrush.CreateHdr(device,stops,edge,CanvasAlphaMode.Premultiplied,CanvasColorSpace.ScRgb,CanvasColorSpace.ScRgb,CanvasBufferPrecision.Precision16Float);
            var relative=gradient.MappingMode==BrushMappingMode.RelativeToBoundingBox;
            brush.StartPoint=new((float)(gradient.StartPoint.X*(relative?width:1)),(float)(gradient.StartPoint.Y*(relative?height:1)));
            brush.EndPoint=new((float)(gradient.EndPoint.X*(relative?width:1)),(float)(gradient.EndPoint.Y*(relative?height:1)));
            frameBrushes.Add(brush);
            return brush;
        }
        if(source!=null)Unsupported.Add("brush "+source.GetType().Name);return null;
    }
    internal async Task<bool> PrepareImagesAsync(FrameworkElement root,CancellationToken ct)
    {
        var changed=false;
        // Collect the complete visible set before any eviction or asynchronous load.
        // A poster encountered later in the same layout must stay resident.
        var visible = new HashSet<ImageSource>();
        var missing = new List<(FrameworkElement Image, ImageSource Source)>();
        void Include(DependencyObject element)
        {
            if (element is not FrameworkElement image || image.ActualWidth < 1 || image.ActualHeight < 1) return;
            var source = image switch { Image item => item.Source, Shape { Fill: ImageBrush fill } => fill.ImageSource, _ => null };
            if (source is not (BitmapImage or WriteableBitmap)) return;
            var bounds = image.TransformToVisual(root).TransformBounds(new(0, 0, image.ActualWidth, image.ActualHeight));
            if (bounds.Right <= 0 || bounds.Left >= root.ActualWidth || bounds.Bottom <= 0 || bounds.Top >= root.ActualHeight) return;
            if (visible.Add(source) && !images.ContainsKey(source)) missing.Add((image, source));
        }

        void Gather(DependencyObject node)
        {
            if(node is UIElement { Visibility: Visibility.Collapsed })return;
            if(node is Image or Shape)Include(node);
            var count=VisualTreeHelper.GetChildrenCount(node);
            for(var i=0;i<count;i++)Gather(VisualTreeHelper.GetChild(node,i));
        }
        Gather(root);

        foreach (var (image, source) in missing)
        {
            ct.ThrowIfCancellationRequested();
            CanvasBitmap? loaded=null;
            if(source is BitmapImage fromFile)
            {var path=ArtworkImages.ResolvedFile(fromFile);if(path==null)continue;loaded=await CanvasBitmap.LoadAsync(device,path).AsTask(ct);}
            else if(source is WriteableBitmap pixels)
                loaded=CanvasBitmap.CreateFromBytes(device,pixels.PixelBuffer,pixels.PixelWidth,pixels.PixelHeight,Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
            using var decoded=loaded!;
            if(decoded==null){Unsupported.Add("image source "+source.GetType().Name);continue;}
            var scale=(float)(root.XamlRoot?.RasterizationScale??1);
            var factor=Math.Min(1,Math.Max(image.ActualWidth*scale/decoded.SizeInPixels.Width,image.ActualHeight*scale/decoded.SizeInPixels.Height));
            var w=Math.Max(1,(int)Math.Ceiling(decoded.SizeInPixels.Width*factor));var h=Math.Max(1,(int)Math.Ceiling(decoded.SizeInPixels.Height*factor));
            var bytes=(long)w*h*8;
            if(bytes>ImageBudget){Unsupported.Add("artwork exceeds bounded HDR texture budget");continue;}
            var residentBytes = ImageBytes;
            if (residentBytes + bytes > ImageBudget)
            {
                foreach (var key in images.Keys.Where(key => !visible.Contains(key)).ToArray())
                {
                    var entry = images[key];
                    entry.Bitmap.Dispose();
                    images.Remove(key);
                    residentBytes -= entry.Bytes;
                    if (residentBytes + bytes <= ImageBudget) break;
                }
            }
            if(residentBytes+bytes>ImageBudget){Unsupported.Add("HDR artwork cache budget reached");continue;}
            var target=new CanvasRenderTarget(device,w,h,96,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
            try
            {
                using(var drawing=target.CreateDrawingSession())
                {
                    drawing.Clear(Microsoft.UI.Colors.Transparent);drawing.EffectBufferPrecision=CanvasBufferPrecision.Precision16Float;
                    if(decoded.Format is Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float or Windows.Graphics.DirectX.DirectXPixelFormat.R32G32B32A32Float)
                        drawing.DrawImage(decoded,new Rect(0,0,w,h),decoded.Bounds);
                    else
                    {
                        var inputProfile=srgbProfile;var outputProfile=scRgbProfile;
                        using var linear=new ColorManagementEffect{Source=decoded,SourceColorProfile=inputProfile,OutputColorProfile=outputProfile,BufferPrecision=CanvasBufferPrecision.Precision16Float};
                        using var matched=new ColorMatrixEffect{Source=linear,ColorMatrix=new Matrix5x4{M11=white,M22=white,M33=white,M44=1},ClampOutput=false,BufferPrecision=CanvasBufferPrecision.Precision16Float};
                        drawing.DrawImage(matched,new Rect(0,0,w,h),decoded.Bounds);
                    }
                }
                images[source]=new(target,bytes);changed=true;
            }
            catch{target.Dispose();throw;}
        }
        return changed;
    }
    // Sample a patch in the existing full-resolution FP16 target. Keep the
    // original pixel coordinates so rotation, DPI, UVs and blur alignment
    // are identical to a whole-scene copy. Leave a halo for the filter,
    // refraction, anisotropic stretches and the interpolation footprint.
    private static void CopyGlassBackdrop(CanvasBitmap target,CanvasBitmap frame,Matrix3x2 matrix,double width,double height,float blur)
    {
        var scale=frame.Dpi/96f;
        const int lens=18;
        var bounds=TransformBounds(new Rect(-lens,-lens,width+2*lens,height+2*lens),matrix);
        var halo=4*blur+8;
        var size=frame.SizeInPixels;
        var x=(int)Math.Clamp(Math.Floor((bounds.Left-halo)*scale),0,size.Width);
        var y=(int)Math.Clamp(Math.Floor((bounds.Top-halo)*scale),0,size.Height);
        var right=(int)Math.Clamp(Math.Ceiling((bounds.Right+halo)*scale),0,size.Width);
        var bottom=(int)Math.Clamp(Math.Ceiling((bounds.Bottom+halo)*scale),0,size.Height);
        if(right>x&&bottom>y)target.CopyPixelsFromBitmap(frame,x,y,x,y,right-x,bottom-y);
        else target.CopyPixelsFromBitmap(frame);
    }
    internal void Render(CanvasRenderTarget frame,FrameworkElement root)
    {
        CanvasDrawingSession? drawing=frame.CreateDrawingSession();
        drawing.Clear(Microsoft.UI.Colors.Transparent);
        try{drawing=Draw(drawing,root,(current,view,brush,matrix,clip,opacity)=>
        {
            var state=brush.HdrState;
            var optical=brush.HdrOpticalSource;
            // A moving window can arrive before the new artwork upload.
            // Sample the current FP16 scene until its new local texture is ready.
            if(optical is {} old&&!ReferenceEquals(old.Bitmap.Device,device))optical=null;
            // Stationary page glass reads the already-linear HDR scene, not a
            // separately rasterized XAML viewport with different alpha/coordinates.
            var pageScene=!state.Moving&&optical?.Background!=null&&optical?.Uniform==null;
            // Flush only when a material must sample the frame being drawn.
            // Direct video glass and cached optical inputs do not read this
            // target, so keep their controls in the same Direct2D batch.
            var next=current;
            if(!state.DirectVideo&&!state.Selected&&(optical==null||pageScene))
            {
                current.Dispose();
                if(snapshot==null||snapshot.SizeInPixels!=frame.SizeInPixels||snapshot.Dpi!=frame.Dpi)
                {snapshot?.Dispose();snapshot=new(device,(float)frame.Size.Width,(float)frame.Size.Height,frame.Dpi,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);}
                CopyGlassBackdrop(snapshot,frame,matrix,view.ActualWidth,view.ActualHeight,brush.Blur);
                next=frame.CreateDrawingSession();drawing=next;
            }
            next.EffectBufferPrecision=CanvasBufferPrecision.Precision16Float;
            var radius=view is Border b?b.CornerRadius.TopLeft:view is Grid g?g.CornerRadius.TopLeft:0;
            using(var visible=next.CreateLayer(opacity,clip))
            {
                next.Transform=matrix;
                using var contour=CanvasGeometry.CreateRoundedRectangle(device,0,0,(float)view.ActualWidth,(float)view.ActualHeight,(float)radius,(float)radius);
                using var mask=next.CreateLayer(1,contour);
                var source=pageScene?snapshot:optical?.Bitmap??snapshot;
                if(!state.Selected&&optical?.Uniform is {} uniform)
                    next.FillGeometry(contour,Color(uniform,1));
                else if(!state.DirectVideo&&!state.Selected&&source!=null&&Matrix3x2.Invert(matrix,out var inverse))
                {
                    var sampled=!pageScene&&optical is {} cached?LinearOptical(source,cached.Revision):source;
                    using var blur=new GaussianBlurEffect{Source=sampled,BlurAmount=brush.Blur,Optimization=EffectOptimization.Quality,BorderMode=EffectBorderMode.Hard,BufferPrecision=CanvasBufferPrecision.Precision16Float};
                    refraction.Draw(next,source,pageScene?inverse:optical?.Transform??inverse,(int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),(int)Math.Round(radius),state.Strength,state.Moving,motionRefraction:optical?.Motion,pressure:state.Pressure,edgeWidth:optical?.EdgeWidth??GlassMaterialProfile.ContactWidth,sourceOverride:blur);
                }
                if(!state.Moving){var tint=Color(state.Tint,GlassMaterialProfile.TintOpacity);next.FillGeometry(contour,tint);}
            }
            next.Transform=Matrix3x2.Identity;return next;
        });}
        finally{drawing?.Dispose();ReleaseFrameBrushes();if(colors.Count>256)ReleaseColors();}
    }
    internal CanvasDrawingSession Draw(CanvasDrawingSession drawing,FrameworkElement root,Func<CanvasDrawingSession,FrameworkElement,PlayerGlassBrush,Matrix3x2,Rect,float,CanvasDrawingSession>? material=null)
    {
        var profiling=StartupTrace.LocalQa&&File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory,".hdr-render-profile"));
        var clock=profiling?System.Diagnostics.Stopwatch.StartNew():null;var costs=profiling?new Dictionary<string,double>():null;var visits=0;
        void Cost(string category,double start){if(clock!=null)costs![category]=costs.GetValueOrDefault(category)+clock.Elapsed.TotalMilliseconds-start;}
        var supportsMaterial=material!=null;
        // Unchanged geometry is reused; animation keys still include the exact
        // sampled transform. Trim between frames, never during an active layer.
        if(roundedContours.Count>512)ReleaseRoundedContours();
        materialDrawsQa?.Clear();rimDrawsQa?.Clear();materialOpacityQa?.Clear();
        Primitives=0;Unsupported.Clear();drawing.EffectBufferPrecision=CanvasBufferPrecision.Precision16Float;
        try
        {
            Visit(root,1,new Rect(0,0,root.ActualWidth,root.ActualHeight),root,Matrix3x2.Identity,root.ActualSize,null);
        }
        finally
        {
            previousTree.Clear();
            (currentTree,previousTree)=(previousTree,currentTree);
        }
        void Visit(DependencyObject node,float inherited,Rect clip,FrameworkElement parent,Matrix3x2 parentMatrix,Vector2 parentSize,CanvasGeometry? roundedClip)
        {
            visits++;currentTree.Add(node);
            if(node is not UIElement element||element.Visibility!=Visibility.Visible||element.Opacity<.001)return;
            var pose=node is FrameworkElement posed?HdrCompositionState.Read(posed):default;
            var opacity=inherited*(pose.Opacity??(float)element.Opacity);
            if(opacity<.001)return;
            var nodeMatrix=parentMatrix;var nextParent=parent;var nodeSize=parentSize;
            if(node is FrameworkElement view)
            {
                nodeSize=view.ActualSize;
                if((view.ActualWidth<=0||view.ActualHeight<=0)&&view is not XamlPath)
                {for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)Visit(VisualTreeHelper.GetChild(node,i),opacity,clip,parent,parentMatrix,parentSize,roundedClip);return;}
                var localBounds=view is XamlPath {Data:{} data} ? data.Bounds : new Rect(0,0,view.ActualWidth,view.ActualHeight);
                if(view is XamlPath stroked){var inset=stroked.StrokeThickness;localBounds=new(localBounds.X-inset,localBounds.Y-inset,localBounds.Width+2*inset,localBounds.Height+2*inset);}
                var matrix=(pose.Matrix??LocalTransform(view,parent,nodeSize,parentSize))*parentMatrix;nodeMatrix=matrix;nextParent=view;var bounds=TransformBounds(localBounds,matrix);
                if(bounds.Right<=clip.Left||bounds.Left>=clip.Right||bounds.Bottom<=clip.Top||bounds.Top>=clip.Bottom)return;
                if(node is ScrollViewer or ScrollContentPresenter)clip=Intersection(clip,bounds);
                if(view is Grid {Tag:"FileSourceCard"}&&!UiTheme.Dark)
                {
                    var previous=drawing.Transform;
                    using(var shadowClip=drawing.CreateLayer(opacity,clip)){drawing.Transform=matrix;drawing.DrawImage(FileSourceShadow(view.ActualWidth,view.ActualHeight),-20,-18);drawing.Transform=previous;}
                }
                var corners=view switch{Border border=>border.CornerRadius,Grid grid=>grid.CornerRadius,_=>new CornerRadius(0)};
                if(corners.TopLeft>0||corners.TopRight>0||corners.BottomLeft>0||corners.BottomRight>0)
                {
                    var start=clock?.Elapsed.TotalMilliseconds??0;
                    roundedClip=RoundedClip(view.ActualWidth,view.ActualHeight,corners,matrix,roundedClip);Cost("roundedClip",start);
                }
                var background=BackgroundExclusions.Contains(view)?null:view is Border borderMaterial?borderMaterial.Background:view is Panel panelMaterial?panelMaterial.Background:null;
                if(background is PlayerGlassBrush glass&&material!=null){var start=clock?.Elapsed.TotalMilliseconds??0;drawing=material(drawing,view,glass,matrix,clip,opacity);Cost("material",start);}
                if(materialDrawsQa!=null&&(view is GlassNavigation||background is PlayerGlassBrush&&material!=null))
                {
                    materialDrawsQa[view]=matrix;
                    if(background is PlayerGlassBrush)materialOpacityQa![view]=opacity;
                }
                var saved=drawing.Transform;
                var paintStart=clock?.Elapsed.TotalMilliseconds??0;
                // Layout-only controls still pass their transform and clip to
                // descendants, but need no Direct2D layer of their own.
                var paints=view switch
                {
                    Border b=>VisibleBrush(background)||VisibleBrush(b.BorderBrush),
                    Grid g=>VisibleBrush(background)||VisibleBrush(g.BorderBrush),
                    Panel=>VisibleBrush(background),
                    TextBlock or FontIcon or Microsoft.UI.Xaml.Controls.Image or Shape=>true,
                    _=>false
                };
                if(paints)
                {
                using var roundedLayer=roundedClip!=null?drawing.CreateLayer(1,roundedClip):null;
                using(var layer=bounds.Left<clip.Left||bounds.Top<clip.Top||bounds.Right>clip.Right||bounds.Bottom>clip.Bottom?drawing.CreateLayer(1,clip):null)
                {
                    drawing.Transform=matrix;
                    switch(view)
                    {
                        case Border border:FillCorners(background,border.ActualWidth,border.ActualHeight,border.CornerRadius,opacity);BorderStroke(border.BorderBrush,border.BorderThickness,border.ActualWidth,border.ActualHeight,border.CornerRadius.TopLeft,opacity);break;
                        case Grid grid:FillCorners(background,grid.ActualWidth,grid.ActualHeight,grid.CornerRadius,opacity);BorderStroke(grid.BorderBrush,grid.BorderThickness,grid.ActualWidth,grid.ActualHeight,grid.CornerRadius.TopLeft,opacity);break;
                        case Panel panel:Fill(background,panel.ActualWidth,panel.ActualHeight,panel is Grid g?g.CornerRadius.TopLeft:0,opacity);break;
                        case TextBlock text:Text(text,opacity);break;
                        case FontIcon icon when icon.Foreground is SolidColorBrush iconColor:
                            using(var font=new CanvasTextFormat{FontFamily=icon.FontFamily.Source,FontSize=(float)icon.FontSize,HorizontalAlignment=CanvasHorizontalAlignment.Center,VerticalAlignment=CanvasVerticalAlignment.Center})
                            {var ink=Color(iconColor.Color,opacity);drawing.DrawText(icon.Glyph,new Rect(0,0,icon.ActualWidth,icon.ActualHeight),ink,font);}Primitives++;break;
                        case Image image:Image(image,opacity);break;
                        case XamlPath path:Path(path,opacity);break;
                        case Ellipse ellipse:
                            if(ellipse.Fill is ImageBrush ellipseImage)
                            {
                                using var ellipseClip=CanvasGeometry.CreateEllipse(device,(float)ellipse.ActualWidth/2,(float)ellipse.ActualHeight/2,(float)ellipse.ActualWidth/2,(float)ellipse.ActualHeight/2);
                                using var ellipseLayer=drawing.CreateLayer(1,ellipseClip);
                                ImageSource(ellipseImage.ImageSource,ellipse.ActualWidth,ellipse.ActualHeight,ellipseImage.Stretch,opacity*(float)ellipseImage.Opacity);
                            }
                            else if(ellipse.Fill is SolidColorBrush ellipseColor){var brush=Color(ellipseColor.Color,opacity);drawing.FillEllipse((float)ellipse.ActualWidth/2,(float)ellipse.ActualHeight/2,(float)ellipse.ActualWidth/2,(float)ellipse.ActualHeight/2,brush);Primitives++;}break;
                        case Rectangle rectangle:Fill(rectangle.Fill,rectangle.ActualWidth,rectangle.ActualHeight,rectangle.RadiusX,opacity);break;
                        case Shape shape:Unsupported.Add(shape.GetType().Name);break;
                    }
                    drawing.Transform=saved;
                }
                }
                Cost(view.GetType().Name,paintStart);
            }
            var count=VisualTreeHelper.GetChildrenCount(node);
            for(var i=0;i<count;i++)Visit(VisualTreeHelper.GetChild(node,i),opacity,clip,nextParent,nodeMatrix,nodeSize,roundedClip);
            if(node is TextBox input)
            {
                var saved=drawing.Transform;drawing.Transform=nodeMatrix;
                DrawInput(drawing,input,opacity);drawing.Transform=saved;
            }
            if(node is FrameworkElement rimHost&&GlassRimBrush.Strength(rimHost) is {} rimStrength&&rimStrength>0)
            {
                var start=clock?.Elapsed.TotalMilliseconds??0;
                var saved=drawing.Transform;
                using(var layer=drawing.CreateLayer(1,clip))
                {
                    drawing.Transform=nodeMatrix;
                    Rim(rimHost,rimStrength,opacity);
                    if(rimDrawsQa!=null)rimDrawsQa[rimHost]=nodeMatrix;
                }
                drawing.Transform=saved;
                Cost("rim",start);
            }
        }
        if(clock!=null)StartupTrace.Mark("hdr-tree-timing",new{milliseconds=clock.Elapsed.TotalMilliseconds,visits,costs,rimBytes=RimBytes});
        return drawing;
        bool VisibleBrush(Brush? brush)=>brush!=null&&brush is not PlayerGlassBrush&&brush.Opacity>0&&
            (brush is not SolidColorBrush solid||solid.Color.A>0);
        void BorderStroke(Brush? material,Thickness edge,double width,double height,double rounding,float opacity)
        {
            if(edge.Left+edge.Right+edge.Top+edge.Bottom<=0)return;
            var brush=MaterialBrush(material,opacity,width,height);if(brush==null)return;
            var w=(float)width;var h=(float)height;var radius=(float)rounding;
            if(edge.Left==edge.Right&&edge.Left==edge.Top&&edge.Left==edge.Bottom)
            {var t=(float)edge.Left;drawing.DrawRoundedRectangle(t/2,t/2,Math.Max(0,w-t),Math.Max(0,h-t),Math.Max(0,radius-t/2),Math.Max(0,radius-t/2),brush,t);}
            else
            {
                using var shape=radius>0?CanvasGeometry.CreateRoundedRectangle(device,0,0,w,h,radius,radius):null;
                using var clip=shape==null?null:drawing.CreateLayer(1,shape);
                if(edge.Left>0)drawing.FillRectangle(0,0,(float)edge.Left,h,brush);if(edge.Right>0)drawing.FillRectangle(w-(float)edge.Right,0,(float)edge.Right,h,brush);
                if(edge.Top>0)drawing.FillRectangle(0,0,w,(float)edge.Top,brush);if(edge.Bottom>0)drawing.FillRectangle(0,h-(float)edge.Bottom,w,(float)edge.Bottom,brush);
            }
            Primitives++;
        }
        void Rim(FrameworkElement host,double strength,float opacity)
        {
            if(host.ActualWidth<1||host.ActualHeight<1)return;
            var scale=Math.Clamp(host.XamlRoot?.RasterizationScale??1,2,4);
            var radius=host switch{Border b=>b.CornerRadius.TopLeft,Control c=>c.CornerRadius.TopLeft,Grid g=>g.CornerRadius.TopLeft,_=>0};
            var key=new RimKey((int)Math.Ceiling(host.ActualWidth*scale),(int)Math.Ceiling(host.ActualHeight*scale),radius,scale,strength,UiTheme.Dark);
            if(!rims.TryGetValue(key,out var bitmap))
            {
                var bytes=key.Bytes;if(bytes>RimBudget){Unsupported.Add("HDR rim exceeds bounded texture budget");return;}
                var pixels=key.Rows==key.Height
                    ?GlassRimBrush.SharedRaster(key.Width,key.Height,radius,scale,strength,UiTheme.Dark)
                    :GlassRimProfile.Rasterize(key.Width,key.Height,radius,scale,strength,UiTheme.Dark,packEdges:true);
                var linear=new byte[checked(key.Width*key.Rows*8)];
                void WriteHalf(int at,float value)=>System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(linear.AsSpan(at,2),BitConverter.HalfToUInt16Bits((Half)value));
                float Channel(byte value,float alpha){var v=Math.Clamp(value/255f/alpha,0,1);return(v<=.04045f?v/12.92f:MathF.Pow((v+.055f)/1.055f,2.4f))*white*alpha;}
                for(var pixel=0;pixel<pixels.Length/4;pixel++)
                {
                    var alpha=pixels[pixel*4+3]/255f;if(alpha==0)continue;var at=pixel*8;
                    WriteHalf(at,Channel(pixels[pixel*4+2],alpha));WriteHalf(at+2,Channel(pixels[pixel*4+1],alpha));WriteHalf(at+4,Channel(pixels[pixel*4],alpha));WriteHalf(at+6,alpha);
                }
                bitmap=CanvasBitmap.CreateFromBytes(device,linear,key.Width,key.Rows,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,96,CanvasAlphaMode.Premultiplied);RememberRim(key,bitmap);
            }
            else if(rimRecency.Last?.Value!=key&&rimRecency.FindLast(key) is {} recent)
            {
                rimRecency.Remove(recent);rimRecency.AddLast(recent);
            }
            if(key.Rows==key.Height)
            {
                drawing.DrawImage(bitmap,new Rect(0,0,host.ActualWidth,host.ActualHeight),bitmap.Bounds,opacity);Primitives++;
                return;
            }
            // Preserve the original texel pitch and both contour endpoints.
            // The transparent middle doesn't need an FP16 texture or a draw.
            var rows=key.Rows/2;
            var extent=host.ActualHeight*rows/key.Height;
            drawing.DrawImage(bitmap,new Rect(0,0,host.ActualWidth,extent),new Rect(0,0,key.Width,rows),opacity);
            drawing.DrawImage(bitmap,new Rect(0,host.ActualHeight-extent,host.ActualWidth,extent),new Rect(0,rows,key.Width,rows),opacity);
            Primitives+=2;
        }
        void Fill(Brush? material,double width,double height,double radius,float opacity)
        {
            if(material is PlayerGlassBrush){if(!supportsMaterial)Unsupported.Add("HDR glass material");return;}
            var brush=MaterialBrush(material,opacity,width,height);if(brush==null)return;
            drawing.FillRoundedRectangle(0,0,(float)width,(float)height,(float)radius,(float)radius,brush);Primitives++;
        }
        void FillCorners(Brush? material,double width,double height,CornerRadius corners,float opacity)
        {
            if(corners.TopLeft==corners.TopRight&&corners.TopLeft==corners.BottomLeft&&corners.TopLeft==corners.BottomRight)
            {Fill(material,width,height,corners.TopLeft,opacity);return;}
            if(material is PlayerGlassBrush){if(!supportsMaterial)Unsupported.Add("HDR glass material");return;}
            var brush=MaterialBrush(material,opacity,width,height);if(brush==null)return;
            using var contour=Contour(width,height,corners);drawing.FillGeometry(contour,brush);Primitives++;
        }
        void Text(TextBlock text,float opacity)
        {
            if(text.Foreground is not SolidColorBrush ink){Unsupported.Add("text foreground "+text.Foreground?.GetType().Name);return;}
            var state=new TextState(text);var key=state.Key;
            if(string.IsNullOrEmpty(key.Text)){if(text.Inlines.Count>0)Unsupported.Add("inline text");return;}
            if(!textLayouts.TryGetValue(key,out var layout))
            {
                if(textLayouts.Count>=256){foreach(var old in textLayouts.Values)old.Dispose();textLayouts.Clear();foreach(var mask in textShadowMasks.Values)mask.Dispose();textShadowMasks.Clear();}
                using var format=new CanvasTextFormat{FontFamily=key.Family,FontSize=key.Size,FontWeight=new Windows.UI.Text.FontWeight{Weight=key.Weight},WordWrapping=key.Wrap==TextWrapping.NoWrap?CanvasWordWrapping.NoWrap:CanvasWordWrapping.Wrap,TrimmingGranularity=key.Trim==TextTrimming.None?CanvasTextTrimmingGranularity.None:CanvasTextTrimmingGranularity.Character,TrimmingSign=key.Trim==TextTrimming.None?CanvasTrimmingSign.None:CanvasTrimmingSign.Ellipsis,HorizontalAlignment=key.Align switch{TextAlignment.Center=>CanvasHorizontalAlignment.Center,TextAlignment.Right=>CanvasHorizontalAlignment.Right,_=>CanvasHorizontalAlignment.Left}};
                layout=new CanvasTextLayout(device,key.Text,format,key.Width,key.Height);
                if(key.LineHeight>0){layout.LineSpacing=key.LineHeight;layout.LineSpacingBaseline=key.Baseline;layout.LineSpacingMode=CanvasLineSpacingMode.Uniform;}
                textLayouts.Add(key,layout);
            }
            if(state.Shadow)
            {
                if(!textShadowMasks.TryGetValue(key,out var mask))
                {
                    mask=new CanvasCommandList(device);using(var glyphs=mask.CreateDrawingSession())glyphs.DrawTextLayout(layout,0,0,Microsoft.UI.Colors.White);
                    textShadowMasks.Add(key,mask);
                }
                using var shadow=new ShadowEffect{Source=mask,BlurAmount=4,ShadowColor=Windows.UI.Color.FromArgb(242,0,0,0),BufferPrecision=CanvasBufferPrecision.Precision16Float};
                using var shadowLayer=drawing.CreateLayer(opacity);
                drawing.DrawImage(shadow,(float)state.Padding.Left,(float)state.Padding.Top+1);
            }
            using var bounds=drawing.CreateLayer(1,new Rect(0,0,state.Width+.5,state.Height));
            var brush=Color(ink.Color,opacity);drawing.DrawTextLayout(layout,(float)state.Padding.Left,(float)state.Padding.Top,brush);Primitives++;
        }
        void Image(Image image,float opacity)
        {
            ImageSource(image.Source,image.ActualWidth,image.ActualHeight,image.Stretch,opacity);
        }
        void ImageSource(ImageSource? source,double w,double h,Stretch stretch,float opacity)
        {
            if(source==null)return;
            if(!images.TryGetValue(source,out var entry)){Unsupported.Add("image not prepared "+source.GetType().Name);return;}
            var bitmap=entry.Bitmap;
            var factor=stretch==Stretch.UniformToFill?Math.Max(w/bitmap.SizeInPixels.Width,h/bitmap.SizeInPixels.Height):stretch==Stretch.None?1:Math.Min(w/bitmap.SizeInPixels.Width,h/bitmap.SizeInPixels.Height);
            var rw=stretch==Stretch.Fill?w:bitmap.SizeInPixels.Width*factor;var rh=stretch==Stretch.Fill?h:bitmap.SizeInPixels.Height*factor;
            using var layer=drawing.CreateLayer(1,new Rect(0,0,w,h));
            drawing.DrawImage(bitmap,new Rect((w-rw)/2,(h-rh)/2,rw,rh),bitmap.Bounds,opacity);Primitives++;
        }
        void Path(XamlPath path,float opacity)
        {
            if(path.Data==null)return;
            if(!geometries.TryGetValue(path.Data,out var geometry))
            {if(geometries.Count>=512){foreach(var old in geometries.Values)old.Dispose();geometries.Clear();}geometry=Geometry(path.Data);if(geometry==null){Unsupported.Add("path "+path.Data.GetType().Name);return;}geometries.Add(path.Data,geometry);}
            if(path.Fill is SolidColorBrush fill&&fill.Color.A>0){var brush=Color(fill.Color,opacity);drawing.FillGeometry(geometry,brush);}
            if(path.Stroke is SolidColorBrush stroke&&stroke.Color.A>0&&path.StrokeThickness>0)
            {var brush=Color(stroke.Color,opacity);drawing.DrawGeometry(geometry,brush,(float)path.StrokeThickness,roundedStroke);}
            Primitives++;
        }
    }
    private CanvasGeometry? Geometry(Geometry value)
    {
        if(value is not PathGeometry path)return null;
        using var builder=new CanvasPathBuilder(device);
        builder.SetFilledRegionDetermination(path.FillRule==FillRule.EvenOdd?CanvasFilledRegionDetermination.Alternate:CanvasFilledRegionDetermination.Winding);
        foreach(var figure in path.Figures)
        {
            builder.BeginFigure(new((float)figure.StartPoint.X,(float)figure.StartPoint.Y));
            foreach(var segment in figure.Segments)
            {
                switch(segment)
                {
                    case LineSegment line:builder.AddLine(V(line.Point));break;
                    case BezierSegment bezier:builder.AddCubicBezier(V(bezier.Point1),V(bezier.Point2),V(bezier.Point3));break;
                    case QuadraticBezierSegment quadratic:builder.AddQuadraticBezier(V(quadratic.Point1),V(quadratic.Point2));break;
                    case ArcSegment arc:builder.AddArc(V(arc.Point),(float)arc.Size.Width,(float)arc.Size.Height,(float)(arc.RotationAngle*Math.PI/180),arc.SweepDirection==SweepDirection.Clockwise?CanvasSweepDirection.Clockwise:CanvasSweepDirection.CounterClockwise,arc.IsLargeArc?CanvasArcSize.Large:CanvasArcSize.Small);break;
                    case PolyLineSegment lines:foreach(var point in lines.Points)builder.AddLine(V(point));break;
                    default:Unsupported.Add("path segment "+segment.GetType().Name);break;
                }
            }
            builder.EndFigure(figure.IsClosed?CanvasFigureLoop.Closed:CanvasFigureLoop.Open);
        }
        return CanvasGeometry.CreatePath(builder);
        static Vector2 V(Point point)=>new((float)point.X,(float)point.Y);
    }
    private static Rect Intersection(Rect a,Rect b)=>new(Math.Max(a.Left,b.Left),Math.Max(a.Top,b.Top),Math.Max(0,Math.Min(a.Right,b.Right)-Math.Max(a.Left,b.Left)),Math.Max(0,Math.Min(a.Bottom,b.Bottom)-Math.Max(a.Top,b.Top)));
    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        yield return node;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(node, i)))
                yield return child;
    }
    public void Dispose(){currentTree.Clear();previousTree.Clear();transforms.Clear();foreach(var shadow in fileSourceShadows.Values)shadow.Dispose();fileSourceShadows.Clear();ReleaseRoundedContours();ReleaseOpticalImages();ReleaseFrameBrushes();ReleaseColors();roundedStroke.Dispose();srgbProfile.Dispose();scRgbProfile.Dispose();ReleaseInputLayouts();snapshot?.Dispose();snapshot=null;refraction.Dispose();foreach(var value in rims.Values)value.Dispose();rims.Clear();rimRecency.Clear();rimBytes=0;foreach(var value in images.Values)value.Bitmap.Dispose();images.Clear();foreach(var value in geometries.Values)value.Dispose();geometries.Clear();foreach(var value in textLayouts.Values)value.Dispose();textLayouts.Clear();foreach(var mask in textShadowMasks.Values)mask.Dispose();textShadowMasks.Clear();BackgroundExclusions.Clear();}
}
