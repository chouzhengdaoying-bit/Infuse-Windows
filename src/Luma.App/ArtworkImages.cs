using Microsoft.UI.Xaml.Media.Imaging;
using Luma.Infrastructure;
using Windows.Storage;

namespace Luma.App;

// UI-thread image identity + persistent, coalesced artwork downloads. Decode
// before attaching to an Image so hover/visible-card warming survives navigation.
internal static class ArtworkImages
{
    private sealed record ResolvedArtwork(string File);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapImage,ResolvedArtwork> resolvedArtwork=new();
    internal static string? ResolvedFile(BitmapImage image)=>resolvedArtwork.TryGetValue(image,out var value)?value.File:image.UriSource?.IsFile==true?image.UriSource.LocalPath:null;
    internal static void RememberFile(BitmapImage image,string file){resolvedArtwork.Remove(image);resolvedArtwork.Add(image,new(file));}
    private sealed class Entry(int width,bool blurred,BitmapImage? ready=null)
    {
        public readonly bool Blurred=blurred;
        public readonly BitmapImage Image=ready??new(){DecodePixelWidth=width};
        public long Bytes=(long)Math.Ceiling(width*(double)width*4*(width>=1024?9.0/16:width>=640?.5:width==212?1:1.5));
        public bool Loading=ready==null;
        public bool Resolving=ready==null;
        public readonly long Generation=generation;
        public readonly TaskCompletionSource Priority=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<(string,int,bool)>? Node;
    }
    private static readonly Dictionary<(string,int,bool),Entry> images=[];
    private static readonly WeakIdentityCache<(string,int,bool),BitmapImage> retained=new();
    private static readonly LinkedList<(string,int,bool)> recent=[];
    private static long bytes;
    private static long generation;
    public static void Clear(){generation++;images.Clear();retained.Clear();recent.Clear();bytes=0;}
    private static readonly SemaphoreSlim foregroundDecode=new(2),backgroundDecode=new(1);
    private const long Budget=64*1024*1024;
    internal static bool IsStronglyCached(string path,int width)=>images.ContainsKey((path,width,false));
    static ArtworkImages()=>ArtworkFileCache.Shared.Activity+=StartupTrace.Mark;
    public static BitmapImage Get(string path,int width,bool priority=true,bool blurred=false)
    {
        var key=(path,width,blurred);
        if(images.TryGetValue(key,out var hit))
        {
            recent.Remove(hit.Node!);hit.Node=recent.AddLast(key);
            if(priority&&hit.Loading&&hit.Priority.TrySetResult()&&hit.Resolving)_=PromoteFileAsync(path);
            StartupTrace.Mark("artwork-memory-hit");return hit.Image;
        }
        // Detached navigation/detail pages retain their Image.Source. Evicting
        // our strong LRU must not trigger another decode of those same pixels.
        var revived=retained.TryGetValue(key,out var ready);
        var entry=new Entry(width,blurred,ready);images.Add(key,entry);entry.Node=recent.AddLast(key);
        if(revived)entry.Bytes=DecodedBytes(entry.Image);
        bytes+=entry.Bytes;
        if(priority)entry.Priority.TrySetResult();
        Trim();
        if(revived)StartupTrace.Mark("artwork-retained-hit");else _=LoadAsync(path,entry);
        return entry.Image;
    }
    private static long DecodedBytes(BitmapImage image)
    {
        var width=Math.Min(image.PixelWidth,image.DecodePixelWidth);
        var height=image.PixelWidth>0?(int)Math.Ceiling(image.PixelHeight*(double)width/image.PixelWidth):0;
        return width*(long)height*4;
    }
    private static async Task PromoteFileAsync(string path)
    {
        try{await ArtworkFileCache.Shared.ResolveAsync(path,true).ConfigureAwait(false);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or ArgumentException){}
    }
    private static async Task<SemaphoreSlim> DecodeSlotAsync(Entry entry)
    {
        if(!entry.Priority.Task.IsCompleted)
        {
            using var queued=new CancellationTokenSource();
            var waiting=backgroundDecode.WaitAsync(queued.Token);
            if(await Task.WhenAny(waiting,entry.Priority.Task)==waiting){await waiting;return backgroundDecode;}
            queued.Cancel();
            try{await waiting;return backgroundDecode;}
            catch(OperationCanceledException) when(queued.IsCancellationRequested){}
        }
        await foregroundDecode.WaitAsync();return foregroundDecode;
    }
    private static void Trim()
    {
        // Keep a pending image's identity until decode completes. Evicting it
        // used to start a second download/decode when the detail page requested
        // the same image before its warmup finished.
        var candidate=recent.First;
        while((bytes>Budget||images.Count>256)&&candidate!=null&&recent.Count>1)
        {
            var next=candidate.Next;var key=candidate.Value;
            if(images.TryGetValue(key,out var old)&&!old.Loading)
            {recent.Remove(candidate);images.Remove(key);bytes-=old.Bytes;}
            candidate=next;
        }
    }
    private static async Task LoadAsync(string path,Entry entry)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var file=await ArtworkFileCache.Shared.ResolveAsync(path,entry.Priority.Task.IsCompleted);
            resolvedArtwork.Remove(entry.Image);resolvedArtwork.Add(entry.Image,new(file));
            entry.Resolving=false;
            var slot=await DecodeSlotAsync(entry);
            try
            {
                var stored=await StorageFile.GetFileFromPathAsync(Path.GetFullPath(file));
                using var stream=await stored.OpenAsync(FileAccessMode.Read);
                if(entry.Blurred)
                {
                    // Decode actual pixels, then blur them. A tiny decode
                    // stretched across a card produces blocks, not frosted glass.
                    using var rendered=await Task.Run(()=>ArtworkBlur.CreateAsync(UiCanvasDevice.Current,stream));
                    await entry.Image.SetSourceAsync(rendered);
                }
                else await entry.Image.SetSourceAsync(stream);
            }
            finally{slot.Release();}
            entry.Loading=false;
            if(entry.Generation==generation)retained.Remember((path,entry.Image.DecodePixelWidth,entry.Blurred),entry.Image);
            var actual=DecodedBytes(entry.Image);
            if(entry.Node?.List==recent){bytes+=actual-entry.Bytes;entry.Bytes=actual;Trim();}
            StartupTrace.RecordDuration("artwork-decoded",clock.Elapsed.TotalMilliseconds);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // Remove failures so the next deliberate visit can retry. No blank
            // loading overlay, synchronous network work, or persistent bad entry.
            var key=(path,entry.Image.DecodePixelWidth,entry.Blurred);
            if(images.TryGetValue(key,out var current)&&ReferenceEquals(current,entry)){images.Remove(key);recent.Remove(entry.Node!);bytes-=entry.Bytes;}
            Trim();
            StartupTrace.Mark("artwork-unavailable");
        }
    }
}
