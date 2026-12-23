using Luma.Core;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private bool animationQaRunning;
    // In-process integration exercise of the real views and compositor. It
    // invokes navigation paths, not pointer input; desktop clicks are tested
    // separately. Both markers are absent from distributed packages.
    private async Task RunAnimationQaAsync()
    {
        var report=new List<object>();var clock=Stopwatch.StartNew();
        StopAnimationEnvironment();
        animationQaRunning=true;
        try
        {
            await Task.Delay(3000,lifetime.Token);
            var artworkPath=Path.Combine(AppContext.BaseDirectory,"Assets","local-wide.jpg");
            // Use an unused decode size: 2048 is already a ready hero image,
            // which is correctly eligible for eviction under memory pressure.
            var pendingArtwork=ArtworkImages.Get(artworkPath,1531);
            for(var width=1532;width<1546;width++)_=ArtworkImages.Get(artworkPath,width);
            if(!ReferenceEquals(pendingArtwork,ArtworkImages.Get(artworkPath,1531)))throw new InvalidOperationException("Pending artwork was evicted and decoded twice under cache pressure");
            await Task.Delay(750,lifetime.Token);
            var pressure=Enumerable.Range(1550,24).Select(width=>ArtworkImages.Get(artworkPath,width)).ToArray();
            for(var wait=0;wait<100&&(pendingArtwork.PixelWidth==0||pressure.Any(image=>image.PixelWidth==0));wait++)await Task.Delay(50,lifetime.Token);
            if(pendingArtwork.PixelWidth==0||pressure.Any(image=>image.PixelWidth==0))throw new InvalidOperationException("Artwork fixture did not decode");
            if(ArtworkImages.IsStronglyCached(artworkPath,1531))throw new InvalidOperationException("Artwork fixture did not exceed the strong LRU budget");
            if(!ReferenceEquals(pendingArtwork,ArtworkImages.Get(artworkPath,1531)))throw new InvalidOperationException("Page-retained decoded artwork was decoded a second time after LRU eviction");
            GC.KeepAlive(pressure);
            StartupTrace.Mark("artwork-retained-identity-qa-pass");
            var adapter=await Task.Run(AnimationHardwareState.ReadUiAdapter);
            var environment=new{adapter=adapter.Name,discrete=adapter.Discrete,plugged=AnimationHardwareState.PluggedIn,hz=AnimationHardwareState.RefreshRate(WinRT.Interop.WindowNative.GetWindowHandle(this))};
            async Task Motion(string phase,Action action)
            {
                using var frames=AnimationFrameProbe.Start(phase);
                void Sample(object? sender,object args)=>frames?.Frame(args);
                CompositionTarget.Rendering+=Sample;
                var build=Stopwatch.StartNew();
                try
                {
                    action();var buildMs=build.Elapsed.TotalMilliseconds;
                    await sceneSlide.WaitAsync(TimeSpan.FromSeconds(2),lifetime.Token);
                    var settledMs=build.Elapsed.TotalMilliseconds;
                    if(settledMs<420)await Task.Delay(TimeSpan.FromMilliseconds(420-settledMs),lifetime.Token);
                    if(pageHost.Children.Count==0||!sceneSlide.IsCompleted)throw new InvalidOperationException("Navigation did not settle: "+phase);
                    if(phase=="qa-detail-return"&&(selected!=null||route!="Home"))throw new InvalidOperationException("Detail return did not restore Home");
                    if(phase=="qa-detail-forward"&&selected==null)throw new InvalidOperationException("Detail navigation did not select a media item");
                    report.Add(new{phase,mode=AnimationCadence.Current.ToString(),buildMs,settledMs,over420=settledMs>420,privateMiB=Process.GetCurrentProcess().PrivateMemorySize64/1048576d});
                }
                finally{CompositionTarget.Rendering-=Sample;}
            }
            foreach(var mode in new[]{AnimationPerformanceMode.Balanced,AnimationPerformanceMode.HighPerformance})
            {
                AnimationCadence.Current=mode;
                for(var cycle=0;cycle<3;cycle++)
                {
                    foreach(var destination in new[]{"Files","Settings","Search","Home"})
                        await Motion("qa-dock-"+destination,()=>Navigate(destination,false));
                    if(items.FirstOrDefault(x=>x.HasMetadata) is {} item)
                    {
                        await Motion("qa-detail-forward",()=>OpenDetail(item));
                        await Motion("qa-detail-return",GoBack);
                    }
                }
            }
            var dockGeometry=new List<object>();
            foreach(var destination in new[]{"Home","Files","Settings","Search"})
            {glassNavigation?.Select(destination,false);await Task.Delay(60,lifetime.Token);if(glassNavigation!=null)dockGeometry.Add(glassNavigation.CheckRestingGeometry(VisibleGlassContourQa));}
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"dock-geometry-qa.json"),JsonSerializer.Serialize(dockGeometry,new JsonSerializerOptions{WriteIndented=true}));
            glassNavigation?.Select(route,false);
            for(var i=0;i<120;i++){Navigate(new[]{"Home","Search","Files","Settings"}[i%4],false);await Task.Delay(40,lifetime.Token);}
            await Task.Delay(500,lifetime.Token);Navigate("Home",false);
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"animation-qa.json"),JsonSerializer.Serialize(new{environment,dockGeometry,elapsedSeconds=clock.Elapsed.TotalSeconds,rapidNavigations=120,report,scope="Real WinUI views, navigation lifecycle and Rendering callbacks. Physical per-pixel scanout and pointer invocation are separate tests."},new JsonSerializerOptions{WriteIndented=true}));
            StartupTrace.Mark("animation-qa-complete");
        }
        catch(Exception ex)
        {
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"animation-qa-error.txt"),ex.ToString());
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"animation-qa.json"),JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()}));
        }
        finally{animationQaRunning=false;if(!shutdownRunning)StartAnimationEnvironment();}
    }
}
