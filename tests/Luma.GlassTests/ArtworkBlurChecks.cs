using Luma.App;
using Microsoft.Graphics.Canvas;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

internal static class ArtworkBlurChecks
{
    public static async Task<object> Run(CanvasDevice device)
    {
        var results=new List<object>();
        foreach(var (w,h,orientation,dpi) in new[]{(4096,2048,1,96),(320,160,1,96),(2048,4096,6,96),(4096,2048,1,300)})
        {
            using var input=new InMemoryRandomAccessStream();
            var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId,input);
            var pixels=new byte[w*h*4];
            for(var y=0;y<h;y++)for(var x=0;x<w;x++)
            {
                var i=(y*w+x)*4;var bright=(x/(w/16))%2==0;
                pixels[i]=(byte)(bright?230:30);pixels[i+1]=(byte)(y*255/h);pixels[i+2]=(byte)(bright?30:230);pixels[i+3]=255;
            }
            encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,(uint)w,(uint)h,dpi,dpi,pixels);
            if(orientation!=1)await encoder.BitmapProperties.SetPropertiesAsync(new BitmapPropertySet
            { ["System.Photo.Orientation"]=new BitmapTypedValue((ushort)orientation,Windows.Foundation.PropertyType.UInt16) });
            await encoder.FlushAsync();input.Seek(0);
            var source=await BitmapDecoder.CreateAsync(input);
            if(orientation==6&&source.OrientedPixelWidth!=h)throw new Exception("EXIF test fixture did not retain rotation");
            input.Seek(0);
            using var decoded=await ArtworkBlur.DecodeAsync(input);
            var expectedHeight=(int)Math.Round(640d*source.OrientedPixelHeight/source.OrientedPixelWidth);
            var decodedWidth=Math.Min(640,(int)source.OrientedPixelWidth);
            var decodedHeight=(int)Math.Round((double)decodedWidth*source.OrientedPixelHeight/source.OrientedPixelWidth);
            if(decoded.PixelWidth!=decodedWidth||decoded.PixelHeight!=decodedHeight||decoded.BitmapAlphaMode!=BitmapAlphaMode.Premultiplied)
                throw new Exception("Blur decode lost bounded geometry, orientation or premultiplied alpha");
            input.Seek(0);
            using var output=await ArtworkBlur.CreateAsync(device,input);
            using var blurred=await CanvasBitmap.LoadAsync(device,output);
            if(blurred.SizeInPixels.Width!=640||blurred.SizeInPixels.Height!=expectedHeight)throw new Exception("Blur output size changed");
            var data=blurred.GetPixelBytes();
            var row=expectedHeight/2;var centre=(row*640+320)*4;
            // Fine stripes must actually mix, retaining smooth color and a
            // fully opaque image rather than producing tiny nearest blocks.
            if(data[centre]<60||data[centre]>200||data[centre+2]<60||data[centre+2]>200||data[centre+3]!=255)
                throw new Exception("Blur did not smoothly combine neighboring pixels");
            results.Add(new{sourceWidth=w,sourceHeight=h,orientation,dpi,decodedWidth=decoded.PixelWidth,decodedHeight=decoded.PixelHeight,
                uploadedBytes=decoded.PixelWidth*(long)decoded.PixelHeight*4,originalUploadBytes=w*(long)h*4});
        }
        using var broken=new InMemoryRandomAccessStream();
        try{using var invalid=await ArtworkBlur.DecodeAsync(broken);throw new Exception("Corrupt artwork accepted");}
        catch(System.Runtime.InteropServices.COMException){}
        return results;
    }
}
