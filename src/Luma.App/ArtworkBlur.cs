using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Luma.App;

internal static class ArtworkBlur
{
    internal static async Task<SoftwareBitmap> DecodeAsync(IRandomAccessStream input)
    {
        var decoder=await BitmapDecoder.CreateAsync(input);
        // Scale in the decoder, before creating a GPU texture. Scaling is in
        // unrotated coordinates; EXIF orientation is applied afterwards.
        var scale=Math.Min(1, Math.Min(640d/decoder.OrientedPixelWidth,4096d/decoder.OrientedPixelHeight));
        var transform=new BitmapTransform
        {
            ScaledWidth=(uint)Math.Max(1,Math.Round(decoder.PixelWidth*scale)),
            ScaledHeight=(uint)Math.Max(1,Math.Round(decoder.PixelHeight*scale)),
            InterpolationMode=BitmapInterpolationMode.Fant
        };
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,
            transform,ExifOrientationMode.RespectExifOrientation,ColorManagementMode.ColorManageToSRgb);
    }

    internal static async Task<InMemoryRandomAccessStream> CreateAsync(CanvasDevice device,IRandomAccessStream input)
    {
        using var decoded=await DecodeAsync(input);
        using var bitmap=CanvasBitmap.CreateFromSoftwareBitmap(device,decoded);
        var width=decoded.PixelWidth;var height=decoded.PixelHeight;
        var outputScale=Math.Min(640d/width,4096d/height);
        var outputWidth=Math.Max(1,(int)Math.Round(width*outputScale));
        var outputHeight=Math.Max(1,(int)Math.Round(height*outputScale));
        using var target=new CanvasRenderTarget(device,outputWidth,outputHeight,96);
        using var blur=new GaussianBlurEffect{Source=bitmap,BlurAmount=width*.045f,BorderMode=EffectBorderMode.Hard,Optimization=EffectOptimization.Quality};
        using(var drawing=target.CreateDrawingSession())drawing.DrawImage(blur,new Rect(0,0,outputWidth,outputHeight),new Rect(0,0,width,height));
        var output=new InMemoryRandomAccessStream();
        try{await target.SaveAsync(output,CanvasBitmapFileFormat.Png);output.Seek(0);return output;}
        catch{output.Dispose();throw;}
    }
}
