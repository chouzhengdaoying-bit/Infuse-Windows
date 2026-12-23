using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using System.Security.Cryptography;
using System.Text;
using Windows.Storage;

namespace Luma.App;
public sealed partial class MainWindow
{
    private TraktProfile? accountProfile;
    private string accountIdentity="";
    private DateTimeOffset accountFetched;
    // One live account image per window, shared across the settings cache.
    // Keep the decoded pixels, never a reference to the old button or page.
    private sealed record Avatar(string Account,string Url,Task<BitmapImage?> Image)
    {
        internal DateTime ExpiresUtc {get;set;}=DateTime.MaxValue;
    }
    private Avatar? accountAvatar;
    private void ResetTraktProfile()
    {
        accountAvatar=null;accountProfile=null;accountIdentity="";accountFetched=default;
    }
    private Button TraktAvatarButton()
    {
        var fallback=UiIcons.Draw("person",24,Gray,true);
        var content=new Grid{Width=34,Height=34};content.Children.Add(fallback);
        var button=Button(content,()=>NavigateSettings("同步"),"Trakt 账号头像");
        button.Width=button.Height=40;UiTheme.ApplyGlass(button,20);
        UiTheme.TrackGlass(button,uniform:UiTheme.Page);
        button.Loaded+=async(_,_)=>await LoadTraktAvatarAsync(button,content,fallback);
        return button;
    }
    private async Task LoadTraktAvatarAsync(Button button,Grid content,FrameworkElement fallback)
    {
        try
        {
            void ResetButton()
            {
                if(!button.IsLoaded)return;
                if(!content.Children.Contains(fallback)){content.Children.Clear();content.Children.Add(fallback);}
                AutomationProperties.SetName(button,UiStrings.Get("Trakt 账号头像"));
                ToolTipService.SetToolTip(button,null);
            }
            TraktProfile profile;
            await traktPlaybackGate.WaitAsync(lifetime.Token);
            try
            {
                if(TraktSavedToken() is not {} token){ResetTraktProfile();ResetButton();return;}
                var identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.AccessToken)));
                if(accountProfile!=null&&accountIdentity==identity&&DateTimeOffset.UtcNow-accountFetched<TimeSpan.FromMinutes(5))profile=accountProfile;
                else
                {
                    if(accountIdentity!=identity){ResetTraktProfile();ResetButton();}
                    using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(12)};
                    profile=await TraktClient(http,token).ProfileAsync(token,lifetime.Token);
                    if(profile.Token!=token)SaveTraktToken(profile.Token);
                    accountProfile=profile;accountIdentity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.Token.AccessToken)));accountFetched=DateTimeOffset.UtcNow;
                }
            }
            finally{traktPlaybackGate.Release();}
            if(!button.IsLoaded||!ReferenceEquals(accountProfile,profile))return;
            if(profile.Avatar==null){accountAvatar=null;ResetButton();}
            var display=profile.Name.Length>0?profile.Name:profile.Username;
            AutomationProperties.SetName(button,UiStrings.Format($"Trakt 账号头像 · {display}"));ToolTipService.SetToolTip(button,UiStrings.Content(display));
            if(profile.Avatar==null)return;
            var entry=accountAvatar;
            if(entry==null||entry.Account!=accountIdentity||entry.Url!=profile.Avatar||
               entry.ExpiresUtc<=DateTime.UtcNow||entry.Image.IsFaulted||entry.Image.IsCanceled)
            {
                if(!content.Children.Contains(fallback)){content.Children.Clear();content.Children.Add(fallback);}
                accountAvatar=entry=new(accountIdentity,profile.Avatar,ReadTraktAvatarAsync(profile.Avatar));
            }
            var avatar=await entry.Image;
            if(!button.IsLoaded||!ReferenceEquals(accountProfile,profile)||!ReferenceEquals(accountAvatar,entry))return;
            if(avatar==null){accountAvatar=null;return;}
            if(entry.ExpiresUtc==DateTime.MaxValue&&ArtworkImages.ResolvedFile(avatar) is {} file)
                entry.ExpiresUtc=File.GetLastWriteTimeUtc(file).AddDays(1);
            if(content.Children.FirstOrDefault() is Ellipse {Fill:ImageBrush brush}&&ReferenceEquals(brush.ImageSource,avatar))return;
            content.Children.Clear();
            content.Children.Add(new Ellipse{Width=34,Height=34,Fill=new ImageBrush{ImageSource=avatar,Stretch=Stretch.UniformToFill}});
        }
        catch(Exception ex) when(ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // An unavailable avatar does not block settings or change the login.
        }
    }
    private async Task<BitmapImage?> ReadTraktAvatarAsync(string url)
    {
        // Trakt requires local image caching; never hotlink the CDN in XAML.
        var cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","cache","avatars");Directory.CreateDirectory(cache);
        var file=Path.Combine(cache,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))+".img");
        if(!File.Exists(file)||DateTime.UtcNow-File.GetLastWriteTimeUtc(file)>TimeSpan.FromDays(1))
        {
            using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(12)};
            using var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,lifetime.Token);response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength>5*1024*1024)return null;
            await using var input=await response.Content.ReadAsStreamAsync(lifetime.Token);using var bytes=new MemoryStream();
            var buffer=new byte[8192];int read;while((read=await input.ReadAsync(buffer,lifetime.Token))>0){if(bytes.Length+read>5*1024*1024)return null;await bytes.WriteAsync(buffer.AsMemory(0,read),lifetime.Token);}
            var temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary,bytes.ToArray(),lifetime.Token);
                File.Move(temporary,file,true);
            }
            finally{File.Delete(temporary);}
        }
        var stored=await StorageFile.GetFileFromPathAsync(file);
        using var stream=await stored.OpenAsync(FileAccessMode.Read);
        var avatar=new BitmapImage{DecodePixelWidth=80,DecodePixelHeight=80};
        await avatar.SetSourceAsync(stream);
        if(avatar.PixelWidth<1||avatar.PixelHeight<1)return null;
        ArtworkImages.RememberFile(avatar,file);
        return avatar;
    }
}
