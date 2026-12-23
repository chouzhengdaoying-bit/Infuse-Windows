using Microsoft.Graphics.Canvas;
using System.Runtime.CompilerServices;
using Windows.Graphics.DirectX;

namespace Luma.App;

// The normal field depends only on geometry. Equal glass controls on the same
// device share its immutable GPU texture, without sharing a mutable effect or
// drawing surface. Release the texture when its last user leaves the page.
internal static class GlassNormalMaps
{
    private readonly record struct Geometry(int Width,int Height,int Radius,float EdgeWidth);
    private sealed class DeviceMaps
    {
        public readonly Dictionary<Geometry,Entry> Entries=[];
    }
    private sealed class Entry(CanvasBitmap bitmap)
    {
        public readonly CanvasBitmap Bitmap=bitmap;
        public int Users;
    }
    private static readonly ConditionalWeakTable<CanvasDevice,DeviceMaps> devices=new();
    internal sealed class Lease:IDisposable
    {
        private Action<bool>? release;
        public CanvasBitmap Bitmap{get;}
        internal Lease(CanvasBitmap bitmap,Action<bool> release){Bitmap=bitmap;this.release=release;}
        public void Dispose(){Interlocked.Exchange(ref release,null)?.Invoke(true);GC.SuppressFinalize(this);}
        // A discarded view may be collected without explicit teardown. Never
        // let its missing Dispose pin the shared GPU field for process lifetime.
        // On the finalizer path, Win2D owns the bitmap's eventual native release.
        ~Lease(){try{Interlocked.Exchange(ref release,null)?.Invoke(false);}catch{}}
    }
    public static Lease Acquire(CanvasDevice device,int width,int height,int radius,float edgeWidth=0)
    {
        var maps=devices.GetValue(device,_=>new());var key=new Geometry(width,height,radius,edgeWidth);
        lock(maps)
        {
            if(!maps.Entries.TryGetValue(key,out var entry))
            {
                entry=new(CanvasBitmap.CreateFromBytes(device,GlassLensProfile.NormalMap16(width,height,radius,edgeWidth),width,height,DirectXPixelFormat.R16G16B16A16Float));
                maps.Entries.Add(key,entry);
            }
            entry.Users++;
            return new(entry.Bitmap,disposing=>
            {
                lock(maps)
                {
                    if(--entry.Users!=0)return;
                    maps.Entries.Remove(key);if(disposing)entry.Bitmap.Dispose();
                }
            });
        }
    }
    // The FP16 tree visits several different controls with one shader.
    // Keep only their geometry, never the input frame or the glyph layer.
    internal sealed class WorkingSet(bool keepRecent) : IDisposable
    {
        internal const long Limit=2*1024*1024;
        private readonly List<(Geometry Key,Lease Lease)> fields=new(keepRecent?8:1);
        private CanvasDevice? owner;
        internal long Bytes{get;private set;}
        private static long Size(Geometry key)=>(long)key.Width*key.Height*8;
        internal CanvasBitmap Get(CanvasDevice device,int width,int height,int radius,float edgeWidth)
        {
            if(!ReferenceEquals(owner,device))Clear();
            var key=new Geometry(width,height,radius,edgeWidth);
            for(var i=fields.Count-1;i>=0;i--)
            {
                var found=fields[i];
                if(found.Key!=key)continue;
                if(i!=fields.Count-1){fields.RemoveAt(i);fields.Add(found);}
                return found.Lease.Bitmap;
            }
            // Oversized inputs can be used once. They never remain resident
            // alongside another entry, even when the next control is small.
            var bytes=Size(key);
            while(fields.Count>0&&(!keepRecent||fields.Count>=8||Bytes+bytes>Limit))
            {
                var first=fields[0];fields.RemoveAt(0);
                Bytes-=Size(first.Key);first.Lease.Dispose();
            }
            var lease=Acquire(device,width,height,radius,edgeWidth);
            fields.Add((key,lease));Bytes+=bytes;owner=device;
            return lease.Bitmap;
        }
        public void Clear()
        {
            foreach(var entry in fields)entry.Lease.Dispose();
            fields.Clear();Bytes=0;owner=null;
        }
        public void Dispose()=>Clear();
    }
    internal static int ActiveMaps(CanvasDevice device)
    {if(!devices.TryGetValue(device,out var maps))return 0;lock(maps)return maps.Entries.Count;}
    internal static object Describe()
    {
        var textures=0;var users=0;long sharedBytes=0,independentBytes=0;
        foreach(var device in devices)lock(device.Value)
            foreach(var pair in device.Value.Entries)
            {
                textures++;users+=pair.Value.Users;
                var bytes=(long)pair.Key.Width*pair.Key.Height*8;sharedBytes+=bytes;independentBytes+=bytes*pair.Value.Users;
            }
        return new{textures,users,sharedBytes,independentBytes};
    }
}
