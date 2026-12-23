using Microsoft.Graphics.Canvas;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Foundation;
using WinRT;

namespace Luma.App;

// A native FP16 DirectComposition surface has no DXGI Present hook of its own.
// Video and UI belong to one HWND/visual tree; only the video swap chain presents.
// The UI surface is committed when its content changes, without CPU readback.
internal sealed class HdrUiSurface : IDisposable
{
    private readonly CanvasDevice device;
    private nint composition, target, root, uiVisual, videoVisual, surface;
    private long fadeStarted;
    private bool fadeUnavailable;
    private int width, height;
    private float dpi;
    internal long SurfaceBytes => surface == 0 ? 0 : (long)width * height * 8;
    internal long Commits { get; private set; }
    internal HdrUiSurface(CanvasDevice device, nint window, int width, int height, float dpi,bool topmost=true)
    {
        this.device = device;
        nint dxgi = 0;
        try
        {
            var dxgiId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            device.As<IDirect3DDxgiInterfaceAccess>().GetInterface(ref dxgiId, out dxgi);
            var compositionId = new Guid("c37ea93a-e7aa-450d-b16f-9746cb0407f3");
            Marshal.ThrowExceptionForHR(DCompositionCreateDevice(dxgi, ref compositionId, out composition));
            Marshal.ThrowExceptionForHR(Method<CreateTarget>(composition, 6)(composition, window, topmost, out target));
            Marshal.ThrowExceptionForHR(Method<CreateCompositionObject>(composition, 7)(composition, out root));
            Marshal.ThrowExceptionForHR(Method<CreateCompositionObject>(composition, 7)(composition, out uiVisual));
            Marshal.ThrowExceptionForHR(Method<CreateCompositionObject>(composition, 7)(composition, out videoVisual));
            Marshal.ThrowExceptionForHR(Method<AddVisual>(root, 16)(root, videoVisual, true, 0));
            Marshal.ThrowExceptionForHR(Method<AddVisual>(root, 16)(root, uiVisual, true, videoVisual));
            Marshal.ThrowExceptionForHR(Method<SetContent>(target, 3)(target, root));
            Resize(width, height, dpi);
        }
        catch { Dispose(); throw; }
        finally { if (dxgi != 0) Marshal.Release(dxgi); }
    }
    internal void Resize(int width, int height, float dpi)
    {
        if (width < 1 || height < 1 || !float.IsFinite(dpi) || dpi <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (surface != 0 && this.width == width && this.height == height && this.dpi == dpi) return;
        nint next = 0;
        try
        {
            // DXGI_FORMAT_R16G16B16A16_FLOAT / DXGI_ALPHA_MODE_PREMULTIPLIED.
            Marshal.ThrowExceptionForHR(Method<CreateSurface>(composition, 8)(composition, (uint)width, (uint)height, 10, 1, out next));
            Marshal.ThrowExceptionForHR(Method<SetContent>(uiVisual, 15)(uiVisual, next));
            if (surface != 0) Marshal.Release(surface);
            surface = next; next = 0; this.width = width; this.height = height; this.dpi = dpi;
        }
        finally { if (next != 0) Marshal.Release(next); }
    }
    internal void ReleaseEmptyLayer()
    {
        if (surface == 0) return;
        ClearFade();
        Marshal.ThrowExceptionForHR(Method<SetContent>(uiVisual, 15)(uiVisual, 0));
        Commit();
        Marshal.Release(surface);
        surface = 0;
    }
    internal void SetVideo(nint swapChain)
    {
        ClearFade();
        Marshal.ThrowExceptionForHR(Method<SetContent>(videoVisual, 15)(videoVisual, swapChain));
        Commit();
    }
    // Only the premultiplied FP16 UI visual participates. Its sibling video
    // visual keeps presenting the original swap chain and colour space.
    internal void UpdateFade(bool start,bool chromeOnly)
    {
        if(fadeStarted!=0&&(!chromeOnly||start||System.Diagnostics.Stopwatch.GetElapsedTime(fadeStarted).TotalMilliseconds>=180))
            ClearFade();
        if(!start||!chromeOnly||fadeUnavailable)return;
        nint group=0,animation=0;
        try
        {
            Marshal.ThrowExceptionForHR(Method<CreateCompositionObject>(composition,23)(composition,out group)); // CreateEffectGroup
            Marshal.ThrowExceptionForHR(Method<CreateCompositionObject>(composition,25)(composition,out animation)); // CreateAnimation
            var add=Method<AddCubic>(animation,5);
            var balanced=AnimationCadence.Balanced;
            var times=AnimationCadence.Samples(180,24).ToArray();
            for(var i=1;i<times.Length;i++)
            {
                var t=times[i-1];
                var startValue=Luma.Core.AnimationPerformancePolicy.SceneProgress(t/180);
                var endValue=Luma.Core.AnimationPerformancePolicy.SceneProgress(times[i]/180);
                var slope=balanced?0:(float)((endValue-startValue)*1000/(times[i]-t));
                Marshal.ThrowExceptionForHR(add(animation,t/1000,startValue,slope,0,0));
            }
            Marshal.ThrowExceptionForHR(Method<EndAnimation>(animation,8)(animation,.18,1));
            Marshal.ThrowExceptionForHR(Method<SetContent>(group,3)(group,animation)); // SetOpacity(animation)
            Marshal.ThrowExceptionForHR(Method<SetContent>(uiVisual,10)(uiVisual,group)); // SetEffect
            fadeStarted=System.Diagnostics.Stopwatch.GetTimestamp();
            StartupTrace.Mark("hdr-chrome-compositor-fade");
        }
        catch(COMException ex)
        {
            fadeUnavailable=true;
            StartupTrace.Mark("hdr-chrome-fade-unavailable",new{ex.HResult});
        }
        finally
        {
            if(animation!=0)Marshal.Release(animation);
            if(group!=0)Marshal.Release(group);
        }
    }
    internal bool CanFade=>!fadeUnavailable;
    private void ClearFade()
    {
        if(fadeStarted==0)return;
        Marshal.ThrowExceptionForHR(Method<SetContent>(uiVisual,10)(uiVisual,0));
        fadeStarted=0;
    }
    internal byte[]? Draw(ICanvasImage frame, bool readbackQa = false)
    {
        if (readbackQa && !StartupTrace.LocalQa) throw new InvalidOperationException("HDR surface readback is local QA only");
        nint dxgi = 0, inspectable = 0;
        var begun = false;
        try
        {
            var surfaceId = new Guid("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
            Marshal.ThrowExceptionForHR(Method<BeginDraw>(surface, 3)(surface, 0, ref surfaceId, out dxgi, out var offset));
            begun = true;
            Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(dxgi, out inspectable));
            using var projected = MarshalInterface<Windows.Graphics.DirectX.Direct3D11.IDirect3DSurface>.FromAbi(inspectable);
            using var bitmap = CanvasRenderTarget.CreateFromDirect3D11Surface(device, projected, dpi, CanvasAlphaMode.Premultiplied);
            var factor = dpi / 96;
            var origin = new Vector2(offset.X / factor, offset.Y / factor);
            using (var drawing = bitmap.CreateDrawingSession())
            {
                drawing.EffectBufferPrecision = CanvasBufferPrecision.Precision16Float;
                // BeginDraw may return an offset into a compositor atlas.
                // Restrict all writes to our surface's update rectangle.
                var area = new Rect(origin.X, origin.Y, width / factor, height / factor);
                using var clip = drawing.CreateLayer(1, area);
                drawing.Blend = CanvasBlend.Copy;
                drawing.DrawImage(frame, origin);
            }
            return readbackQa ? bitmap.GetPixelBytes(offset.X, offset.Y, width, height) : null;
        }
        finally
        {
            if (inspectable != 0) Marshal.Release(inspectable);
            if (dxgi != 0) Marshal.Release(dxgi);
            if (begun) { Marshal.ThrowExceptionForHR(Method<NativeCommit>(surface, 4)(surface)); Commit(); }
        }
    }
    private void Commit() { Marshal.ThrowExceptionForHR(Method<NativeCommit>(composition, 3)(composition)); Commits++; }
    public void Dispose()
    {
        if (target != 0) Method<SetContent>(target, 3)(target, 0);
        if (videoVisual != 0) Method<SetContent>(videoVisual, 15)(videoVisual, 0);
        if (uiVisual != 0) Method<SetContent>(uiVisual, 15)(uiVisual, 0);
        if (composition != 0) Method<NativeCommit>(composition, 3)(composition);
        foreach (var pointer in new[] { surface, videoVisual, uiVisual, root, target, composition }) if (pointer != 0) Marshal.Release(pointer);
        surface = videoVisual = uiVisual = root = target = composition = 0;
    }
    private static T Method<T>(nint pointer, int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(pointer), slot * nint.Size));
    [StructLayout(LayoutKind.Sequential)] private struct PixelPoint { public int X, Y; }
    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess { void GetInterface(ref Guid iid, out nint value); }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTarget(nint self, nint window, [MarshalAs(UnmanagedType.Bool)] bool topmost, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateCompositionObject(nint self, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateSurface(nint self, uint width, uint height, int format, int alpha, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetContent(nint self, nint content);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddCubic(nint self,double start,float constant,float linear,float quadratic,float cubic);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EndAnimation(nint self,double end,float value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddVisual(nint self, nint child, [MarshalAs(UnmanagedType.Bool)] bool above, nint relative);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int BeginDraw(nint self, nint rect, ref Guid iid, out nint value, out PixelPoint offset);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int NativeCommit(nint self);
    [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice(nint dxgi, ref Guid iid, out nint device);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11SurfaceFromDXGISurface(nint surface, out nint inspectable);
}
