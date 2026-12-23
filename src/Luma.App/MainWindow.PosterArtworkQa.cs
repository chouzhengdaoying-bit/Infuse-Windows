using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunPosterRoundedQaAsync()
    {
        var report=new List<object>();var appearance=preferences.Choices.GetValueOrDefault("外观");
        try
        {
            await SelectQaDisplayAsync();
            foreach(var theme in new[]{"浅色","深色"})
            {
                preferences.Choices["外观"]=theme;ApplyTheme();InvalidateNavigationPages();
                await CheckPosterArtworkQaAsync(report);
                var episode=items.First(x=>x.Kind==Luma.Core.MediaKind.Episode&&File.Exists(x.Path));OpenDetail(episode);await sceneSlide;
                shell.UpdateLayout();await CheckEpisodeArtworkQaAsync(report);
            }
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"poster-rounded-qa.json"),System.Text.Json.JsonSerializer.Serialize(new{passed=true,report},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"poster-rounded-qa.json"),System.Text.Json.JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()}));}
        finally{if(appearance==null)preferences.Choices.Remove("外观");else preferences.Choices["外观"]=appearance;ApplyTheme();}
    }
    private async Task CheckPosterArtworkQaAsync(List<object> report)
    {
        Navigate("Home");shell.UpdateLayout();await Task.Delay(300,lifetime.Token);
        var local=items.FirstOrDefault(x=>!x.IsDemo&&x.Poster==null&&Path.IsPathFullyQualified(x.Path)&&!x.Path.StartsWith(@"\\")&&File.Exists(x.Path));
        if(local==null)throw new InvalidOperationException("A local video without poster artwork is required");
        var frame=await Luma.Infrastructure.LocalVideoArtworkCache.Shared.ResolveAsync(local,lifetime.Token)??throw new InvalidOperationException("Local video frame artwork unavailable");
        var localCard=GlassDescendants(pageHost).OfType<Microsoft.UI.Xaml.Controls.Button>().First(x=>Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(x).StartsWith(local.Title, StringComparison.Ordinal));
        var localImage=GlassDescendants(localCard).OfType<Image>().Single();
        var extracted=ArtworkImages.Get(frame,360);
        for(var wait=0;wait<100&&(!ReferenceEquals(localImage.Source,extracted)||extracted.PixelWidth==0);wait++)await Task.Delay(100,lifetime.Token);
        if(!ReferenceEquals(localImage.Source,extracted)||extracted.PixelWidth<300)throw new InvalidOperationException("The visible local poster did not replace its placeholder with a video frame");
        Luma.Core.VideoArtworkAnalysis.Result analysis;uint frameWidth,frameHeight;
        using(var input=File.OpenRead(frame))
        {
            var decoder=await BitmapDecoder.CreateAsync(input.AsRandomAccessStream());frameWidth=decoder.PixelWidth;frameHeight=decoder.PixelHeight;
            var data=await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,new BitmapTransform(),ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.ColorManageToSRgb);
            analysis=Luma.Core.VideoArtworkAnalysis.Analyze(data.DetachPixelData(),(int)frameWidth,(int)frameHeight);
        }
        if(analysis.Top>2||analysis.Left>2||frameWidth-analysis.Width>4||frameHeight-analysis.Height>4)throw new InvalidOperationException("Local poster retained baked black matte borders");
        if(analysis.ClippedFraction>.05)throw new InvalidOperationException("Local poster has excessive clipped highlights");
        File.Copy(frame,Path.Combine(AppContext.BaseDirectory,"local-video-poster-qa.jpg"),true);
        report.Add(new{scene="local-video-frame-poster",width=extracted.PixelWidth,height=extracted.PixelHeight,frameWidth,frameHeight,analysis.Score,analysis.ClippedFraction,matteRemoved=true,cached=true});
        var surface=GlassDescendants(pageHost).OfType<Grid>().First(x=>x.Name=="PosterArtwork"&&x.ActualWidth>0&&x.Children.OfType<FrameworkElement>().Any(c=>c.Name=="UnwatchedCornerMarker"));
        var marker=surface.Children.OfType<FrameworkElement>().Single(x=>x.Name=="UnwatchedCornerMarker");
        var image=GlassDescendants(surface).OfType<Image>().Single();var original=image.Source;
        var originalWidth=surface.Width;var originalHeight=surface.Height;var visibility=marker.Visibility;
        var source=new WriteableBitmap(16,24);var color=new byte[16*24*4];
        for(var i=0;i<color.Length;i+=4){color[i]=200;color[i+1]=70;color[i+2]=30;color[i+3]=255;}
        using(var stream=source.PixelBuffer.AsStream())await stream.WriteAsync(color);
        source.Invalidate();image.Source=source;
        try
        {
            foreach(var width in new[]{122d,168d,199.5})foreach(var shown in new[]{false,true})
            {
                surface.Width=width;surface.Height=width*1.5;marker.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
                surface.UpdateLayout();await Task.Delay(80,lifetime.Token);
                var rendered=new RenderTargetBitmap();await rendered.RenderAsync(surface);
                var pixels=(await rendered.GetPixelsAsync()).ToArray();var w=rendered.PixelWidth;var h=rendered.PixelHeight;
                var scale=w/surface.ActualWidth;var radius=17*scale;var checkedPixels=0;var orangePixels=0;
                var orange=UiTheme.Color(Orange);
                for(var y=0;y<Math.Ceiling(radius);y++)for(var x=w-(int)Math.Ceiling(radius);x<w;x++)
                {
                    var distance=Math.Sqrt(Math.Pow(x+.5-(w-radius),2)+Math.Pow(y+.5-radius,2))-radius;
                    var index=(y*w+x)*4;
                    if(distance>1)
                    {
                        checkedPixels++;
                        if(pixels[index+3]>4)throw new InvalidOperationException($"Poster marker escaped the top-right curve: {width}, {shown}, {x},{y}");
                    }
                    else if(shown&&distance< -1&&(x+.5)/scale-(w/scale-26)>(y+.5)/scale+2)
                    {
                        orangePixels++;
                        if(Math.Abs(pixels[index]-orange.B)>3||Math.Abs(pixels[index+1]-orange.G)>3||Math.Abs(pixels[index+2]-orange.R)>3||pixels[index+3]<250)
                            throw new InvalidOperationException("Poster marker lost its solid interior at the rounded corner");
                    }
                }
                if(checkedPixels<15||shown&&orangePixels<20)throw new InvalidOperationException("Poster corner fixture is incomplete");
                report.Add(new{scene="poster-top-right-pixels",width,marker=shown,pixelWidth=w,pixelHeight=h,scale,checkedPixels,orangePixels,rounded=true});
                if(HdrSceneRequested)
                {
                    var device=UiCanvasDevice.Current;
                    using var hdrRenderer=new HdrUiTreeRenderer(device,(float)displayColor.ReferenceWhiteNits);
                    using var hdrFrame=new Microsoft.Graphics.Canvas.CanvasRenderTarget(device,(float)surface.ActualWidth,(float)surface.ActualHeight,(float)(96*scale),Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,Microsoft.Graphics.Canvas.CanvasAlphaMode.Premultiplied);
                    await hdrRenderer.PrepareImagesAsync(surface,lifetime.Token);hdrRenderer.Render(hdrFrame,surface);
                    var hdrPixels=hdrFrame.GetPixelBytes();var hdrW=(int)hdrFrame.SizeInPixels.Width;var hdrH=(int)hdrFrame.SizeInPixels.Height;var outside=0;
                    var centerAt=((hdrH/2)*hdrW+hdrW/2)*8;
                    float Linear(byte value){var channel=value/255f;return(channel<=.04045f?channel/12.92f:MathF.Pow((channel+.055f)/1.055f,2.4f))*(float)displayColor.ReferenceWhiteScale;}
                    var expected=new[]{Linear(30),Linear(70),Linear(200),1f};
                    for(var channel=0;channel<4;channel++)
                        if(Math.Abs((float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(hdrPixels,centerAt+channel*2))-expected[channel])>.015)throw new InvalidOperationException("HDR poster pixels are absent or changed colour");
                    foreach(var right in new[]{false,true})foreach(var bottom in new[]{false,true})
                        for(var localY=0;localY<Math.Ceiling(radius);localY++)for(var localX=0;localX<Math.Ceiling(radius);localX++)
                        {
                            if(Math.Sqrt(Math.Pow(localX+.5-radius,2)+Math.Pow(localY+.5-radius,2))-radius<=1)continue;
                            var px=right?hdrW-1-localX:localX;var py=bottom?hdrH-1-localY:localY;
                            var alpha=(float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(hdrPixels,(py*hdrW+px)*8+6));outside++;
                            if(alpha>.02)throw new InvalidOperationException($"HDR poster escaped its original rounded clip: {width}, {shown}, {px},{py}, alpha={alpha}");
                        }
                    report.Add(new{scene="hdr-poster-four-corner-pixels",width,marker=shown,outside,rounded=true,format="R16G16B16A16Float"});
                }
                if(shown&&width==168)
                {
                    using var output=File.Create(Path.Combine(AppContext.BaseDirectory,"poster-corner-qa.png"));
                    var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,output.AsRandomAccessStream());
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)w,(uint)h,96,96,pixels);await encoder.FlushAsync();
                }
            }
        }
        finally{image.Source=original;surface.Width=originalWidth;surface.Height=originalHeight;marker.Visibility=visibility;}
    }
}
