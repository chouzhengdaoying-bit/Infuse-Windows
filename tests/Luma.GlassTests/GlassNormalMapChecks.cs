using Luma.App;
using Microsoft.Graphics.Canvas;
using System.Diagnostics;

internal static class GlassNormalMapChecks
{
    public static object Run(CanvasDevice device)
    {
        const int count=16,width=268,height=136,radius=68;
        var leases=Enumerable.Range(0,count).Select(_=>GlassNormalMaps.Acquire(device,width,height,radius)).ToArray();
        var shared=leases[0].Bitmap;
        if(leases.Any(x=>!ReferenceEquals(shared,x.Bitmap))||GlassNormalMaps.ActiveMaps(device)!=1)
            throw new Exception("Equal geometry did not share one GPU normal field");
        var expected=GlassLensProfile.NormalMap16(width,height,radius);
        if(!shared.GetPixelBytes().SequenceEqual(expected))throw new Exception("Sharing changed normal pixels");
        leases[0].Dispose();leases[0].Dispose();
        if(!leases[1].Bitmap.GetPixelBytes().SequenceEqual(expected))throw new Exception("Releasing one owner invalidated another glass control");
        using(var different=GlassNormalMaps.Acquire(device,width,height,radius-2))
            if(ReferenceEquals(shared,different.Bitmap))throw new Exception("Different radii share a field");
        using(var otherDevice=new CanvasDevice())
        using(var other=GlassNormalMaps.Acquire(otherDevice,width,height,radius))
            if(ReferenceEquals(shared,other.Bitmap))throw new Exception("Normal textures crossed GPU devices");
        foreach(var lease in leases)lease.Dispose();
        if(GlassNormalMaps.ActiveMaps(device)!=0)throw new Exception("Retired page retained normal textures");
        using(var reopened=GlassNormalMaps.Acquire(device,width,height,radius))
            if(!reopened.Bitmap.GetPixelBytes().SequenceEqual(expected))throw new Exception("Reopening uses stale normals");
        var abandoned=Abandon(device);
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();GC.WaitForPendingFinalizers();
        if(abandoned.IsAlive||GlassNormalMaps.ActiveMaps(device)!=0)throw new Exception("An abandoned lease retained its shared GPU field");
        using(var survivor=GlassNormalMaps.Acquire(device,136,68,34))
        {
            abandoned=Abandon(device);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            if(abandoned.IsAlive||!survivor.Bitmap.GetPixelBytes().SequenceEqual(GlassLensProfile.NormalMap16(136,68,34)))
                throw new Exception("Abandoned owner invalidated another control's normal field");
        }
        if(GlassNormalMaps.ActiveMaps(device)!=0)throw new Exception("Surviving owner retained its texture after release");
        var bytes=(long)width*height*8;
        return new{controls=count,independentTextures=count,sharedTextures=1,independentBytes=bytes*count,sharedBytes=bytes,byteIdentical=true,lastOwnerReleasesTexture=true,deviceIsolated=true,abandonedOwnerReleased=true};
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Abandon(CanvasDevice device)=>new(GlassNormalMaps.Acquire(device,136,68,34));
}
