using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using System.Security.Cryptography;
using System.Text;

namespace Luma.App;
public sealed partial class MainWindow
{
    private TraktProfile? accountProfile;
    private string accountIdentity="";
    private DateTimeOffset accountFetched;
    private Button TraktAvatarButton()
    {
        var fallback=UiIcons.Draw("person",24,Gray,true);
        var content=new Grid{Width=34,Height=34};content.Children.Add(fallback);
        var button=Button(content,()=>NavigateSettings("同步"),"Trakt 账号头像");
        button.Width=button.Height=40;UiTheme.ApplyGlass(button,20,true);
        UiTheme.TrackGlass(button,uniform:UiTheme.Page);
        button.Loaded+=async(_,_)=>await LoadTraktAvatarAsync(button,content,fallback);
        return button;
    }
    private async Task LoadTraktAvatarAsync(Button button,Grid content,FrameworkElement fallback)
    {
        try
        {
            var current=TraktSavedToken();if(current==null){accountProfile=null;accountIdentity="";return;}
            var identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(current.AccessToken)));
            TraktProfile profile;
            await traktPlaybackGate.WaitAsync(lifetime.Token);
            try
            {
                if(TraktSavedToken() is not {} token)return;
                identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.AccessToken)));
                if(accountProfile!=null&&accountIdentity==identity&&DateTimeOffset.UtcNow-accountFetched<TimeSpan.FromMinutes(5))profile=accountProfile;
                else
                {
                    using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(12)};
                    profile=await TraktClient(http,token).ProfileAsync(token,lifetime.Token);
                    if(profile.Token!=token)SaveTraktToken(profile.Token);
                    accountProfile=profile;accountIdentity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.Token.AccessToken)));accountFetched=DateTimeOffset.UtcNow;
                }
            }
            finally{traktPlaybackGate.Release();}
            if(!button.IsLoaded||!TraktConnected)return;
            var display=profile.Name.Length>0?profile.Name:profile.Username;
            AutomationProperties.SetName(button,UiStrings.Format($"Trakt 账号头像 · {display}"));ToolTipService.SetToolTip(button,UiStrings.Content(display));
            if(profile.Avatar==null)return;
            // Trakt requires local image caching; never hotlink the CDN in XAML.
            var cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","cache","avatars");Directory.CreateDirectory(cache);
            var file=Path.Combine(cache,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.Avatar)))+".img");
            if(!File.Exists(file)||DateTime.UtcNow-File.GetLastWriteTimeUtc(file)>TimeSpan.FromDays(1))
            {
                using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(12)};
                using var response=await http.GetAsync(profile.Avatar,HttpCompletionOption.ResponseHeadersRead,lifetime.Token);response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength>5*1024*1024)return;
                await using var input=await response.Content.ReadAsStreamAsync(lifetime.Token);using var bytes=new MemoryStream();
                var buffer=new byte[8192];int read;while((read=await input.ReadAsync(buffer,lifetime.Token))>0){if(bytes.Length+read>5*1024*1024)return;await bytes.WriteAsync(buffer.AsMemory(0,read),lifetime.Token);}
                var temporary=file+".tmp";await File.WriteAllBytesAsync(temporary,bytes.ToArray(),lifetime.Token);File.Move(temporary,file,true);
            }
            if(!button.IsLoaded||!TraktConnected||!ReferenceEquals(accountProfile,profile))return;
            var avatar=new BitmapImage(new Uri(file)){DecodePixelWidth=80,DecodePixelHeight=80};
            var circle=new Ellipse{Width=34,Height=34,Fill=new ImageBrush{ImageSource=avatar,Stretch=Stretch.UniformToFill}};
            avatar.ImageFailed+=(_,_)=>{content.Children.Clear();content.Children.Add(fallback);};
            content.Children.Clear();content.Children.Add(circle);
        }
        catch(Exception ex) when(ex is HttpRequestException or IOException or OperationCanceledException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // An unavailable avatar does not block settings or change the login.
        }
    }
}
