using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using System.Security.Cryptography;
using System.Net;
using System.Net.Sockets;
namespace Luma.Infrastructure;
public sealed class BrowserTransferServer(string directory,string? pageHtml=null,Func<string,string>? localize=null) : IAsyncDisposable
{
    private WebApplication? app;
    private int received;
    public int Received=>Volatile.Read(ref received);
    public string LocalUrl{get;private set;}="";
    public string NetworkUrl{get;private set;}="";
    private readonly string code=Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    private static readonly HashSet<string> Allowed=new(StringComparer.OrdinalIgnoreCase){".mkv",".mp4",".mov",".avi",".m4v",".webm",".ts",".m2ts",".wmv",".srt",".ass",".ssa",".sup",".sub",".vtt",".nfo",".jpg",".png"};
    public async Task StartAsync(CancellationToken ct=default)
    {
        Directory.CreateDirectory(directory);var builder=WebApplication.CreateSlimBuilder();builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(options=>{options.ListenAnyIP(0);options.Limits.MaxRequestBodySize=80L*1024*1024*1024;});
        app=builder.Build();app.Use(async(context,next)=>{if(context.Request.Query["code"]!=code){context.Response.StatusCode=403;return;}await next(context);});
        app.MapGet("/",()=>Results.Content(pageHtml??DefaultPage,"text/html; charset=utf-8"));
        app.MapPost("/upload",async(HttpContext context)=>
        {
            string Message(string value)=>localize?.Invoke(value)??value;
            if(!MediaTypeHeaderValue.TryParse(context.Request.ContentType,out var type)||!type.MediaType.Value!.StartsWith("multipart/",StringComparison.OrdinalIgnoreCase))return Results.BadRequest(Message("请选择文件上传。"));
            var boundary=HeaderUtilities.RemoveQuotes(type.Boundary).Value;if(string.IsNullOrEmpty(boundary)||boundary.Length>128)return Results.BadRequest(Message("文件上传格式无效。"));
            var reader=new MultipartReader(boundary,context.Request.Body){BodyLengthLimit=60L*1024*1024*1024};var count=0;
            while(await reader.ReadNextSectionAsync(context.RequestAborted) is { } section)
            {
                if(!ContentDispositionHeaderValue.TryParse(section.ContentDisposition,out var disposition))continue;
                var filename=HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue?disposition.FileNameStar:disposition.FileName).Value;if(string.IsNullOrWhiteSpace(filename))continue;
                filename=Path.GetFileName(filename.Replace('\\','/'));if(!Allowed.Contains(Path.GetExtension(filename)))return Results.BadRequest(Message("仅支持影片、字幕、图片和 NFO 文件。"));
                foreach(var c in Path.GetInvalidFileNameChars())filename=filename.Replace(c,'_');var target=Path.Combine(directory,filename);if(File.Exists(target))target=Path.Combine(directory,Path.GetFileNameWithoutExtension(filename)+"-"+Guid.NewGuid().ToString("N")[..8]+Path.GetExtension(filename));
                var temporary=target+".upload";
                try{await using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){await section.Body.CopyToAsync(file,context.RequestAborted);}File.Move(temporary,target);Interlocked.Increment(ref received);count++;}
                finally{if(File.Exists(temporary))File.Delete(temporary);}
            }
            return Results.Ok(new{files=count});
        });
        await app.StartAsync(ct);var address=app.Urls.First();var port=new Uri(address).Port;LocalUrl=$"http://localhost:{port}/?code={code}";
        var ip=Dns.GetHostAddresses(Dns.GetHostName()).FirstOrDefault(x=>x.AddressFamily==AddressFamily.InterNetwork&&!IPAddress.IsLoopback(x));NetworkUrl=$"http://{ip?.ToString()??"localhost"}:{port}/?code={code}";
    }
    public const string DefaultPage="""
<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Winfuse 文件传输</title><style>body{font:16px 'Microsoft YaHei UI',system-ui;background:#f4f4f6;color:#222;margin:0;padding:7vh 24px}main{max-width:600px;background:white;padding:36px;border-radius:30px;margin:auto;box-shadow:0 12px 50px #0001}h1{font-weight:500;margin-top:0}input{margin:20px 0;display:block;width:100%}button{border:0;border-radius:24px;padding:13px 25px;background:#ff8000;color:white;font:inherit;cursor:pointer}p{color:#666;line-height:1.7}progress{width:100%;accent-color:#ff8000}</style><main><h1>Winfuse</h1><p>把影片或字幕传送到电脑。保持播放器中的传输窗口开启，完成后点击“完成并扫描”。</p><input id="files" type="file" multiple><button id="send">上传文件</button><p id="state"></p><progress id="progress" value="0" max="100"></progress></main><script>send.onclick=()=>{if(!files.files.length)return;send.disabled=true;const data=new FormData;for(const f of files.files)data.append('files',f);const xhr=new XMLHttpRequest;xhr.open('POST','/upload'+location.search);xhr.upload.onprogress=e=>{if(e.lengthComputable){progress.value=e.loaded/e.total*100;state.textContent='正在上传 '+Math.round(progress.value)+'%'}};xhr.onload=()=>{state.textContent=xhr.status==200?'上传完成，可继续选择文件。':xhr.responseText;send.disabled=false};xhr.onerror=()=>{state.textContent='连接中断，请检查电脑上的传输窗口。';send.disabled=false};xhr.send(data)};</script></html>
""";
    public async ValueTask DisposeAsync(){if(app==null)return;using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));try{await app.StopAsync(timeout.Token);}finally{await app.DisposeAsync();app=null;}}
}
