using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml.Controls;

namespace Luma.App;

public sealed partial class MainWindow
{
    private bool checkingPresence;
    private DateTimeOffset lastPresenceCheck;
    private async Task CheckLibraryPresenceAsync()
    {
        if(!libraryReady||checkingPresence||shutdownRunning||playerOverlay!=null||DateTimeOffset.UtcNow-lastPresenceCheck<TimeSpan.FromSeconds(2))return;
        checkingPresence=true;lastPresenceCheck=DateTimeOffset.UtcNow;
        try
        {
            var previous=items;await ReloadAsync();
            if(playerOverlay==null&&!previous.Select(x=>x.Id).SequenceEqual(items.Select(x=>x.Id)))
            {
                if(selected!=null&&!items.Any(x=>x.Id==selected.Id))selected=null;
                RefreshAppearance();
            }
        }
        catch(Exception ex) when(ex is IOException or InvalidOperationException){ShowError(ex);}
        finally{checkingPresence=false;}
    }
    private async Task ClearMetadataCacheAsync()
    {
        if(metadataBusy||ratingsBusy||scanCancellation!=null||batchScanCancellation!=null){Notify("影片资料正在更新，请更新结束后清除缓存。");return;}
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,
            Title=UiStrings.Get("清除元数据缓存"),Content=UiStrings.Content("清除已保存的海报、简介、演职员和外部评分。影片文件、来源、观看记录和收藏会保留。"),
            PrimaryButtonText=UiStrings.Get("清除"),CloseButtonText=UiStrings.Get("取消")};
        if(await ShowGlassDialogAsync(dialog)!=ContentDialogResult.Primary)return;
        if(metadataBusy||ratingsBusy||scanCancellation!=null||batchScanCancellation!=null){Notify("影片资料正在更新，请更新结束后清除缓存。");return;}
        metadataBusy=ratingsBusy=metadataArtworkClearing=true;
        try
        {
            var cached=await repository.GetAllAsync(lifetime.Token);
            await repository.UpdateExistingAsync(cached.Select(x=>x.Id),MetadataCache.Clear,lifetime.Token);
            try{await Task.WhenAll(ArtworkFileCache.Shared.DrainAsync(lifetime.Token),LocalVideoArtworkCache.Shared.DrainAsync(lifetime.Token));}
            catch(Exception ex) when(ex is IOException or HttpRequestException or OperationCanceledException){lifetime.Token.ThrowIfCancellationRequested();}
            var storage=await MetadataDiskCache.Shared.ClearAsync(lifetime.Token);ArtworkImages.Clear();accountAvatar=null;
            preferences.Choices["metadata-version"]="0";SavePreferences();await ReloadAsync();
            selected=null;DrawPage();Notify(storage.Retained>0?"部分缓存正在使用，稍后可再次清除。":"元数据缓存已清除，可刷新元数据重新获取。");
        }
        catch(Exception ex){ShowError(ex);}
        finally{metadataBusy=ratingsBusy=metadataArtworkClearing=false;}
    }
}
