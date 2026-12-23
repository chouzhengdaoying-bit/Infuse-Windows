using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials;
namespace Luma.App;
public sealed partial class MainWindow
{
    private readonly CancellationTokenSource lifetime=new();
    private bool metadataBusy;
    private bool ratingsBusy;
    private bool ratingsRefreshPending;
    private Task? metadataPaint;
    private readonly HashSet<string> pendingDetailPaints=[];
    private bool pendingLibraryPaint;
    private bool metadataArtworkClearing;
    private bool metadataSelectionPending;
    private bool metadataScanPending;
    private void RequestScanMetadataRefresh()
    {
        if(metadataBusy){metadataScanPending=true;return;}
        _=RefreshMetadataAsync();
    }

    private void RequestMetadataSelectionRefresh()
    {
        if(metadataBusy){metadataSelectionPending=true;return;}
        _=RefreshMetadataAsync(true,preferences.GetToggle("自动下载元数据",true));
    }
    private Task PaintMetadataAsync()
    {
        if(selected is {} target)pendingDetailPaints.Add(target.Id);
        else if(route!="Settings")pendingLibraryPaint=true;
        return metadataPaint??=FlushMetadataPaintAsync();
    }
    private async Task FlushMetadataPaintAsync()
    {
        try
        {
            await Task.Delay(160,lifetime.Token);
            while(!shutdownRunning&&playerOverlay==null&&(finishSceneSlide!=null||activePointers.Count>0||DateTimeOffset.UtcNow-lastUiInput<TimeSpan.FromMilliseconds(250)))
                await Task.Delay(100,lifetime.Token);
            if(playerOverlay!=null||overlay!=null||shutdownRunning||openingPlayer||closingPlayer)return;
            InvalidateNavigationPages();
            if(selected is {} current)
            {
                if(pendingDetailPaints.Contains(current.Id)&&cachedDetailId==current.Id&&!ReferenceEquals(detailRenderedItem,current))
                    RedrawCurrentDetail(current);
            }
            else if(pendingLibraryPaint&&route!="Settings")
            {
                var offset=pageHost.Children.OfType<ScrollViewer>().FirstOrDefault()?.VerticalOffset??0;
                DrawPage();pageHost.Children.OfType<ScrollViewer>().FirstOrDefault()?.ChangeView(null,offset,null,true);
            }
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        finally{pendingDetailPaints.Clear();pendingLibraryPaint=false;metadataPaint=null;}
    }
    private async Task WarmLibraryArtworkAsync()
    {
        try
        {
            await Task.Delay(800,lifetime.Token);
            // Old libraries already have URLs but may never have fetched their
            // detail images. Fill those encoded files without decoding the whole library.
            var snapshot=items.Where(x=>!x.IsDemo&&x.HasMetadata).OrderByDescending(x=>x.PositionSeconds>0).ToArray();
            foreach(var item in snapshot)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                if(metadataArtworkClearing)return;
                await ArtworkFileCache.Shared.WarmAsync(item,lifetime.Token);
            }
            StartupTrace.Mark("library-artwork-prepared");
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
    }
    private readonly HashSet<string> technicalRequests=[];
    private async Task EnsureTechnicalAsync(MediaItem item)
    {
        if(!technicalRequests.Add(item.Id))return;
        try{
            var probe=new MediaInfoProbe(Path.Combine(AppContext.BaseDirectory,"NativeTools","MediaInfo","MediaInfo.exe"));
            var info=await Task.Run(()=>probe.ProbeAsync(item.Path,lifetime.Token),lifetime.Token);if(info==null)return;
            var latest=await repository.UpdateExistingAsync(item.Id,x=>x.Path!=item.Path||x.FileSize!=item.FileSize?x:
                x with{Technical=info,DurationSeconds=info.DurationSeconds>0?info.DurationSeconds:x.DurationSeconds},lifetime.Token);
            if(latest==null)return;
            items=items.Select(x=>x.Id==latest.Id?latest:x).ToArray();InvalidateNavigationPages();
            if(selected?.Id==item.Id){selected=latest;if(playerOverlay==null)_=PaintMetadataAsync();}
        }catch(OperationCanceledException){}
        catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException){}
        finally{technicalRequests.Remove(item.Id);}
    }
    private void ImportEnvironmentCredential()
    {
        var token=Environment.GetEnvironmentVariable("WINFUSE_TMDB_TOKEN");
        if(string.IsNullOrWhiteSpace(token))return;
        Environment.SetEnvironmentVariable("WINFUSE_TMDB_TOKEN",null);
        var vault=new PasswordVault();vault.Add(new PasswordCredential("Winfuse.Metadata","TMDB",token.Trim()));
        preferences.Choices["metadata-version"]="0";
    }
    private static string Credential(string provider)
    {try {var c=new PasswordVault().Retrieve("Winfuse.Metadata",provider);c.RetrievePassword();return c.Password;}catch(System.Runtime.InteropServices.COMException){return provider=="TMDB"?AppServiceKeys.Get("TMDB"):"";}}
    private async Task RefreshMetadataAsync(bool force=false,bool? download=null)
    {
        if(metadataBusy){Notify("正在更新影片资料…");return;}
        metadataBusy=true;var updated=0;var attempted=0;
        try{
            using var http=new System.Net.Http.HttpClient{Timeout=TimeSpan.FromSeconds(15)};
            var priority=new MetadataPriority(preferences.GetToggle("内嵌海报优先",false),preferences.GetToggle("本地封面优先",false),preferences.GetToggle("本地元数据优先",false));
            var provider=new MetadataService(http,new(Credential("TMDB"),Credential("OMDb"),TraktPkce.ClientId,preferences.GetChoice("资料语言","自动"),priority,download??true,preferences.RatingSourceOrder));
            var probe=new MediaInfoProbe(Path.Combine(AppContext.BaseDirectory,"NativeTools","MediaInfo","MediaInfo.exe"));
            var candidates=items.Where(x=>!x.IsDemo&&(force||x.Technical==null||x.MetadataUpdatedAt==null||DateTimeOffset.UtcNow-x.MetadataUpdatedAt>TimeSpan.FromDays(7))).ToArray();
            if(candidates.Length==0)return;Notify("正在获取海报和影片资料…");
            var next=0;var identified=0;var primary=new MediaItem[candidates.Length];
            async Task Publish(MediaItem value)
            {
                var updatedItem=await repository.UpdateExistingAsync(value.Id,x=>MetadataSelection.MergeFetched(x,value),lifetime.Token);
                if(updatedItem==null)return;
                value=updatedItem;
                items=items.Select(x=>x.Id==value.Id?value:x).ToArray();
                if(selected?.Id==value.Id)selected=value;
                if(playerOverlay!=null||overlay!=null)return;
                if(selected?.Id==value.Id||selected==null&&route!="Settings")_=PaintMetadataAsync();
            }
            async Task Worker(bool complete)
            {
                while(next<candidates.Length)
                {
                    var index=next++;var item=complete?primary[index]:candidates[index];lifetime.Token.ThrowIfCancellationRequested();
                    // Provider parsing, NFO IO and language conversion stay
                    // off the dispatcher. Only the completed result is applied
                    // here; the identification phase still publishes early.
                    var value=await Task.Run(()=>provider.EnrichAsync(item,lifetime.Token,null,complete),lifetime.Token);
                    if(!complete){primary[index]=value;await Publish(value);Notify(UiStrings.Format($"正在识别影片 · {++identified}/{candidates.Length}"));continue;}
                    attempted++;
                    if(item.Technical==null)
                    {
                        try{var info=await Task.Run(()=>probe.ProbeAsync(item.Path,lifetime.Token),lifetime.Token);if(info!=null)value=value with {Technical=info,DurationSeconds=info.DurationSeconds>0?info.DurationSeconds:value.DurationSeconds};}
                        catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException){}
                        catch(OperationCanceledException) when(!lifetime.IsCancellationRequested){}
                    }
                    await ArtworkFileCache.Shared.WarmAsync(value,lifetime.Token);
                    await Publish(value);if(value.MetadataSource!=null)updated++;
                    Notify(UiStrings.Format($"正在更新影片资料 · {attempted}/{candidates.Length}"));
                }
            }
            await Task.WhenAll(Enumerable.Range(0,Math.Min(3,candidates.Length)).Select(_=>Worker(false)));
            next=0;
            await Task.WhenAll(Enumerable.Range(0,Math.Min(3,candidates.Length)).Select(_=>Worker(true)));
            await ReloadAsync();
            if(selected!=null)selected=items.FirstOrDefault(x=>x.Id==selected.Id);
            preferences.Choices["metadata-version"]="4";SavePreferences();await PaintMetadataAsync();
            Notify(UiStrings.Format($"影片资料已更新 · {updated}/{attempted}")+(updated<attempted?UiStrings.Get(" · 未匹配的影片可编辑片名后重试"):""));
        }catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        catch(Exception ex){ShowError(ex);}finally
        {
            metadataBusy=false;
            if(!lifetime.IsCancellationRequested)
            {
                if(metadataSelectionPending){metadataSelectionPending=metadataScanPending=false;RequestMetadataSelectionRefresh();}
                else if(metadataScanPending)
                {
                    metadataScanPending=false;
                    if(preferences.GetToggle("自动下载元数据",true))RequestScanMetadataRefresh();
                }
                else if(preferences.GetToggle("自动下载元数据",true))await RefreshMissingRatingsAsync();
            }
        }
    }
    private async Task RefreshMissingRatingsAsync()
    {
        if(ratingsBusy){ratingsRefreshPending=true;return;}ratingsBusy=true;
        try
        {
            using var http=new System.Net.Http.HttpClient{Timeout=TimeSpan.FromSeconds(10)};
            if(!preferences.GetToggle("自动下载元数据",true))return;
            var provider=new MetadataService(http,new(Trakt:TraktPkce.ClientId,Priority:new MetadataPriority(LocalMetadata:preferences.GetToggle("本地元数据优先",false)),RatingSourceOrder:preferences.RatingSourceOrder));
            var missing=items.Where(x=>x.HasMetadata&&provider.NeedsOnlineRatings(x)).ToArray();
            var next=0;
            async Task Worker()
            {
                while(next<missing.Length)
                {
                    var item=missing[next++];var enriched=await Task.Run(()=>provider.EnrichRatingsAsync(item,lifetime.Token),lifetime.Token);
                    if(ReferenceEquals(item,enriched))continue;
                    var latest=await repository.UpdateExistingAsync(item.Id,x=>MetadataSelection.MergeRatings(x,item,enriched),lifetime.Token);
                    if(latest==null)continue;
                    items=items.Select(x=>x.Id==latest.Id?latest:x).ToArray();
                    if(selected?.Id==latest.Id)
                    {
                        selected=latest;
                        if(playerOverlay==null&&cachedDetailId==latest.Id&&cachedDetailPage!=null&&
                           detailRenderedItem is {} rendered&&!rendered.Ratings.SequenceEqual(latest.Ratings)&&
                           GlassDescendants(cachedDetailPage).OfType<Border>().FirstOrDefault(x=>x.Name=="DetailRatings") is {} slot)
                        {
                            slot.Child=RatingRow(latest);
                            detailRenderedItem=rendered with{Ratings=latest.Ratings,RatingCheckedAt=latest.RatingCheckedAt};
                        }
                    }
                }
            }
            await Task.WhenAll(Enumerable.Range(0,Math.Min(2,missing.Length)).Select(_=>Worker()));
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        catch(Exception ex) when(ex is IOException or System.Text.Json.JsonException){Notify("部分评分暂未更新，稍后会重试。");}
        finally
        {
            ratingsBusy=false;
            if(ratingsRefreshPending&&!lifetime.IsCancellationRequested){ratingsRefreshPending=false;_=RefreshMissingRatingsAsync();}
        }
    }
    private FrameworkElement RatingRow(MediaItem item)
    {
        var wrap=new FlowPanel{Spacing=20};
        var personal=preferences.Ratings.TryGetValue(item.Id,out var score)?(int?)score:null;
        foreach(var rating in RatingSources.Select(item,preferences.RatingSourceOrder,personal))
        {
            var row=Row(8);row.VerticalAlignment=VerticalAlignment.Center;row.Height=30;
            row.Children.Add(rating.Provider=="Personal"?UiIcons.Draw("star",25,Orange):BrandIcons.Draw(rating.Provider,25)??TextRaw(rating.Provider,12,color:Gray));
            var value=Text(!rating.HasScore?"—":rating.Provider=="Metacritic"?$"{rating.Value:0}":rating.Display,17);value.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(value);
            if(!rating.HasScore)value.Foreground=UiTheme.TextBrush("#56565B");
            else if(rating.Provider=="Metacritic")
            {
                var color=rating.Value switch
                {
                    >=61=>UiTheme.Dark?"#65C67A":"#176432",
                    >=40=>UiTheme.Dark?"#F1C753":"#805500",
                    _=>UiTheme.Dark?"#FF7979":"#AB252B"
                };
                value.Foreground=UiTheme.Raw(color);
            }
            var scopeLabel=rating.Scope==null?null:UiStrings.Diagnostic(rating.Scope);
            if(scopeLabel!=null){var scope=TextRaw(scopeLabel,10,color:Gray);scope.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(scope);}
            ToolTipService.SetToolTip(row,rating.HasScore?$"{rating.Provider} · {rating.Value:0.0}/{rating.Maximum:0} {scopeLabel}":$"{rating.Provider} · {UiStrings.Get("暂无评分")} {scopeLabel}");wrap.Children.Add(row);
        }
        return wrap;
    }
}
