using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
namespace Luma.App;
internal static class BrandIcons
{
    private static readonly Dictionary<string,string> Names=new(StringComparer.OrdinalIgnoreCase)
    {
        ["Google Drive"]="google-drive",["Dropbox"]="dropbox",["OneDrive"]="microsoft-onedrive",["Box"]="box",["pCloud"]="pcloud",["Yandex.Disk"]="yandex-disk",
        ["阿里云盘"]="alipan",["123 云盘"]="123pan",["百度网盘"]="baidu-netdisk",["Plex"]="plex",["Emby"]="emby",["Jellyfin"]="jellyfin",
        ["TMDB"]="tmdb",["IMDb"]="imdb",["Trakt"]="trakt",["Metacritic"]="metacritic",["Rotten Tomatoes"]="rotten-tomatoes"
    };
    public static FrameworkElement? Draw(string label,double size=30)
    {
        var key=Names.Keys.FirstOrDefault(k=>label.Equals(k,StringComparison.OrdinalIgnoreCase)||label.Contains(k,StringComparison.OrdinalIgnoreCase));
        if(key==null)return null;
        var path=Path.Combine(AppContext.BaseDirectory,"Assets","Brands",Names[key]+".png");
        ImageSource source;
        if(File.Exists(path))source=ArtworkImages.Get(path,(int)Math.Ceiling(size*2));
        else {path=Path.ChangeExtension(path,".svg");if(!File.Exists(path))return null;source=new SvgImageSource(new Uri(path));}
        var image=new Image{Source=source,Width=size,Height=size,Stretch=Stretch.Uniform};
        var surface=new Border{Width=size,Height=size,CornerRadius=new CornerRadius(size*.20),Child=image,Background=UiTheme.Raw(key=="IMDb"?"#F5C518":key=="Plex"?"#212425":key=="Jellyfin"?"#071129":"#00000000")};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(surface,UiStrings.Get(key));return surface;
    }
}
