using Microsoft.UI.Xaml;

namespace Luma.App;

public sealed partial class MainWindow
{
    private sealed record NavigationPage(UIElement[] Children,FrameworkElement? GlassSource,string? SettingsCategory=null,bool Collapsed=false,Microsoft.UI.Xaml.Controls.StackPanel? SettingsRows=null);
    // Four library roots; detail/player and source browsers have
    // separate state and lifetimes. Keep callbacks valid by invalidating on data
    // or preferences updates, not by retaining arbitrary navigation history.
    private readonly Dictionary<string,NavigationPage> navigationPages=[];
    private string? renderedLibraryRoute;
    private string? renderedSettingsCategory;
    private bool renderedSettingsCollapsed;
    private long renderedNavigationRevision;
    private bool navigationWarming;
    private long navigationWarmRevision;
    private void InvalidateNavigationPages(){navigationWarmRevision++;navigationPages.Clear();detachedDetailPage=null;}
    private void CacheNavigationPage()
    {
        // Invalidation also invalidates the visible tree. It must not enter
        // the cache again when navigation later detaches that old tree.
        if(renderedLibraryRoute==null||renderedNavigationRevision!=navigationWarmRevision||cachedDetailPage!=null||pageHost.Children.Count==0)return;
        navigationPages[renderedLibraryRoute]=new(pageHost.Children.ToArray(),libraryGlassSource,renderedLibraryRoute=="Settings"?renderedSettingsCategory:null,renderedSettingsCollapsed,settingsRows);
    }
    private bool RestoreNavigationPage()
    {
        if(renderedLibraryRoute==route||currentSourceId!=null||!navigationPages.Remove(route,out var cached))return false;
        if(route=="Settings"&&(cached.SettingsCategory!=settingsCategory||cached.Collapsed!=settingsCollapsed))return false;
        foreach(var child in cached.Children)
        {
            if(child is FrameworkElement element&&element.Parent is Microsoft.UI.Xaml.Controls.Panel parent)
                parent.Children.Remove(child);
            pageHost.Children.Add(child);
        }
        if(route=="Settings")settingsRows=cached.SettingsRows;
        libraryGlassSource=cached.GlassSource;StartupTrace.Mark("navigation-page-reused");return true;
    }
    private async Task WarmNavigationPagesAsync()
    {
        if(navigationWarming||shutdownRunning||(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".animation-cold-qa"))))return;navigationWarming=true;
        var revision=navigationWarmRevision;
        try
        {
            await Task.Delay(1200,lifetime.Token);
            foreach(var destination in new[]{"Search","Files","Settings"})
            {
                bool Busy()=>activePointers.Count>0||glassNavigation?.IsOpticalMoving==true||!sceneSlide.IsCompleted||DateTimeOffset.UtcNow-lastUiInput<TimeSpan.FromMilliseconds(300);
                // Yield between pages at low UI priority so input/layout and
                // the current animation are never queued behind every cold
                // root constructor in the same dispatcher callback.
                do
                {
                    while(Busy())await Task.Delay(150,lifetime.Token);
                    var idle=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    if(!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>idle.TrySetResult()))return;
                    await idle.Task.WaitAsync(lifetime.Token);
                }while(Busy());
                if(shutdownRunning||revision!=navigationWarmRevision||route!="Home"||selected!=null||playerOverlay!=null||overlay!=null)return;
                if(navigationPages.ContainsKey(destination))continue;
                var original=pageHost.Children.ToArray();var source=libraryGlassSource;var originalRows=settingsRows;
                var originalRoute=route;var focus=Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(shell.XamlRoot) as Microsoft.UI.Xaml.Controls.Control;
                // Restore the visible tree before this callback can render.
                // No navigation/history or native media sessions are started.
                try
                {
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    pageHost.Children.Clear();libraryGlassSource=null;route=destination;
                    if(destination=="Search")DrawSearch();else if(destination=="Files")DrawFiles();else DrawSettings();
                    // Merely constructing controls leaves their templates and
                    // first layout on the next click's critical path. Prepare
                    // those here at the real viewport without presenting the
                    // temporary page or triggering a route transition.
                    var size=new Windows.Foundation.Size(shell.ActualWidth,shell.ActualHeight);
                    if(size.Width>0&&size.Height>0)foreach(var element in pageHost.Children.OfType<FrameworkElement>())
                    {element.Measure(size);element.Arrange(new Windows.Foundation.Rect(0,0,size.Width,size.Height));}
                    navigationPages[destination]=new(pageHost.Children.ToArray(),libraryGlassSource,destination=="Settings"?settingsCategory:null,settingsCollapsed,settingsRows);
                    StartupTrace.RecordDuration("navigation-page-prepared-"+destination,clock.Elapsed.TotalMilliseconds);
                }
                finally
                {
                    pageHost.Children.Clear();foreach(var child in original)pageHost.Children.Add(child);
                    route=originalRoute;libraryGlassSource=source;settingsRows=originalRows;focus?.Focus(FocusState.Programmatic);
                }
                await Task.Delay(32,lifetime.Token);
            }
            StartupTrace.Mark("navigation-pages-prepared");
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(System.Runtime.InteropServices.COMException){}
        finally{navigationWarming=false;}
    }
}
