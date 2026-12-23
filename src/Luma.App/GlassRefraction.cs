using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using System.Numerics;
using Windows.Graphics.DirectX;

namespace Luma.App;

// The same bounded GPU optics are used for page/video glass and the moving dock
// lens. The neutral centre passes through; the rounded shoulder bends channels
// by slightly different amounts, so coloured fringes follow actual content.
internal sealed class GlassRefraction : IDisposable
{
    private CanvasBitmap? normals;
    private readonly GlassNormalMaps.WorkingSet fields;
    private readonly PixelShaderEffect? fused;
    private CanvasDevice? checkedDevice;
    private bool fusedSupported;
    private bool disposed;
    private static readonly Lazy<byte[]> shaderCode=new(()=>
    {
        using var stream=typeof(GlassRefraction).Assembly.GetManifestResourceStream("Winfuse.GlassRefraction.cso")??throw new InvalidOperationException("Glass shader resource missing");
        using var bytes=new MemoryStream();stream.CopyTo(bytes);return bytes.ToArray();
    });
    private readonly Transform2DEffect input=new(){InterpolationMode=CanvasImageInterpolation.Linear,BufferPrecision=CanvasBufferPrecision.Precision16Float};
    private static readonly Vector3[] spectrum=[new(1,0,0),new(1,.2f,0),new(1,1,0),new(.2f,1,0),new(0,1,.6f),new(0,.3f,1),new(.65f,0,1)];
    // Cauchy dispersion at 650, 610, 580, 545, 505, 470 and 430 nm,
    // relative to green. Identical samples are used by the fused shader.
    private static readonly float[] wavelengthOffsets=[-.657483f,-.446673f,-.259131f,0,.364603f,.762932f,1.342517f];
    private readonly DisplacementMapEffect[] wavelengths=new DisplacementMapEffect[7];
    private readonly ColorMatrixEffect[] bands=new ColorMatrixEffect[7];
    private CompositeEffect? result;
    private (int Width,int Height,int Radius,float EdgeWidth) geometry;

    public GlassRefraction(bool referenceGraph=false,bool keepRecent=false)
    {
        fields=new(keepRecent);
        if(!referenceGraph)
        {
            fused=new PixelShaderEffect(shaderCode.Value){Source1=input,Source1Mapping=SamplerCoordinateMapping.Offset,Source1Interpolation=CanvasImageInterpolation.Linear,Source2Interpolation=CanvasImageInterpolation.Linear,MaxSamplerOffset=64,BufferPrecision=CanvasBufferPrecision.Precision16Float};
        }
        else EnsureReferenceGraph();
    }
    private void EnsureReferenceGraph()
    {
        if(result!=null)return;
        result=new(){Mode=CanvasComposite.Add,BufferPrecision=CanvasBufferPrecision.Precision16Float};
        var total=spectrum.Aggregate(Vector3.Zero,(sum,color)=>sum+color);
        for(var i=0;i<wavelengths.Length;i++)
        {
            wavelengths[i]=new(){Source=input,Displacement=normals,XChannelSelect=EffectChannelSelect.Red,YChannelSelect=EffectChannelSelect.Green,BufferPrecision=CanvasBufferPrecision.Precision16Float};
            var color=7*spectrum[i]/total;
            bands[i]=new(){Source=wavelengths[i],AlphaMode=CanvasAlphaMode.Premultiplied,BufferPrecision=CanvasBufferPrecision.Precision16Float,ClampOutput=false,ColorMatrix=new Matrix5x4{M11=color.X,M22=color.Y,M33=color.Z,M44=1f/7}};
            result.Sources.Add(bands[i]);
        }
        // Add wavelength energy, rather than screen-blending channels (which
        // biases bright orange glyphs towards red). Seven alpha shares sum to
        // the original coverage; premultiplied energy is accumulated directly.
    }

    public void Draw(CanvasDrawingSession drawing,CanvasBitmap bitmap,Matrix3x2 transform,int width,int height,int radius,double strength,bool moving,float pixelsPerDip=1,float? motionRefraction=null,float pressure=0,float edgeWidth=0,ICanvasImage? sourceOverride=null)
    {
        var edgePixels=edgeWidth*pixelsPerDip;
        if(normals==null||geometry!=(width,height,radius,edgePixels)||!ReferenceEquals(normals.Device,bitmap.Device))
        {
            DisconnectNormals();geometry=(width,height,radius,edgePixels);
            normals=fields.Get(bitmap.Device,width,height,radius,edgePixels);
            foreach(var wavelength in wavelengths)if(wavelength!=null)wavelength.Displacement=normals;
        }
        input.Source=sourceOverride??bitmap;input.TransformMatrix=transform;
        try
        {
        var amount=GlassLensProfile.Displacement(strength,moving)*pixelsPerDip;
        var spread=GlassLensProfile.Dispersion(moving)*pixelsPerDip;
        if(!moving)
        {
            pressure=Math.Clamp(pressure,0,1);
            amount+=(GlassLensProfile.Displacement(strength,true)*pixelsPerDip-amount)*pressure;
            spread+=(GlassLensProfile.Dispersion(true)*pixelsPerDip-spread)*pressure;
        }
        if(edgeWidth>0){amount=Math.Min(amount,10*pixelsPerDip);spread=Math.Min(spread,.85f*pixelsPerDip);}
        // The dock hands the same glyphs back to live XAML at rest. Unbend the
        // moving texture continuously before that handoff, rather than freezing
        // a distorted image and crossfading its displaced edges into the glyphs.
        if(motionRefraction is {} activity){activity=Math.Clamp(activity,0,1);amount*=activity;spread*=activity;}
        if(amount==0&&spread==0)
        {drawing.DrawImage(input);return;}
        if(fused!=null&&!ReferenceEquals(checkedDevice,bitmap.Device))
        {checkedDevice=bitmap.Device;fusedSupported=fused.IsSupported(bitmap.Device);}
        if(fused!=null&&fusedSupported)
        {
            fused.Source2=normals;fused.Properties["amount"]=amount;fused.Properties["spread"]=spread;
            drawing.DrawImage(fused);
        }
        else
        {
            EnsureReferenceGraph();
            for(var i=0;i<wavelengths.Length;i++)wavelengths[i].Amount=Math.Max(0,amount+spread*wavelengthOffsets[i]);
            drawing.DrawImage(result!);
        }
        }
        finally
        {
            // Failed device transitions must not retain a bitmap that its
            // provider is about to replace or release.
            input.Source=null;
        }
    }

    public void Dispose()
    {
        if(disposed)return;disposed=true;
        DisconnectNormals();fields.Dispose();
        fused?.Dispose();result?.Dispose();foreach(var band in bands)band?.Dispose();
        foreach(var wavelength in wavelengths)wavelength?.Dispose();input.Dispose();checkedDevice=null;
    }
    internal void ReleaseGeometry()
    {
        if(normals==null&&fields.Bytes==0)return;
        DisconnectNormals();fields.Clear();
    }
    private void DisconnectNormals()
    {
        if(fused!=null)fused.Source2=null;
        foreach(var wavelength in wavelengths)if(wavelength!=null)wavelength.Displacement=null;
        normals=null;
    }
}
