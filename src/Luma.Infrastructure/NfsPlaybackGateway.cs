using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Security.Cryptography;
using Luma.Core;
namespace Luma.Infrastructure;
/// <summary>Read-only, capability-addressed localhost range gateway. No Windows NFS mounting required.</summary>
public sealed class NfsPlaybackGateway(Func<MediaSource,MediaItem,SourceCredentials,Stream>? openStream=null) : IAsyncDisposable
{
    private WebApplication? app;
    private readonly Dictionary<string,(MediaSource Source,MediaItem Item,SourceCredentials Credential)> files=new();
    private string address="";
    private readonly object gate=new();
    private readonly SemaphoreSlim connections=new(2,2);
    public async Task<MediaItem> RegisterAsync(MediaSource source,MediaItem item,SourceCredentials credential,CancellationToken ct)
    {
        if(item.RemoteId==null)throw new IOException("请刷新 NFS 来源，读取文件路径。");
        if(app==null)
        {
            var builder=WebApplication.CreateSlimBuilder();builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(o=>o.Listen(IPAddress.Loopback,0));
            app=builder.Build();app.MapMethods("/media/{key}",["GET","HEAD"],async (HttpContext context,string key)=>
            {
                (MediaSource Source,MediaItem Item,SourceCredentials Credential) entry;
                lock(gate){if(!files.TryGetValue(key,out entry)){context.Response.StatusCode=404;return;}}
                try
                {
                    await connections.WaitAsync(context.RequestAborted);
                    try{await Task.Run(async()=>{using var fs=openStream==null?NfsMediaSource.Connect(entry.Source,entry.Credential):null;using var stream=openStream?.Invoke(entry.Source,entry.Item,entry.Credential)??fs!.OpenFile(entry.Item.RemoteId!,FileMode.Open,FileAccess.Read);await Results.Stream(stream,"application/octet-stream",enableRangeProcessing:true).ExecuteAsync(context);},context.RequestAborted);}
                    finally{connections.Release();}
                }
                catch(OperationCanceledException){}
                catch(IOException){if(!context.Response.HasStarted)context.Response.StatusCode=502;else context.Abort();}
            });
            await app.StartAsync(ct);address=app.Urls.Single();
        }
        var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));lock(gate)files[token]=(source,item,credential);
        return item with{Path=address+"/media/"+token};
    }
    public void Clear(){lock(gate)files.Clear();}
    public async ValueTask DisposeAsync(){Clear();if(app!=null){await app.StopAsync();await app.DisposeAsync();app=null;}}
}
