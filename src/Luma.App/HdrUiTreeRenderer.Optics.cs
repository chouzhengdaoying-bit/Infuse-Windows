using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using System.Numerics;

namespace Luma.App;

internal sealed partial class HdrUiTreeRenderer
{
    private sealed record OpticalEntry(CanvasRenderTarget Bitmap,long Revision,long Bytes,long Use);
    private readonly Dictionary<CanvasBitmap,OpticalEntry> opticalImages=new(ReferenceEqualityComparer.Instance);
    private const long OpticalBudget=16*1024*1024;
    private long opticalUse;
    internal long OpticalBytes=>opticalImages.Values.Sum(value=>value.Bytes);
    private CanvasBitmap LinearOptical(CanvasBitmap source,long revision)
    {
        if(opticalImages.TryGetValue(source,out var found))
        {
            if(found.Revision==revision){opticalImages[source]=found with{Use=++opticalUse};return found.Bitmap;}
            found.Bitmap.Dispose();opticalImages.Remove(source);
        }
        var bytes=(long)source.SizeInPixels.Width*source.SizeInPixels.Height*8;
        if(bytes>OpticalBudget)return source;
        while(OpticalBytes+bytes>OpticalBudget&&opticalImages.Count>0)
        {var oldest=opticalImages.MinBy(value=>value.Value.Use);oldest.Value.Bitmap.Dispose();opticalImages.Remove(oldest.Key);}
        var target=new CanvasRenderTarget(device,source.SizeInPixels.Width,source.SizeInPixels.Height,96,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
        try
        {
            using(var draw=target.CreateDrawingSession())
            {
                draw.Clear(Microsoft.UI.Colors.Transparent);draw.EffectBufferPrecision=CanvasBufferPrecision.Precision16Float;
                using var linear=new ColorManagementEffect{Source=source,SourceColorProfile=srgbProfile,OutputColorProfile=scRgbProfile,BufferPrecision=CanvasBufferPrecision.Precision16Float};
                using var matched=new ColorMatrixEffect{Source=linear,ColorMatrix=new Matrix5x4{M11=white,M22=white,M33=white,M44=1},ClampOutput=false,BufferPrecision=CanvasBufferPrecision.Precision16Float};
                draw.DrawImage(matched);
            }
            opticalImages.Add(source,new(target,revision,bytes,++opticalUse));return target;
        }
        catch{target.Dispose();throw;}
    }
    private void ReleaseOpticalImages(){foreach(var value in opticalImages.Values)value.Bitmap.Dispose();opticalImages.Clear();}
}
