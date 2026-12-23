using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunPageAuditQaAsync()
    {
        var report=new List<object>();var path=Path.Combine(AppContext.BaseDirectory,"page-audit-qa.json");
        var originalLanguage=UiStrings.Language;var originalCategory=settingsCategory;var originalCollapsed=settingsCollapsed;
        try
        {
            await SelectQaDisplayAsync();
            foreach(var language in new[]{"en","zh-CN"})
            {
                UiStrings.Use(language);InvalidateNavigationPages();
                foreach(var destination in new[]{"Home","Files","Search","Library","Movies","TV Shows","Other","Favorites","Recent","Unwatched","Playlists","Collections","Add Source"})
                {
                    var clock=Stopwatch.StartNew();Navigate(destination,false);var buildMs=clock.Elapsed.TotalMilliseconds;
                    await Task.Delay(250,lifetime.Token);shell.UpdateLayout();
                    if(pageHost.Children.Count==0)throw new InvalidOperationException("Empty page: "+destination);
                    var hdrIcons=HdrSceneRequested?await CheckHdrIconsQaAsync(shell):null;
                    report.Add(new{language,destination,buildMs,hdrIcons});
                }
                foreach(var (category,_) in settingCategories)
                foreach(var collapsed in new[]{false,true})
                {
                    settingsCategory=category;settingsCollapsed=collapsed;InvalidateNavigationPages();var clock=Stopwatch.StartNew();Navigate("Settings",false);
                    var buildMs=clock.Elapsed.TotalMilliseconds;await Task.Delay(100,lifetime.Token);shell.UpdateLayout();
                    if(settingsRows?.IsLoaded!=true||settingsRows.Children.Count==0)throw new InvalidOperationException("Empty settings category: "+category);
                    var hdrIcons=HdrSceneRequested?await CheckHdrIconsQaAsync(shell):null;
                    report.Add(new{language,destination="Settings",category,collapsed,buildMs,rows=settingsRows.Children.Count,hdrIcons});
                }
            }
            bool HasSidebar()
            {
                var pending=new Stack<DependencyObject>();pending.Push(pageHost);
                while(pending.TryPop(out var node))
                {
                    if(node is FrameworkElement element&&element.Name=="SettingsSidebar")return true;
                    for(var i=0;i<Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);i++)pending.Push(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node,i));
                }
                return false;
            }
            settingsCategory="音频";settingsCollapsed=true;InvalidateNavigationPages();Navigate("Settings",false);
            settingsCategory="通用";settingsCollapsed=false;InvalidateNavigationPages();Navigate("Home",false);Navigate("Settings",false);
            if(!HasSidebar()||settingsRows?.Children.Count!=12)throw new InvalidOperationException("An invalidated outgoing settings page re-entered the cache");
            settingsCategory="音频";settingsCollapsed=true;Navigate("Settings",false);
            settingsCategory="语言";settingsCollapsed=false;Navigate("Home",false);Navigate("Settings",false);
            if(!HasSidebar()||settingsRows?.Children.Count!=3)throw new InvalidOperationException("Settings cache was tagged with mutable navigation state instead of rendered state");
            var failedProbe=new MediaItem{Id="qa-probe-retry",Title="Missing fixture",Path=Path.Combine(Path.GetTempPath(),"winfuse-missing-"+Guid.NewGuid()+".mkv")};
            await EnsureTechnicalAsync(failedProbe);if(technicalRequests.Contains(failedProbe.Id))throw new InvalidOperationException("Failed probe cannot be retried");
            await EnsureTechnicalAsync(failedProbe);if(technicalRequests.Contains(failedProbe.Id))throw new InvalidOperationException("Repeated probe retained its in-flight registration");
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=true,report,failedProbeRetry=true,invalidatedOutgoingCacheRejected=true,renderedSettingsStatePreserved=true,
                scope="Production page construction, both interface languages, all settings categories expanded/collapsed, failed metadata retry. Does not submit account, source deletion, external service or purchase actions."},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
        finally{UiStrings.Use(originalLanguage);settingsCategory=originalCategory;settingsCollapsed=originalCollapsed;InvalidateNavigationPages();Navigate("Home",false);}
    }
}
