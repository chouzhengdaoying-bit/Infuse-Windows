using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunHdrUiQaAsync()
    {
        if(File.Exists(Path.Combine(AppContext.BaseDirectory,".hdr-surface-qa"))){await RunHdrSurfaceQaAsync();return;}
        var report=Path.Combine(AppContext.BaseDirectory,"hdr-ui-qa.json");
        try
        {
            var profile=ReadDisplayColor();
            var white=(float)profile.ReferenceWhiteNits;
            var device=UiCanvasDevice.Current;
            using var target=new HdrUiSwapChain(device,512,128,96,white);
            target.Panel.Width=512;target.Panel.Height=128;
            target.Panel.HorizontalAlignment=Microsoft.UI.Xaml.HorizontalAlignment.Center;
            target.Panel.VerticalAlignment=Microsoft.UI.Xaml.VerticalAlignment.Center;
            shell.Children.Add(target.Panel);
            try
            {
                target.Draw(null,ds=>
                {
                    foreach(var (x,value) in new[]{(0,0f),(128,1f),(256,2f),(384,5f)})
                    {using var brush=CanvasSolidColorBrush.CreateHdr(device,new Vector4(value,value,value,1));ds.FillRectangle(x,0,128,128,brush);}
                });
                await Task.Delay(300,lifetime.Token);
                var bytes=target.ReadBackBufferQa();
                var values=new[]{64,192,320,448}.Select(x=>(float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(bytes,(64*512+x)*8))).ToArray();
                if(values.Where((v,i)=>Math.Abs(v-new[]{0,1,2,5}[i])>.02).Any())throw new InvalidOperationException("DXGI HDR back buffer clipped or changed linear values: "+string.Join(",",values));
                using var sdr=CanvasBitmap.CreateFromColors(device,[Windows.UI.Color.FromArgb(255,255,255,255)],1,1);
                target.Draw(sdr);await Task.Delay(100,lifetime.Token);
                var matched=target.ReadBackBufferQa();
                var reference=(float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(matched,0));
                if(Math.Abs(reference-white/80)>.02)throw new InvalidOperationException("HDR UI white does not match the Windows reference white: "+reference);
                // Measure the existing XAML readback route before choosing a
                // migration strategy. It is not installed as a production loop.
                shell.Children.Remove(target.Panel);
                var readbacks=new List<double>();
                for(var i=0;i<12;i++)
                {
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    var capture=new RenderTargetBitmap();await capture.RenderAsync(shell);
                    var pixels=await capture.GetPixelsAsync();
                    readbacks.Add(clock.Elapsed.TotalMilliseconds);
                }
                target.AttachToWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
                var dpi=(float)(96*(shell.XamlRoot?.RasterizationScale??1));
                target.Resize((float)shell.ActualWidth,(float)shell.ActualHeight,dpi);
                using var renderer=new HdrUiTreeRenderer(device,white);
                using var scene=new CanvasRenderTarget(device,(float)shell.ActualWidth,(float)shell.ActualHeight,dpi,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
                await Task.Delay(1000,lifetime.Token);await renderer.PrepareImagesAsync(shell,lifetime.Token);
                var gpuFrames=new List<double>();
                for(var i=0;i<24;i++)
                {
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    renderer.Render(scene,shell);target.Draw(null,drawing=>drawing.DrawImage(scene));
                    gpuFrames.Add(clock.Elapsed.TotalMilliseconds);await Task.Delay(16,lifetime.Token);
                }
                await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=true,pid=Environment.ProcessId,adapter=connectedPlaybackAdapter?.Name,hdr=profile.ColorKind,display=profile,referenceWhiteNits=white,targetFormat=target.Format.ToString(),target.ColorSpaceApplied,backBufferBytes=target.BackBufferBytes,linearValues=values,matchedWhite=reference,presents=target.Presents,xamlReadbackMilliseconds=readbacks,nativeComposition=true,uiPrimitives=renderer.Primitives,unsupported=renderer.Unsupported,hdrArtworkBytes=renderer.ImageBytes,gpuRenderMilliseconds=gpuFrames,scope="HDR DXGI backend verified; full UI integration not yet complete"},new JsonSerializerOptions{WriteIndented=true}));
                var until=DateTimeOffset.UtcNow.AddSeconds(60);
                while(DateTimeOffset.UtcNow<until&&!shutdownRunning)
                {renderer.Render(scene,shell);target.Draw(null,drawing=>drawing.DrawImage(scene));await Task.Delay(16,lifetime.Token);}
            }
            finally{shell.Children.Remove(target.Panel);}
        }
        catch(Exception ex){await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,error=ex.ToString()}));}
    }
    private async Task RunHdrSurfaceQaAsync()
    {
        var report=Path.Combine(AppContext.BaseDirectory,"hdr-surface-qa.json");
        try
        {
            var profile=ReadDisplayColor();var device=UiCanvasDevice.Current;
            var window=WinRT.Interop.WindowNative.GetWindowHandle(this);
            using var target=new HdrUiSurface(device,window,512,128,96);
            using var test=new CanvasRenderTarget(device,512,128,96,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
            using(var ds=test.CreateDrawingSession())
            {
                ds.Clear(Microsoft.UI.Colors.Transparent);
                foreach(var (x,value) in new[]{(0,0f),(128,1f),(256,2f),(384,5f)})
                {using var brush=CanvasSolidColorBrush.CreateHdr(device,new Vector4(value,value,value,1));ds.FillRectangle(x,0,128,128,brush);}
            }
            var pixels=target.Draw(test,true)!;
            var values=new[]{64,192,320,448}.Select(x=>(float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(pixels,(64*512+x)*8))).ToArray();
            if(values.Where((v,i)=>Math.Abs(v-new[]{0,1,2,5}[i])>.02).Any())throw new InvalidOperationException("Native HDR composition surface clipped linear values: "+string.Join(",",values));
            var dpi=(float)(96*(shell.XamlRoot?.RasterizationScale??1));
            var width=(int)Math.Ceiling(shell.ActualWidth*dpi/96);var height=(int)Math.Ceiling(shell.ActualHeight*dpi/96);
            target.Resize(width,height,dpi);
            using var scene=new CanvasRenderTarget(device,(float)shell.ActualWidth,(float)shell.ActualHeight,dpi,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
            using var renderer=new HdrUiTreeRenderer(device,(float)profile.ReferenceWhiteNits);
            await renderer.PrepareImagesAsync(shell,lifetime.Token);
            var timings=new List<double>();
            for(var i=0;i<24;i++)
            {
                var watch=System.Diagnostics.Stopwatch.StartNew();renderer.Render(scene,shell);target.Draw(scene);timings.Add(watch.Elapsed.TotalMilliseconds);
                await Task.Delay(16,lifetime.Token);
            }
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=true,pid=Environment.ProcessId,display=profile,adapter=connectedPlaybackAdapter?.Name,format="R16G16B16A16Float",linearValues=values,surfaceBytes=target.SurfaceBytes,commits=target.Commits,hdrArtworkBytes=renderer.ImageBytes,primitives=renderer.Primitives,unsupported=renderer.Unsupported,renderAndCommitMilliseconds=timings,scope="Native FP16 composition surface backend; full UI integration pending"},new JsonSerializerOptions{WriteIndented=true}));
            var until=DateTimeOffset.UtcNow.AddSeconds(60);
            while(DateTimeOffset.UtcNow<until&&!shutdownRunning)
            {renderer.Render(scene,shell);target.Draw(scene);await Task.Delay(16,lifetime.Token);}
        }
        catch(Exception ex){await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,error=ex.ToString()}));}
    }
}
