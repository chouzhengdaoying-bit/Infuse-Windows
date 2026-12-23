namespace Luma.App;

// Immutable snapshots cross the thread boundary. A single worker owns the
// temporary file, coalesces rapid changes, and is drained before normal exit.
internal sealed class UiPreferenceWriter(string path,Action<Exception> failed)
{
    private readonly object gate=new();
    private string? pending;
    private Task? worker;
    public void Enqueue(string snapshot)
    {
        lock(gate){pending=snapshot;worker??=Task.Run(WriteAsync);}
    }
    public async Task FlushAsync()
    {
        while(true){Task? task;lock(gate)task=worker;if(task==null)return;await task;}
    }
    private async Task WriteAsync()
    {
        while(true)
        {
            await Task.Delay(35).ConfigureAwait(false);
            string snapshot;lock(gate){snapshot=pending!;pending=null;}
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path+".tmp",snapshot).ConfigureAwait(false);
                File.Move(path+".tmp",path,true);
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){failed(ex);}
            lock(gate){if(pending!=null)continue;worker=null;return;}
        }
    }
}
