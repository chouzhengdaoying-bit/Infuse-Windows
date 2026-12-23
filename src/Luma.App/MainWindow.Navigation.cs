using Luma.Core;

namespace Luma.App;

public sealed partial class MainWindow
{
    private sealed record NavigationLocation(string Route,string? MediaId,string? SourceId,string Settings,string Query,double Offset,SearchBrowseSelection? Browse,double SearchOffset);
    private readonly NavigationHistory<NavigationLocation> history=new();
    private bool restoringNavigation;
    private string? currentSourceId;
    private NavigationLocation CurrentLocation()=>new(route,selected?.Id,currentSourceId,settingsCategory,query,selected!=null?detailScroll?.VerticalOffset??0:0,searchBrowse,route=="Search"?searchScroll?.VerticalOffset??searchOffset:searchOffset);
    private void RememberNavigation(){if(!restoringNavigation)history.Visit(CurrentLocation());}

    private void RestoreLocation(NavigationLocation location)
    {
        restoringNavigation=true;
        try
        {
            route=location.Route;selected=null;currentSourceId=location.SourceId;settingsCategory=location.Settings;query=location.Query;searchBrowse=location.Browse;searchOffset=location.SearchOffset;CloseOverlay();
            if(location.MediaId!=null&&items.FirstOrDefault(item=>item.Id==location.MediaId) is {} item){if(!RestoreDetachedDetail(item,location.Offset))DrawDetail(item,location.Offset);}
            else DrawPage();
        }
        finally{restoringNavigation=false;}
    }

    private void GoForward()
    {
        if(overlay!=null){CloseOverlay();return;}
        if(history.Forward(CurrentLocation(),out var next))SwitchScene(()=>RestoreLocation(next),true);
    }

    private void NavigateSettings(string category)
    {
        if(settingsCategory!=category)RememberNavigation();
        settingsCategory=category;DrawPage();
    }
}
