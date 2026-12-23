using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task CheckResumeReadabilityQaAsync(List<object> report,string appearance)
    {
        var item=items.First(x=>!x.IsDemo) with{PositionSeconds=146,DurationSeconds=1200};
        DrawDetail(item,remember:false);await Task.Delay(150,lifetime.Token);
        var label=GlassDescendants(pageHost).OfType<TextBlock>().Single(x=>x.Name=="DetailPlayLabel");
        var color=((SolidColorBrush)label.Foreground).Color;
        if(UiTheme.Dark?color.R<230||color.G<230||color.B<230:color.R>32||color.G>32||color.B>32)
            throw new InvalidOperationException("Play/resume label did not follow the material theme");
        report.Add(new{scene="resume-theme-readability",appearance,color=new{color.R,color.G,color.B},text=label.Text});
        Navigate("Home",false);await Task.Delay(150,lifetime.Token);
    }
    private async Task CheckPlaybackOverlayReadabilityQaAsync(List<object> report)
    {
        var wasPlaying=player.Snapshot.State==Luma.Core.PlaybackState.Playing;
        ClosePlayerMenu();await player.PauseAsync();TouchPlayer();await Task.Delay(350,lifetime.Token);
        // Pause acknowledgement precedes the final renderer refresh. Establish
        // a stable baseline across readbacks before comparing menu states.
        string? beforePts=null;
        Luma.Infrastructure.VideoFrame? before=null;
        var stableSamples=0;
        for(var attempt=0;attempt<30&&stableSamples<3;attempt++)
        {
            await Task.Delay(100,lifetime.Token);
            var startPts=Engine.Read("time-pos");
            var frame=await Task.Run(()=>Engine.CaptureFrame(640));
            var endPts=Engine.Read("time-pos");
            if(Engine.Read("pause")!="yes")throw new InvalidOperationException("Playback resumed before menu color baseline");
            stableSamples=startPts!=null&&startPts==endPts&&endPts==beforePts?stableSamples+1:0;
            beforePts=endPts;before=frame;
        }
        if(stableSamples<3||before==null)throw new InvalidOperationException("Paused renderer did not settle before menu color baseline");
        async Task<int> ClearBackground(FrameworkElement element)
        {
            var image=new RenderTargetBitmap();await image.RenderAsync(element,640,360);
            var pixels=(await image.GetPixelsAsync()).ToArray();var count=0;
            var right=image.PixelWidth*3/5;
            if(ReferenceEquals(element,playerMenu)&&currentQuickMenu is {} frame)
            {
                var menu=frame.Surface.TransformToVisual(element).TransformBounds(new(0,0,frame.Surface.ActualWidth,frame.Surface.ActualHeight));
                right=Math.Min(right,(int)((menu.Left-16)/element.ActualWidth*image.PixelWidth));
            }
            // This is outside top controls, transport, titles and right menus.
            // A full-window gradient or dismiss-button tint must not reach it.
            for(var y=image.PixelHeight/5;y<image.PixelHeight/3;y+=2)
            for(var x=image.PixelWidth/5;x<right;x+=2)
            {
                var alpha=pixels[(y*image.PixelWidth+x)*4+3];
                if(alpha>1)
                {
                    using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"overlay-alpha-failure-qa.png"));
                    var encoder=await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,stream.AsRandomAccessStream());
                    encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,(uint)image.PixelWidth,(uint)image.PixelHeight,96,96,pixels);await encoder.FlushAsync();
                    throw new InvalidOperationException($"Showing controls shades video outside bounds: {element.Name}/{element.GetType().Name} {element.ActualWidth}x{element.ActualHeight}, bitmap={image.PixelWidth}x{image.PixelHeight}, pixel={x},{y}, alpha={alpha}");
                }
                count++;
            }
            if(count<300)throw new InvalidOperationException("Overlay alpha fixture too small");return count;
        }
        var checkedPixels=await ClearBackground(playerChrome!);
        ShowPlayerQuickMenu();await Task.Delay(400,lifetime.Token);checkedPixels+=await ClearBackground(playerMenu!);
        async Task CheckDismissStates()
        {
            var layer=playerMenu!;var dismiss=GlassDescendants(layer).OfType<Button>().Single(x=>x.Name=="DismissHitTarget");
            foreach(var state in new[]{"PointerOver","Pressed","Normal"})
            {
                if(!VisualStateManager.GoToState(dismiss,state,false))throw new InvalidOperationException("Dismiss target visual state unavailable");
                await Task.Delay(30,lifetime.Token);layer.UpdateLayout();checkedPixels+=await ClearBackground(layer);
                using var renderer=new HdrUiTreeRenderer(UiCanvasDevice.Current,(float)displayColor.ReferenceWhiteNits);
                using var target=new Microsoft.Graphics.Canvas.CanvasRenderTarget(UiCanvasDevice.Current,(float)layer.ActualWidth,(float)layer.ActualHeight,96,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,Microsoft.Graphics.Canvas.CanvasAlphaMode.Premultiplied);
                renderer.Render(target,layer);var data=target.GetPixelBytes();var width=(int)target.SizeInPixels.Width;var height=(int)target.SizeInPixels.Height;
                var right=width*3/5;
                if(currentQuickMenu is {} frame)
                {
                    var bounds=frame.Surface.TransformToVisual(layer).TransformBounds(new(0,0,frame.Surface.ActualWidth,frame.Surface.ActualHeight));right=Math.Min(right,(int)bounds.Left-16);
                }
                var count=0;
                for(var y=(int)height/5;y<(int)height/3;y+=4)
                for(var x=(int)width/5;x<right;x+=4)
                {
                    var alpha=(float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(data,((int)(y*width)+x)*8+6));
                    if(alpha>1f/255)throw new InvalidOperationException("HDR dismiss target shades video while "+state+": "+alpha);count++;
                }
                if(count<300)throw new InvalidOperationException("HDR dismiss pixel fixture too small");
                report.Add(new{scene="dismiss-hover-preserves-picture",state,pixels=count,xamlAndFp16=true});
            }
        }
        await CheckDismissStates();
        ShowPlayerSpeed();await Task.Delay(400,lifetime.Token);checkedPixels+=await ClearBackground(playerMenu!);
        await CheckDismissStates();
        var after=await Task.Run(()=>Engine.CaptureFrame(640));
        if(before.Width!=after.Width||before.Height!=after.Height)throw new InvalidOperationException("Menu changed video render geometry");
        long difference=0;for(var i=0;i<before.Bgra.Length;i+=4)for(var c=0;c<3;c++)difference+=Math.Abs(before.Bgra[i+c]-after.Bgra[i+c]);
        var mean=difference/(double)(before.Width*before.Height*3);
        var afterPts=Engine.Read("time-pos");
        long outside=0, signed=0;var channels=0;
        for(int y=after.Height/5;y<after.Height/3;y++)for(int x=after.Width/5;x<after.Width/2;x++)
        for(int c=0;c<3;c++){var i=(y*after.Width+x)*4+c;var delta=after.Bgra[i]-before.Bgra[i];outside+=Math.Abs(delta);signed+=delta;channels++;}
        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"menu-color-difference-qa.json"),System.Text.Json.JsonSerializer.Serialize(new{beforePts,afterPts,mean,outsideMean=(double)outside/channels,outsideSigned=(double)signed/channels}));
        if(beforePts==null||afterPts==null||beforePts!=afterPts)throw new InvalidOperationException("Paused video timestamp changed during menu interaction");
        if(mean>.1)throw new InvalidOperationException("Menu changed paused renderer colors: "+mean);
        ClosePlayerMenu();if(wasPlaying)await player.PlayAsync();
        report.Add(new{scene="playback-overlay-preserves-picture",checkedPixels,meanRendererDifference=mean,scope="XAML alpha outside controls and paused renderer RGB, separate from external driver overlays"});
    }
}
