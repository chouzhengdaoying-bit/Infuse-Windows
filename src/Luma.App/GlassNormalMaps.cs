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
