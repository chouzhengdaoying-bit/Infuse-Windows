using System.Text.Json;
using System.Text.RegularExpressions;

namespace Luma.App;

internal static class PlaybackFailureLog
{
    private static readonly SemaphoreSlim gate=new(1,1);
    internal static Task WriteAsync(string operation,Exception error,object context)=>Task.Run(async()=>
    {
        await gate.WaitAsync();
        try
        {
            var directory=StartupTrace.LocalQa?AppContext.BaseDirectory:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","Logs");
            Directory.CreateDirectory(directory);
            var path=Path.Combine(directory,"playback-errors.jsonl");
            if(File.Exists(path)&&new FileInfo(path).Length>512*1024)File.Move(path,path+".previous",true);
            // Keep source credentials out of diagnostics. The exception type,
            // stack and stage ownership are sufficient for a lifetime failure.
            var detail=error.ToString();if(detail.Length>32000)detail=detail[..32000];
            detail=Regex.Replace(detail,@"https?://[^\s]+","[source]",RegexOptions.IgnoreCase);
            await File.AppendAllTextAsync(path,JsonSerializer.Serialize(new{at=DateTimeOffset.UtcNow,version=typeof(App).Assembly.GetName().Version?.ToString(),operation,hresult=error.HResult,detail,context})+Environment.NewLine);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        finally{gate.Release();}
    });
}
