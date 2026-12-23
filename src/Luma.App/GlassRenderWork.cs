namespace Luma.App;

// RenderTargetBitmap and frame-readback continuations need a live UI dispatcher.
// Stop new work and drain existing jobs before closing the last XAML window.
internal static class GlassRenderWork
{
    private static readonly object gate=new();
    private static int active;
    private static bool stopping;
    private static TaskCompletionSource? drained;
    internal static bool IsStopping {get{lock(gate)return stopping;}}
    internal static IDisposable? TryBegin()
    {
        lock(gate){if(stopping)return null;active++;return new Lease();}
    }
    internal static Task StopAsync()
    {
        lock(gate)
        {
            stopping=true;
            return active==0?Task.CompletedTask:(drained??=new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }
    private sealed class Lease:IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            lock(gate){if(--active==0)drained?.TrySetResult();}
        }
    }
}
