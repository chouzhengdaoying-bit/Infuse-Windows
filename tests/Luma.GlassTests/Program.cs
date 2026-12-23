using Luma.App;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Windows.UI;

var folder=Path.GetFullPath(args.FirstOrDefault()??"glass-results");Directory.CreateDirectory(folder);
var rimChecks = GlassRimChecks.Run();
var geometryChecks=new List<object>();
foreach(var dpi in new[]{1d,1.25,1.5,1.75,2,3})
{
    var g=NavigationDockGeometry.Radius;var r=NavigationDockGeometry.LensRadius;
    var capLeft=NavigationDockGeometry.Left(0)+r;
    var right=NavigationDockGeometry.Left(3)+NavigationDockGeometry.LensWidth-r;
    var vertical=NavigationDockGeometry.Inset+r;
    if(Math.Abs((capLeft-g)*dpi)>.001||Math.Abs((right-(NavigationDockGeometry.Width-g))*dpi)>.001||Math.Abs((vertical-g)*dpi)>.001)
        throw new Exception("Dock/selection curved ends are not concentric");
    geometryChecks.Add(new{dpi,inset=NavigationDockGeometry.Inset,lensWidth=NavigationDockGeometry.LensWidth,concentric=true});
}
foreach(var index in Enumerable.Range(0,4))
{
    var x=NavigationDockGeometry.Left(index);var r=NavigationDockGeometry.LensRadius;
    foreach(var dx in new[]{.5f,r,NavigationDockGeometry.LensWidth-.5f})
        if(NavigationDockGeometry.Hit(x+dx,NavigationDockGeometry.Height/2,index)!=index)
            throw new Exception("Selection surface includes an inactive click strip");
}
var previousCenter=72f;
foreach(var center in new[]{72f,100,180,320,432,432,432,340,210,72,72,72})
{
    var drag=NavigationLensMotion.SampleDrag(center,previousCenter,NavigationDockGeometry.LensWidth,NavigationDockGeometry.Inset,72,432);
    if(drag.Scale.X<NavigationLensMotion.HeldScale.X||Math.Abs(drag.Scale.Y-NavigationLensMotion.HeldScale.Y*MathF.Pow(NavigationLensMotion.HeldScale.X/drag.Scale.X,.6f))>.001)
        throw new Exception("Dragging failed to pair horizontal stretch with vertical thinning");
    var release=NavigationLensMotion.Sample(0,drag.Position,new(NavigationDockGeometry.Left(1),5),1,NavigationDockGeometry.LensWidth,drag.Scale);
    if(Vector2.Distance(release.Position,drag.Position)>.001||Vector2.Distance(release.Scale,drag.Scale)>.001)
        throw new Exception("Releasing a held drag jumps its first recovery frame");
    previousCenter=drag.Position.X+NavigationDockGeometry.LensWidth*drag.Scale.X/2;
}
// Release commits the route immediately. Front edge lands first, tail
// catches up. Only a stationary selection press has a symmetric outward pulse.
foreach(var distance in new[]{120f,360f,-120f,-360f})
{
    var start=new Vector2(distance<0?364.5f:4.5f,5);var target=start+new Vector2(distance,0);var direction=Math.Sign(distance);
    var immediate=NavigationLensMotion.Sample(1,start,target,direction,135,Vector2.One);
    if(Math.Abs(immediate.Position.X+135*(immediate.Scale.X-1)/2-start.X)<.3)throw new Exception("Navigation has a charging delay");
    var leading=NavigationLensMotion.Sample(140,start,target,direction,135,Vector2.One);
    var front=direction>0?leading.Position.X+135*leading.Scale.X:leading.Position.X;
    if(Math.Abs(front-(direction>0?target.X+135:target.X))>.02||Math.Abs(leading.Scale.X-1)<.001)throw new Exception("Lens front/tail lost independent settling");
    var arrival=NavigationLensMotion.Sample(NavigationLensMotion.MoveMilliseconds,start,target,direction,135,Vector2.One);
    if(Vector2.Distance(arrival.Position,target)>.02||Vector2.Distance(arrival.Scale,Vector2.One)>.002)throw new Exception("Lens did not finish its recovery");
    for(var ms=0;ms<NavigationLensMotion.MoveMilliseconds;ms++)
    {
        var movingFrame=NavigationLensMotion.Sample(ms,start,target,direction,135,Vector2.One);
        if(Math.Abs(movingFrame.Scale.Y-Math.Pow(movingFrame.Scale.X,-.6))>.001)throw new Exception("Lens axes lost their stretch/compression relationship");
        var frontEdge=direction>0?movingFrame.Position.X+135*movingFrame.Scale.X:movingFrame.Position.X;
        if(ms>=140&&Math.Abs(frontEdge-(direction>0?target.X+135:target.X))>.02)throw new Exception("Leading edge moved again during tail recoil");
    }
    var held=NavigationLensMotion.SamplePress(500,target,135,Vector2.One,Vector2.Zero,true);
    if(Math.Abs(held.Scale.X-NavigationLensMotion.HeldScale.X)>.001||Math.Abs(held.Scale.Y-NavigationLensMotion.HeldScale.Y)>.001||Math.Abs(held.Position.X+135*held.Scale.X/2-(target.X+135/2f))>.02)throw new Exception("Held selection failed to stay expanded symmetrically");
    var press=NavigationLensMotion.SamplePress(45,target,135,Vector2.One,Vector2.Zero,true);
    var release=NavigationLensMotion.SamplePress(0,target,135,press.Scale,press.ScaleVelocity,false);
    if(Vector2.Distance(release.Scale,press.Scale)>.001)throw new Exception("Release jumps from the held geometry");
    var inertia=NavigationLensMotion.SamplePress(5,target,135,press.Scale,press.ScaleVelocity,false);
    if(inertia.Scale.X>=press.Scale.X||inertia.Scale.Y<=press.Scale.Y)throw new Exception("Release discarded held deformation inertia");
    var afterPulse=NavigationLensMotion.SamplePress(NavigationLensMotion.PulseMilliseconds,target,135,held.Scale,Vector2.Zero,false);
    if(Vector2.Distance(afterPulse.Position,target)>.02||afterPulse.Scale!=Vector2.One)throw new Exception("Release failed to settle");
    var interrupted=NavigationLensMotion.Sample(25,start,target,direction,135,Vector2.One);
    var restart=NavigationLensMotion.Sample(0,interrupted.Position,start,-direction,135,interrupted.Scale);
    if(Vector2.Distance(interrupted.Position,restart.Position)>.001||Vector2.Distance(interrupted.Scale,restart.Scale)>.001)throw new Exception("Rapid reversal jumps the lens");
    var landingFrames=Enumerable.Range(140,(int)NavigationLensMotion.MoveMilliseconds-140).Select(ms=>NavigationLensMotion.Sample(ms,start,target,direction,135,Vector2.One)).ToArray();
    var compressed=landingFrames.MinBy(x=>x.Scale.X);
    if(compressed.Scale.X>.94||compressed.Scale.Y<1.04)throw new Exception("Lens does not visibly compress and thicken after contact");
    var reboundRestart=NavigationLensMotion.Sample(0,compressed.Position,start,-direction,135,compressed.Scale);
    if(Vector2.Distance(compressed.Position,reboundRestart.Position)>.001||Vector2.Distance(compressed.Scale,reboundRestart.Scale)>.001)throw new Exception("Interrupting landing compression jumps the lens");
}
using var device=CanvasDevice.GetSharedDevice();
// HDR glass must preserve reference white above 1.0 through both effect graphs.
foreach(var reference in new[]{false,true})
{
    using var hdrSource=new CanvasRenderTarget(device,96,96,96,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
    using var hdrTarget=new CanvasRenderTarget(device,96,96,96,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
    using(var fill=Microsoft.Graphics.Canvas.Brushes.CanvasSolidColorBrush.CreateHdr(device,new Vector4(2.5375f,2.5375f,2.5375f,1)))
    using(var ds=hdrSource.CreateDrawingSession())ds.FillRectangle(0,0,96,96,fill);
    using var optic=new GlassRefraction(reference);
    using(var ds=hdrTarget.CreateDrawingSession())
    {ds.EffectBufferPrecision=CanvasBufferPrecision.Precision16Float;using var clip=Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreateRoundedRectangle(device,0,0,96,96,24,24);using var layer=ds.CreateLayer(1,clip);optic.Draw(ds,hdrSource,Matrix3x2.Identity,96,96,24,0,false,edgeWidth:7);}
    var hdrBytes=hdrTarget.GetPixelBytes();var offset=(48*96+48)*8;
    for(int channel=0;channel<3;channel++)
        if(Math.Abs((float)BitConverter.ToHalf(hdrBytes,offset+channel*2)-2.5375f)>.02f)throw new Exception($"HDR glass reference white clipped: reference={reference}, channel={channel}");
}
var artworkBlurChecks=await ArtworkBlurChecks.Run(device);
var normalMapChecks=GlassNormalMapChecks.Run(device);
await File.WriteAllTextAsync(Path.Combine(folder,"normal-map-sharing.json"),JsonSerializer.Serialize(normalMapChecks,new JsonSerializerOptions{WriteIndented=true}));
// Arrival must not stop the optical texture while waiting for a new blur layer.
foreach(var movement in new[]{NavigationLensMotion.MoveMilliseconds,NavigationLensMotion.PulseMilliseconds})
{
    var before=NavigationLensMotion.SampleOptics(movement-1,movement);
    var after=NavigationLensMotion.SampleOptics(movement+1,movement);
    if(before.Refraction-after.Refraction<.001||before.Refraction-after.Refraction>.03||before.RestOpacity!=0||after.RestOpacity>.001)throw new Exception("Optical arrival has a freeze or a step");
    var prior=NavigationLensMotion.SampleOptics(movement,movement);
    for(var ms=movement+1;ms<=movement+NavigationLensMotion.OpticalReturnMilliseconds;ms++)
    {
        var next=NavigationLensMotion.SampleOptics(ms,movement);
        if(next.Refraction>prior.Refraction||next.RestOpacity<prior.RestOpacity)throw new Exception("Optical return changes direction");
        prior=next;
    }
    if(prior.Refraction!=0||prior.RestOpacity!=1)throw new Exception("Optical handoff is unfinished");
    var interrupted=NavigationLensMotion.SampleOptics(movement+45,movement);
    var restart=NavigationLensMotion.SampleOptics(0,movement,true,interrupted.Refraction,interrupted.RestOpacity);
    if(restart!=interrupted)throw new Exception("Interrupting optical return jumps the texture");
    var held=NavigationLensMotion.SampleOptics(2000,movement,false);
    if(held.Refraction!=1||held.RestOpacity!=0)throw new Exception("Held glass restored blur before release");
}
using var source=new CanvasRenderTarget(device,320,180,96);
using(var draw=source.CreateDrawingSession())
{
    draw.Clear(Color.FromArgb(255,246,246,246));
    for(int x=0;x<320;x+=16)draw.DrawLine(x,0,x,180,Color.FromArgb(255,80,90,100),1);
    for(int y=0;y<180;y+=16)draw.DrawLine(0,y,320,y,Color.FromArgb(255,80,90,100),1);
    draw.FillRectangle(85,20,26,105,Color.FromArgb(255,255,128,0));
    draw.FillRectangle(142,72,60,50,Color.FromArgb(255,15,25,35));
}
using var optics=new GlassRefraction();
using var original=new CanvasRenderTarget(device,212,144,96);
using(var draw=original.CreateDrawingSession())
{draw.Clear(Color.FromArgb(0,0,0,0));using var crop=new Transform2DEffect{Source=source,TransformMatrix=Matrix3x2.CreateTranslation(-40,-16)};draw.DrawImage(crop);}
using var still=new CanvasRenderTarget(device,212,144,96);
using var moving=new CanvasRenderTarget(device,212,144,96);
void Paint(CanvasRenderTarget target,bool motion)
{using var draw=target.CreateDrawingSession();draw.Clear(Color.FromArgb(0,0,0,0));optics.Draw(draw,source,Matrix3x2.CreateTranslation(-40,-16),212,144,72,.2,motion,2);}
Paint(still,false);Paint(moving,true);
var baseline=original.GetPixelBytes();var resting=still.GetPixelBytes();var clear=moving.GetPixelBytes();
double Difference(byte[] a,byte[] b,int x0,int y0,int x1,int y1)
{double value=0;int count=0;for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++){var i=(y*212+x)*4;for(int c=0;c<3;c++){value+=Math.Abs(a[i+c]-b[i+c]);count++;}}return value/count;}
var centre=Difference(baseline,clear,75,55,137,89);
var left=Difference(baseline,clear,1,56,18,89);var top=Difference(baseline,clear,75,1,137,18);
var stateDifference=Difference(resting,clear,1,56,24,89);
var hues=new int[7];
for(var y=0;y<144;y++)for(var x=0;x<212;x++)
{
    if(x>24&&x<188&&y>24&&y<120)continue;
    var i=(y*212+x)*4;double r=clear[i+2],g=clear[i+1],b=clear[i];var high=Math.Max(r,Math.Max(g,b));var low=Math.Min(r,Math.Min(g,b));var delta=high-low;
    if(high<50||delta<high*.25)continue;
    var hue=high==r?(g-b)/delta:high==g?2+(b-r)/delta:4+(r-g)/delta;if(hue<0)hue+=6;
    hues[Math.Min(6,(int)(hue/6*7))]++;
}
if(hues.Count(count=>count>=5)<4)throw new Exception("Glass dispersion collapsed to a red-only fringe");
var monochromeHues=new int[7];
using(var pattern=new CanvasRenderTarget(device,320,180,96))
using(var target=new CanvasRenderTarget(device,212,144,96))
{
    using(var draw=pattern.CreateDrawingSession())
    {
        draw.Clear(Color.FromArgb(255,0,0,0));draw.FillRectangle(160,0,160,180,Color.FromArgb(255,255,255,255));
        for(var x=8;x<320;x+=13)draw.FillRectangle(x,0,1,180,x<160?Color.FromArgb(255,255,255,255):Color.FromArgb(255,0,0,0));
        for(var y=8;y<180;y+=13){draw.FillRectangle(0,y,160,1,Color.FromArgb(255,255,255,255));draw.FillRectangle(160,y,160,1,Color.FromArgb(255,0,0,0));}
    }
    using(var draw=target.CreateDrawingSession())optics.Draw(draw,pattern,Matrix3x2.CreateTranslation(-40,-16),212,144,72,.2,true,2);
    var pixels=target.GetPixelBytes();
    for(var i=0;i<pixels.Length;i+=4)
    {
        var b=(double)pixels[i];var g=(double)pixels[i+1];var r=(double)pixels[i+2];
        var high=Math.Max(r,Math.Max(g,b));var delta=high-Math.Min(r,Math.Min(g,b));
        if(high<50||delta<high*.25)continue;
        var hue=high==r?(g-b)/delta:high==g?2+(b-r)/delta:4+(r-g)/delta;if(hue<0)hue+=6;
        monochromeHues[Math.Min(6,(int)(hue/6*7))]++;
    }
    await target.SaveAsync(Path.Combine(folder,"monochrome-dispersion.png"),CanvasBitmapFileFormat.Png);
    if(monochromeHues.Any(count=>count<3))throw new Exception("Monochrome edges did not produce the full spectral fringe: "+string.Join(',',monochromeHues));
}
if(centre>2||left<3||top<3||stateDifference<1)throw new Exception($"Optics regression: centre={centre}, left={left}, top={top}, states={stateDifference}");
if(clear.Where((_,i)=>i%4==3).Any(a=>a<250))throw new Exception("Glass lost alpha inside the fully covered source");
var opticalReturn=new List<object>();
byte[] PaintReturning(double milliseconds)
{
    var activity=NavigationLensMotion.SampleOptics(milliseconds,NavigationLensMotion.MoveMilliseconds);
    using(var draw=moving.CreateDrawingSession())
    {draw.Clear(Color.FromArgb(0,0,0,0));optics.Draw(draw,source,Matrix3x2.CreateTranslation(-40,-16),212,144,72,.2,true,2,activity.Refraction);}
    var pixels=moving.GetPixelBytes();
    opticalReturn.Add(new{milliseconds,refraction=activity.Refraction,restOpacity=activity.RestOpacity});
    return pixels;
}
var arriving=PaintReturning(NavigationLensMotion.MoveMilliseconds-1);var landed=PaintReturning(NavigationLensMotion.MoveMilliseconds+1);
var arrivalDifference=Difference(arriving,landed,1,56,24,89);
if(arrivalDifference<.02||arrivalDifference>5)throw new Exception("GPU refraction did not relax continuously across arrival");
var completed=PaintReturning(NavigationLensMotion.MoveMilliseconds+NavigationLensMotion.OpticalReturnMilliseconds);
var handoffDifference=Difference(baseline,completed,1,1,211,143);
if(handoffDifference>1)throw new Exception("GPU texture remains bent at live glyph handoff");
foreach(var ms in new[]{110d,160,180,210,240,270,299})PaintReturning(ms);
// Replacing and disposing the page input must not leave a retained native source.
using(var replacement=new CanvasRenderTarget(device,320,180,96))
{using(var draw=replacement.CreateDrawingSession())draw.Clear(Color.FromArgb(255,0,0,0));using var drawTarget=moving.CreateDrawingSession();optics.Draw(drawTarget,replacement,Matrix3x2.Identity,212,144,72,0,true,2);}
Paint(moving,true);
var timing=Stopwatch.StartNew();for(int i=0;i<60;i++)Paint(moving,true);_=moving.GetPixelBytes();timing.Stop();
// Compare both implementations on the same device, including partial alpha.
// Alternating order prevents shader warmup / clock drift from favouring either.
using var referenceOptics=new GlassRefraction(true);
using var referenceTarget=new CanvasRenderTarget(device,212,144,96);
var shaderComparisons=new List<object>();
foreach(var alpha in new byte[]{255,128})
{
    using var pattern=new CanvasRenderTarget(device,320,180,96);
    using(var draw=pattern.CreateDrawingSession())
    {
        draw.Clear(Color.FromArgb(alpha,230,240,250));
        for(int x=0;x<320;x+=13)draw.FillRectangle(x,0,7,180,Color.FromArgb(alpha,(byte)(x%256),90,220));
        draw.FillCircle(160,90,48,Color.FromArgb(alpha,255,125,0));
    }
    foreach(var activity in new[]{0f,.2f,.8f,1f})
    {
        void DrawComparison(GlassRefraction effect,CanvasRenderTarget target)
        {using var draw=target.CreateDrawingSession();draw.Clear(Color.FromArgb(0,0,0,0));effect.Draw(draw,pattern,Matrix3x2.CreateTranslation(-40,-16),212,144,72,.2,true,2,activity);}
        DrawComparison(referenceOptics,referenceTarget);DrawComparison(optics,moving);
        var expected=referenceTarget.GetPixelBytes();var actual=moving.GetPixelBytes();
        var errors=expected.Zip(actual,(a,b)=>Math.Abs(a-b)).Order().ToArray();
        var mean=errors.Average();var p99=errors[(int)(errors.Length*.99)];var max=errors[^1];
        // The old graph rounds seven intermediate alpha/colour shares to UNORM;
        // the fused shader rounds only once. Allow that quantization, not a
        // shifted sampling kernel, changed hue, or lost transparent coverage.
        if(mean>2||p99>4||max>8)throw new Exception($"Fused glass colour/alpha mismatch: {alpha}, {activity}, {mean}, {p99}, {max}");
        shaderComparisons.Add(new{alpha,activity,mean,p99,max});
    }
}
double TimeImplementation(GlassRefraction effect,CanvasRenderTarget target)
{
    using(var draw=target.CreateDrawingSession())effect.Draw(draw,source,Matrix3x2.CreateTranslation(-40,-16),212,144,72,.2,true,2);
    _=target.GetPixelBytes();var watch=Stopwatch.StartNew();
    for(var i=0;i<240;i++){using var draw=target.CreateDrawingSession();effect.Draw(draw,source,Matrix3x2.CreateTranslation(-40,-16),212,144,72,.2,true,2);}
    _=target.GetPixelBytes();return watch.Elapsed.TotalMilliseconds/240;
}
var shaderTimings=new List<object>();
for(var round=0;round<6;round++)
{
    double oldMs,newMs;
    if(round%2==0){oldMs=TimeImplementation(referenceOptics,referenceTarget);newMs=TimeImplementation(optics,moving);}
    else{newMs=TimeImplementation(optics,moving);oldMs=TimeImplementation(referenceOptics,referenceTarget);}
    shaderTimings.Add(new{round,referenceMilliseconds=oldMs,fusedMilliseconds=newMs});
}
Paint(moving,true);
await original.SaveAsync(Path.Combine(folder,"source.png"),CanvasBitmapFileFormat.Png);
await still.SaveAsync(Path.Combine(folder,"resting-optics.png"),CanvasBitmapFileFormat.Png);
await moving.SaveAsync(Path.Combine(folder,"moving-optics.png"),CanvasBitmapFileFormat.Png);
// All materials use the same continuous pressure input; it must not snap
// between the stationary and held shader graphs or settle while held.
var pressureChecks=new List<object>();
byte[] Pressure(float pressure)
{
    using var target=new CanvasRenderTarget(device,212,144,96);
    using(var draw=target.CreateDrawingSession())
        optics.Draw(draw,source,Matrix3x2.CreateTranslation(-40,-16),212,144,72,.2,false,2,pressure:pressure);
    return target.GetPixelBytes();
}
var pressureStart=Pressure(0);var pressureHeld=Pressure(1);
var heldError=pressureHeld.Zip(moving.GetPixelBytes(),(a,b)=>Math.Abs(a-b)).Max();
if(heldError>1)throw new Exception("Shared held optics differ from the dock held optics");
var near=Pressure(.001f);var firstStep=near.Zip(pressureStart,(a,b)=>Math.Abs(a-b)).Average();
if(firstStep>.25)throw new Exception("Shared pressure starts with a discontinuity");
foreach(var pressure in new[]{0f,.25f,.5f,.75f,1f,1f,1f,.75f,.5f,.25f,0f})
{
    var pixels=Pressure(pressure);
    var changed=pixels.Zip(pressureStart,(a,b)=>Math.Abs(a-b)).Average();
    if(pressure==1&&pixels.Zip(pressureHeld,(a,b)=>Math.Abs(a-b)).Max()!=0)throw new Exception("Held material changed while the pointer was held");
    if(pressure>0&&changed<.1)throw new Exception("A shared material lost its pressure refraction");
    pressureChecks.Add(new{pressure,meanChange=changed});
}
var firstJob=GlassRenderWork.TryBegin()??throw new Exception("Glass work was already stopped");
var secondJob=GlassRenderWork.TryBegin()??throw new Exception("Glass work was already stopped");
var drain=GlassRenderWork.StopAsync();
if(drain.IsCompleted||GlassRenderWork.TryBegin()!=null)throw new Exception("Shutdown accepted new render work or skipped an active job");
firstJob.Dispose();firstJob.Dispose();
if(drain.IsCompleted)throw new Exception("Shutdown ignored the remaining render continuation");
secondJob.Dispose();await drain;
if(!GlassRenderWork.StopAsync().IsCompleted)throw new Exception("Completed render drain did not stay completed");
var report=new{renderDrainPassed=true,artworkBlurChecks,pressureChecks,heldError,firstStep,geometryChecks,dragHoldPassed=true,rimChecks,centreDifference=centre,leftDifference=left,topDifference=top,stateDifference,spectralHuePixels=hues,monochromeHuePixels=monochromeHues,arrivalDifference,handoffDifference,opticalReturn,sixtyGpuCropsMilliseconds=timing.Elapsed.TotalMilliseconds,shaderComparisons,shaderTimings};
await File.WriteAllTextAsync(Path.Combine(folder,"results.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine(JsonSerializer.Serialize(report));
