using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Graphics.DirectX;
namespace Luma.App;
public sealed partial class MainWindow
{
    private readonly bool hdrPreviewQa=Environment.GetEnvironmentVariable("WINFUSE_HDR_PREVIEW_QA")=="1";
    private bool hdrPreviewSaving;
    private DateTimeOffset hdrPreviewSaved;
    private async void SaveHdrPreviewQa()
    {
        if(!hdrPreviewQa||hdrPreviewSaving||hdrSceneFrame==null||hdrSceneDevice==null||DateTimeOffset.UtcNow-hdrPreviewSaved<TimeSpan.FromSeconds(2))return;
        hdrPreviewSaving=true;hdrPreviewSaved=DateTimeOffset.UtcNow;
        try
        {
            var scale=(float)(80/displayColor.ReferenceWhiteNits);
            using var matched=new ColorMatrixEffect{Source=hdrSceneFrame,ColorMatrix=new Matrix5x4{M11=scale,M22=scale,M33=scale,M44=1},BufferPrecision=CanvasBufferPrecision.Precision16Float};
            using var linear=new ColorManagementProfile(CanvasColorSpace.ScRgb);
            using var srgb=new ColorManagementProfile(CanvasColorSpace.Srgb);
            using var converted=new ColorManagementEffect{Source=matched,SourceColorProfile=linear,OutputColorProfile=srgb};
            using var output=new CanvasRenderTarget(hdrSceneDevice,(float)hdrSceneFrame.Size.Width,(float)hdrSceneFrame.Size.Height,hdrSceneFrame.Dpi,DirectXPixelFormat.B8G8R8A8UIntNormalized,CanvasAlphaMode.Premultiplied);
            using(var ds=output.CreateDrawingSession()){ds.Clear(Microsoft.UI.Colors.Transparent);ds.DrawImage(converted);}
            if(glassNavigation!=null)
            {
                var rows=new List<object>();
                void Scan(Microsoft.UI.Xaml.DependencyObject node)
                {
                    if(node is Microsoft.UI.Xaml.Controls.Border border&&border.Background is PlayerGlassBrush brush)
                    {
                        var optical=brush.HdrOpticalSource;var bytes=optical?.Bitmap.GetPixelBytes();
                        rows.Add(new{w=border.ActualWidth,h=border.ActualHeight,tint=brush.HdrState.Tint.ToString(),selected=brush.HdrState.Selected,source=optical?.Bitmap.SizeInPixels,transform=optical?.Transform.ToString(),sample=bytes?.Take(16).ToArray()});
                    }
                    for(int i=0;i<Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);i++)Scan(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node,i));
                }
                Scan(glassNavigation);File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"hdr-ui-preview.json"),System.Text.Json.JsonSerializer.Serialize(rows));
            }
            await output.SaveAsync(Path.Combine(AppContext.BaseDirectory,"hdr-ui-preview.png"),CanvasBitmapFileFormat.Png);
        }
        catch(Exception ex){StartupTrace.Mark("hdr-preview-qa-failed",new{error=ex.Message});}
        finally{hdrPreviewSaving=false;}
    }
}
