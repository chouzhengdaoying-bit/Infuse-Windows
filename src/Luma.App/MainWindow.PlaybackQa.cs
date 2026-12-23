using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;

namespace Luma.App;

public sealed partial class MainWindow
{
    // Opt-in integration regression for popup/glass resource retirement. This
    // exercises the real UI lifecycle; native-only playback cannot cover it.
    private async Task RunPlaybackLifecycleQaAsync()
    {
        var report=new List<object>();var reportPath=Path.Combine(AppContext.BaseDirectory,"playback-lifecycle-qa.json");
        var longRun=File.Exists(Path.Combine(AppContext.BaseDirectory,".long-run-qa"));
        var cycles=longRun&&int.TryParse(Environment.GetEnvironmentVariable("WINFUSE_QA_CYCLES"),out var requestedCycles)?Math.Clamp(requestedCycles,40,120):longRun?40:10;
        var retiredStages=new List<WeakReference>();
        var resources=new List<(double PrivateMiB,int Handles)>();
        bool HasAdvancedAction(string label)
        {
            if(playerAdvanced==null)return false;
            var pending=new Stack<DependencyObject>();pending.Push(playerAdvanced);
            while(pending.TryPop(out var node))
            {
                if(node is Microsoft.UI.Xaml.Controls.Button button&&AutomationProperties.GetName(button)==UiStrings.Get(label))return true;
                if(node is Microsoft.UI.Xaml.Controls.TextBlock text&&text.Text==UiStrings.Get(label))return true;
                for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)pending.Push(VisualTreeHelper.GetChild(node,i));
            }
            return false;
        }
        async Task RequireVendorPage(string page,string expected,string forbidden)
        {
            var ready=Stopwatch.StartNew();
            while(ready.Elapsed<TimeSpan.FromSeconds(3))
            {
                if(playerAdvanced is {IsLoaded:true}&&playerAdvanced.Name==page&&finishPlayerPageTransition==null&&HasAdvancedAction(expected)&&!HasAdvancedAction(forbidden))return;
                await Task.Delay(25,lifetime.Token);
            }
            throw new InvalidOperationException(JsonSerializer.Serialize(new{expectedPage=page,actualPage=playerAdvanced?.Name,loaded=playerAdvanced?.IsLoaded,
                transition=finishPlayerPageTransition!=null,expectedAction=HasAdvancedAction(expected),forbiddenAction=HasAdvancedAction(forbidden)}));
        }
        try
        {
            var path=Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(File.Exists)
                ??throw new InvalidOperationException("A local media fixture is required");
            await SelectQaDisplayAsync();
            var output=WindowsDisplayAdapter.ForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            if(output?.Vendor!=0x10de)throw new InvalidOperationException("Run on an NVIDIA-connected display");
            preferences.Choices["插帧"]="NVIDIA VFG";preferences.Choices["插帧质量"]="高";
            preferences.Choices["RTX Video Super Resolution"]="自动";preferences.Choices["RTX Video HDR"]="自动";
            await Task.Delay(1500,lifetime.Token);
            for(var cycle=0;cycle<cycles;cycle++)
            {
                preferences.Choices["插帧倍数"]="2×";
                await OpenLocalFileAsync(path);await Task.Delay(1500,lifetime.Token);
                ShowPlayerAdvanced("画面增强");await Task.Delay(350,lifetime.Token);
                if(playerAdvanced?.Name!="EnhancementOverview"||HasAdvancedAction("NVIDIA RTX Video Super Resolution")||HasAdvancedAction("AMD VideoSR"))
                    throw new InvalidOperationException("Vendor settings leaked onto the enhancement overview");
                if(Engine.Read("pause")!="yes")throw new InvalidOperationException("Opening player settings did not pause playback");
                var pausedPosition=player.Snapshot.Position;await Task.Delay(200,lifetime.Token);
                if(Math.Abs((player.Snapshot.Position-pausedPosition).TotalSeconds)>.1)throw new InvalidOperationException("Playback advanced while settings were open");
                if(cycle==0)
                {
                    ShowPlayerAdvanced("AMD");await Task.Delay(300,lifetime.Token);
                    await RequireVendorPage("EnhancementAmd","AMD VideoSR","NVIDIA RTX Video Super Resolution");
                    playerAdvancedBack?.Invoke();await Task.Delay(300,lifetime.Token);
                    if(playerAdvanced?.Name!="EnhancementOverview")throw new InvalidOperationException("AMD page did not return to the enhancement overview");
                }
                ShowPlayerAdvanced("NVIDIA");await Task.Delay(300,lifetime.Token);
                await RequireVendorPage("EnhancementNvidia","NVIDIA RTX Video Super Resolution","AMD VideoSR");
                await SetVfgPreferenceAsync("插帧倍数","3×");ShowPlayerAdvanced("NVIDIA");
                await Task.Delay(300,lifetime.Token);
                var parent=playerAdvanced;
                ShowPlayerChoice("插帧倍数",["2×","3×"],v=>SetVfgPreferenceAsync("插帧倍数",v),"3×");
                await Task.Delay(300,lifetime.Token);
                if(playerMenu!=null||playerAdvanced==null||ReferenceEquals(parent,playerAdvanced)||playerAdvancedBack==null||finishPlayerPageTransition!=null)
                    throw new InvalidOperationException("Enhancement choice did not settle in an independent child page");
                playerAdvancedBack();await Task.Delay(300,lifetime.Token);
                if(playerAdvanced?.Name!="EnhancementNvidia")throw new InvalidOperationException("Choice page did not return to its vendor page");
                ClosePlayerAdvanced();
                parent=null;
                // Native fallback uses a popup. The FP16 presenter attaches
                // the decoder chain under a separate transparent UI visual.
                var composed=HdrSceneRequested;
                if(composed)
                {
                    var layers=new
                    {
                        renderer=!hdrSceneFailed&&hdrScene?.Commits>0,
                        liveChain=hdrSceneVideo!=0&&hdrSceneVideo==Engine.SwapChain,
                        inputHidden=hdrXamlVisual?.IsVisible==false,
                        device=ReferenceEquals(hdrSceneDevice,UiCanvasDevice.Current),
                        adapter=Engine.UsesAdapter(output),
                        singlePresenter=smoothHost==null,
                        excludedVideo=videoSurface!=null&&hdrSceneRenderer?.BackgroundExclusions.Contains(videoSurface)==true,
                        excludedRoot=playerOverlay!=null&&hdrSceneRenderer?.BackgroundExclusions.Contains(playerOverlay)==true
                    };
                    if(!layers.renderer||!layers.liveChain||!layers.inputHidden||!layers.device||!layers.adapter||
                       !layers.singlePresenter||!layers.excludedVideo||!layers.excludedRoot)
                        throw new InvalidOperationException("Incomplete video composition: "+JsonSerializer.Serialize(layers));
                }
                else if(hdrSceneFailed||smoothHost?.IsOwnedPopup!=true)
                    throw new InvalidOperationException("Native popup is missing or the FP16 scene failed");
                await player.PlayAsync();ShowPlayerQuickMenu();await Task.Delay(350,lifetime.Token);
                if(Engine.Read("pause")!="no")throw new InvalidOperationException("Quick settings interrupted playback");
                var menuSurface=playerMenu!.Children.OfType<Microsoft.UI.Xaml.Controls.Border>().Single();
                var menuBottom=menuSurface.TransformToVisual(playerOverlay).TransformPoint(new Windows.Foundation.Point(0,menuSurface.ActualHeight)).Y;
                var toolbarTop=playerActionsGlass!.TransformToVisual(playerOverlay).TransformPoint(new Windows.Foundation.Point(0,0)).Y;
                var popupGap=toolbarTop-menuBottom;
                if(popupGap<8||menuSurface.Opacity<.99||Math.Abs(menuSurface.Translation.Y)>.1)throw new InvalidOperationException($"Player menu overlaps the toolbar or did not finish appearing: gap={popupGap:F3}, menuBottom={menuBottom:F3}, toolbarTop={toolbarTop:F3}, opacity={menuSurface.Opacity:F3}, translation={menuSurface.Translation.Y:F3}");
                ClosePlayerMenu();
                menuSurface=null!;
                await ShowPlayerDevicesAsync();await Task.Delay(200,lifetime.Token);ClosePlayerMenu();
                var scenario=!longRun?"normal":(cycle%4) switch{1=>"no-audio",2=>"half-speed",3=>"half-speed-no-audio",_=>"normal"};
                if(scenario.Contains("no-audio"))await Engine.SetAsync("aid","no");
                if(scenario.Contains("half-speed"))await player.SetSpeedAsync(.5);
                var audioId=Engine.Read("aid");var actualSpeed=Engine.Read("speed");
                if(scenario.Contains("no-audio")&&audioId!="no")throw new InvalidOperationException("No-audio scenario retained an audio track");
                if(scenario.Contains("half-speed")&&(!double.TryParse(actualSpeed,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var observedSpeed)||Math.Abs(observedSpeed-.5)>.001))throw new InvalidOperationException("Half-speed scenario did not apply");
                await player.PlayAsync();await Task.Delay(2000,lifetime.Token);
                if(Engine.MotionInterpolationFailure!=null||Engine.VfgGeneratedFrames==0)
                    throw new InvalidOperationException("High 3x stopped: "+Engine.MotionInterpolationFailure);
                var generated=Engine.VfgGeneratedFrames;
                var vsr=Engine.RtxSdkVsrFrames;var hdr=Engine.SourceTrueHdrFrames;
                if(vsr==0||IsDisplayHdrEnabled()&&hdr==0||Engine.RtxSdkFailure!=null)throw new InvalidOperationException("Full enhancement path was not active");
                retiredStages.Add(new WeakReference(playerOverlay!));
                var clock=Stopwatch.StartNew();await ClosePlayerAsync();var closeMs=clock.Elapsed.TotalMilliseconds;
                // Let XAML's deferred UI-affine releases and managed wrappers
                // both retire before considering this cycle complete.
                await Task.Run(()=>{GC.Collect();GC.WaitForPendingFinalizers();});
                await Task.Delay(750,lifetime.Token);
                if(playerOverlay!=null||closingPlayer||pageHost.Children.Count==0)
                    throw new InvalidOperationException("Playback did not return to the detail view");
                using var process=Process.GetCurrentProcess();process.Refresh();
                var privateMiB=process.PrivateMemorySize64/1048576d;var handles=process.HandleCount;resources.Add((privateMiB,handles));
                var gc=GC.GetGCMemoryInfo();var managedHeapMiB=GC.GetTotalMemory(false)/1048576d;
                var managedCommittedMiB=gc.TotalCommittedBytes/1048576d;var managedFragmentedMiB=gc.FragmentedBytes/1048576d;
                var retiredStagesAlive=retiredStages.Count(stage=>stage.IsAlive);
                if(cycle>=10&&retiredStagesAlive>1)throw new InvalidOperationException($"Detached player stages remain rooted: {retiredStagesAlive}");
                report.Add(new{cycle,composed,scenario,audioId,actualSpeed,generated,vsr,hdr,closeMs,privateMiB,localMiB=VideoMemoryAudit.LocalMiB(output),handles,popupGap,managedHeapMiB,managedCommittedMiB,managedFragmentedMiB,retiredStagesAlive,normalMaps=GlassNormalMaps.Describe()});
                await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=false,inProgress=true,report},new JsonSerializerOptions{WriteIndented=true}));
                StartupTrace.Mark("playback-lifecycle-qa-cycle",new{cycle});
            }
            var early=resources.Skip(longRun?10:0).Take(10).ToArray();var late=resources.TakeLast(10).ToArray();
            var memoryGrowthMiB=late.Average(x=>x.PrivateMiB)-early.Average(x=>x.PrivateMiB);var handleGrowth=late.Average(x=>x.Handles)-early.Average(x=>x.Handles);
            if(longRun&&(memoryGrowthMiB>256||handleGrowth>128))throw new InvalidOperationException($"Resource growth exceeded soak bounds: {memoryGrowthMiB:F1} MiB / {handleGrowth:F0} handles");
            await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=true,longRun,cycles,memoryGrowthMiB,handleGrowth,report,scope="Real WinUI video and overlay, High enhancement, settings, devices and return; long cycles include normal, no-audio, half-speed and combined. Managed heap and detached-stage roots are recorded separately from private bytes. Bounded soak, not exhaustive assurance."},new JsonSerializerOptions{WriteIndented=true}));
            StartupTrace.Mark("playback-lifecycle-qa-complete");
        }
        catch(Exception ex)
        {
            await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));
            StartupTrace.Mark("playback-lifecycle-qa-failed");
        }
    }
    private async Task RunFullRegressionQaAsync()
    {
        var stages=new List<object>();var path=Path.Combine(AppContext.BaseDirectory,"full-regression-qa.json");
        try
        {
            foreach(var (name,run,report) in new (string,Func<Task>,string)[]{("pages",RunPageAuditQaAsync,"page-audit-qa.json"),("glass",RunGlassCoverageQaAsync,"glass-coverage-qa.json"),("animation",RunAnimationQaAsync,"animation-qa.json"),("lifecycle",RunPlaybackLifecycleQaAsync,"playback-lifecycle-qa.json")})
            {
                await run();var content=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,report));
                using var result=JsonDocument.Parse(content);
                if(!result.RootElement.TryGetProperty("passed",out var pass)||!pass.GetBoolean())throw new InvalidOperationException(name+" failed: "+content);
                stages.Add(new{name,report});await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,inProgress=true,stages}));
            }
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=true,stages}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,stages,error=ex.ToString()}));}
    }
}
