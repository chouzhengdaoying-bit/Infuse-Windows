using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

namespace Luma.App;
public sealed partial class MainWindow
{
    private async Task CheckEpisodeArtworkQaAsync(List<object> report)
    {
        var cards=GlassDescendants(pageHost).OfType<Grid>().Where(x=>x.Name=="EpisodeArtwork").ToArray();
        if(cards.Length<2)throw new InvalidOperationException("Episode artwork fixtures are unavailable");
        foreach(var selected in new[]{false,true})
        {
            var card=cards.First(x=>x.Children.OfType<Border>().Any(b=>b.Name=="EpisodeSelectionOutline")==selected);
            var image=GlassDescendants(card).OfType<Image>().Single();var original=image.Source;
            var source=new WriteableBitmap(32,18);var color=new byte[32*18*4];
            for(var i=0;i<color.Length;i+=4){color[i]=109;color[i+1]=69;color[i+2]=27;color[i+3]=255;}
            using(var stream=source.PixelBuffer.AsStream())await stream.WriteAsync(color);
            source.Invalidate();image.Source=source;
            try
            {
                card.UpdateLayout();await Task.Delay(100,lifetime.Token);
                var rendered=new RenderTargetBitmap();await rendered.RenderAsync(card);
                var pixels=(await rendered.GetPixelsAsync()).ToArray();var width=rendered.PixelWidth;var height=rendered.PixelHeight;
                var scale=width/card.ActualWidth;var inset=Math.Max(1,(int)Math.Round(5*scale));
                int At(int x,int y)=>(y*width+x)*4;
                var center=At(width/2,height/2);
                foreach(var (x,y) in new[]{(inset,height/2),(width-1-inset,height/2),(width/2,inset),(width/2,height-1-inset)})
                {
                    var pixel=At(x,y);
                    if(Enumerable.Range(0,4).Any(channel=>Math.Abs(pixels[pixel+channel]-pixels[center+channel])>3))
                        throw new InvalidOperationException($"Episode art has an inset gap, selected={selected}, point={x},{y}");
                }
                var corner=At(0,0);
                if(pixels[corner+3]>4)throw new InvalidOperationException("Episode art escaped the rounded clip");
                using var output=File.Create(Path.Combine(AppContext.BaseDirectory,$"episode-geometry-{selected}-qa.png"));
                var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,output.AsRandomAccessStream());
                encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)width,(uint)height,96,96,pixels);await encoder.FlushAsync();
                var boundaryPixels=0;
                if(selected)
                {
                    for(var i=0;i<color.Length;i+=4){color[i]=12;color[i+1]=220;color[i+2]=240;}
                    using(var stream=source.PixelBuffer.AsStream())await stream.WriteAsync(color);
                    source.Invalidate();await Task.Delay(100,lifetime.Token);
                    await rendered.RenderAsync(card);var changed=(await rendered.GetPixelsAsync()).ToArray();
                    for(var y=0;y<height;y++)for(var x=0;x<width;x++)
                    {
                        var dx=Math.Max(Math.Abs((x+.5)/scale-card.ActualWidth/2)-(card.ActualWidth/2-17),0);
                        var dy=Math.Max(Math.Abs((y+.5)/scale-card.ActualHeight/2)-(card.ActualHeight/2-17),0);
                        var distance=17-Math.Sqrt(dx*dx+dy*dy);
                        if(distance<-.5||distance>1.3)continue;
                        boundaryPixels++;var index=At(x,y);
                        // RTB's cached edge coverage can differ on fractional
                        // display pixels. Assert the actual premultiplied
                        // orange colour in both captures, independent of that
                        // coverage; a changed picture must never tint the rim.
                        foreach(var sample in new[]{pixels,changed})
                        {
                            var alpha=sample[index+3];
                            if(sample[index]>2||Math.Abs(sample[index+1]-128*alpha/255.0)>2||Math.Abs(sample[index+2]-alpha)>2)
                                throw new InvalidOperationException($"Artwork tinted the selection contour at {x},{y}: pixel={string.Join(',',sample.Skip(index).Take(4))}");
                        }
                    }
                    if(changed[corner+3]>4)throw new InvalidOperationException("Changed artwork escaped the rounded clip");
                    if(boundaryPixels<200)throw new InvalidOperationException("Selection contour fixture is incomplete");
                }
                report.Add(new{scene="episode-artwork-pixels",selected,width,height,noInsetGap=true,roundedClip=true,boundaryPixels});
            }
            finally{image.Source=original;}
        }
    }
}
