using Luma.Core;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Luma.App;

internal static class VideoArtworkFrame
{
    public static async Task<double> ProcessAsync(string path,CancellationToken ct)
    {
        byte[] pixels;int width,height;
        using(var input=File.OpenRead(path))
        {
            var decoder=await BitmapDecoder.CreateAsync(input.AsRandomAccessStream()).AsTask(ct);
            width=(int)decoder.PixelWidth;height=(int)decoder.PixelHeight;
            var data=await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,new BitmapTransform(),ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.ColorManageToSRgb).AsTask(ct);
            pixels=data.DetachPixelData();
        }
        var result=VideoArtworkAnalysis.Analyze(pixels,width,height);
        if(result.Width!=width||result.Height!=height)
        {
            var cropped=new byte[result.Width*result.Height*4];
            for(var y=0;y<result.Height;y++)Buffer.BlockCopy(pixels,((y+result.Top)*width+result.Left)*4,cropped,y*result.Width*4,result.Width*4);
            ct.ThrowIfCancellationRequested();
            using var output=File.Create(path);
            var options=new BitmapPropertySet{{"ImageQuality",new BitmapTypedValue(.90f,Windows.Foundation.PropertyType.Single)}};
            var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId,output.AsRandomAccessStream(),options).AsTask(ct);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,(uint)result.Width,(uint)result.Height,96,96,cropped);
            await encoder.FlushAsync().AsTask(ct);
        }
        return result.Score;
    }
}
