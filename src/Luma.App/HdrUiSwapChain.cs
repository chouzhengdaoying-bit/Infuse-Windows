using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Graphics.DirectX;
using WinRT;

namespace Luma.App;

// The HDR presentation boundary is a DXGI FP16/scRGB swap chain. An FP16
// CompositionDrawingSurface alone does not make the WinUI renderer HDR.
// SDR UI inputs are decoded to linear light and matched to the Windows white
// level before mixing with HDR layers. All alpha stays premultiplied.
internal sealed class HdrUiSwapChain : IDisposable
{
    private CanvasSwapChain? chain;
    private nint nativeChain;
    private nint compositionDevice,compositionTarget,compositionVisual;
    private readonly CanvasDevice device;
    internal CanvasSwapChainPanel Panel {get;}=new(){IsHitTestVisible=false};
    internal float ReferenceWhiteNits {get;private set;}=80;
    internal long Presents {get;private set;}
    internal bool ColorSpaceApplied {get;private set;}
    internal DirectXPixelFormat Format=>chain?.Format??DirectXPixelFormat.Unknown;
    internal long BackBufferBytes=>chain is {} value?(long)value.SizeInPixels.Width*value.SizeInPixels.Height*8*value.BufferCount:0;
    internal HdrUiSwapChain(CanvasDevice device,float width,float height,float dpi,float whiteNits)
    {
        this.device=device;
        try
        {
            chain=new(device,width,height,dpi,DirectXPixelFormat.R16G16B16A16Float,2,CanvasAlphaMode.Premultiplied);
            var wrapper=chain.As<ICanvasResourceWrapperNative>();
            var iid=new Guid("94d99bdb-f1f8-4ab0-b236-7da0170edab1");
            wrapper.GetNativeResource(0,dpi,ref iid,out nativeChain);
            ApplyColorSpace();SetReferenceWhite(whiteNits);Panel.SwapChain=chain;
        }
        catch{Dispose();throw;}
    }
    internal void SetReferenceWhite(float nits)=>ReferenceWhiteNits=(float)(HdrDisplayProfile.Positive(nits)??80);
    private void ApplyColorSpace()
    {
        const int linearScRgb=1;
        Marshal.ThrowExceptionForHR(Method<CheckColorSpace>(nativeChain,37)(nativeChain,linearScRgb,out var support));
        if((support&1)==0)throw new NotSupportedException("FP16 scRGB presentation is unavailable on this display adapter");
        Marshal.ThrowExceptionForHR(Method<SetColorSpace>(nativeChain,38)(nativeChain,linearScRgb));
        ColorSpaceApplied=true;
    }
    internal void Resize(float width,float height,float dpi)
    {
        if(chain==null)return;
        chain.ResizeBuffers(width,height,dpi);ApplyColorSpace();
    }
    // Native DirectComposition hosting also supports a transparent HDR UI
    // layer. WinUI SwapChainPanel is opaque, so it cannot be used for that role.
    internal void AttachToWindow(nint window)
    {
        if(compositionTarget!=0)throw new InvalidOperationException("HDR target already attached");
        nint dxgi=0;
        try
        {
            var dxgiId=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Method<GetDevice>(nativeChain,7)(nativeChain,ref dxgiId,out dxgi));
            var compositionId=new Guid("c37ea93a-e7aa-450d-b16f-9746cb0407f3");
            Marshal.ThrowExceptionForHR(DCompositionCreateDevice(dxgi,ref compositionId,out compositionDevice));
            Marshal.ThrowExceptionForHR(Method<CreateTarget>(compositionDevice,6)(compositionDevice,window,true,out compositionTarget));
            Marshal.ThrowExceptionForHR(Method<CreateVisual>(compositionDevice,7)(compositionDevice,out compositionVisual));
            Panel.SwapChain=null;
            Marshal.ThrowExceptionForHR(Method<SetContent>(compositionVisual,15)(compositionVisual,nativeChain));
            Marshal.ThrowExceptionForHR(Method<SetContent>(compositionTarget,3)(compositionTarget,compositionVisual));
            Marshal.ThrowExceptionForHR(Method<Commit>(compositionDevice,3)(compositionDevice));
        }
        catch{ReleaseComposition();throw;}
        finally{if(dxgi!=0)Marshal.Release(dxgi);}
    }
    internal void Draw(ICanvasImage? sdrUi,Action<CanvasDrawingSession>? hdrLayers=null)
    {
        if(chain==null)throw new ObjectDisposedException(nameof(HdrUiSwapChain));
        using(var drawing=chain.CreateDrawingSession(Microsoft.UI.Colors.Transparent))
        {
            drawing.EffectBufferPrecision=CanvasBufferPrecision.Precision16Float;
            if(sdrUi!=null)
            {
                using var sourceProfile=new ColorManagementProfile(CanvasColorSpace.Srgb);
                using var outputProfile=new ColorManagementProfile(CanvasColorSpace.ScRgb);
                using var linear=new ColorManagementEffect{Source=sdrUi,SourceColorProfile=sourceProfile,OutputColorProfile=outputProfile,BufferPrecision=CanvasBufferPrecision.Precision16Float};
                var white=ReferenceWhiteNits/80;
                using var matched=new ColorMatrixEffect{Source=linear,ColorMatrix=new Matrix5x4{M11=white,M22=white,M33=white,M44=1},AlphaMode=CanvasAlphaMode.Premultiplied,ClampOutput=false,BufferPrecision=CanvasBufferPrecision.Precision16Float};
                drawing.DrawImage(matched);
            }
            hdrLayers?.Invoke(drawing);
        }
        chain.Present(1);Presents++;
    }
    // Read the actual DXGI back buffer only in opt-in local QA, never in the
    // normal rendering path. This verifies HDR values survive the output target.
    internal byte[] ReadBackBufferQa()
    {
        if(!StartupTrace.LocalQa)throw new InvalidOperationException("HDR readback is local QA only");
        nint surface=0,inspectable=0;
        try
        {
            var iid=new Guid("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
            // FLIP_SEQUENTIAL preserves the previously presented buffer.
            var current=Method<CurrentBuffer>(nativeChain,36)(nativeChain);
            var previous=(current+(uint)chain!.BufferCount-1)%(uint)chain.BufferCount;
            Marshal.ThrowExceptionForHR(Method<GetBuffer>(nativeChain,9)(nativeChain,previous,ref iid,out surface));
            Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(surface,out inspectable));
            using var projected=WinRT.MarshalInterface<Windows.Graphics.DirectX.Direct3D11.IDirect3DSurface>.FromAbi(inspectable);
            using var bitmap=CanvasBitmap.CreateFromDirect3D11Surface(device,projected);
            return bitmap.GetPixelBytes();
        }
        finally{if(inspectable!=0)Marshal.Release(inspectable);if(surface!=0)Marshal.Release(surface);}
    }
    public void Dispose()
    {
        Panel.SwapChain=null;
        ReleaseComposition();
        if(nativeChain!=0){Marshal.Release(nativeChain);nativeChain=0;}
        chain?.Dispose();chain=null;
    }
    private void ReleaseComposition()
    {
        if(compositionTarget!=0)Method<SetContent>(compositionTarget,3)(compositionTarget,0);
        if(compositionDevice!=0)Method<Commit>(compositionDevice,3)(compositionDevice);
        foreach(var pointer in new[]{compositionVisual,compositionTarget,compositionDevice})if(pointer!=0)Marshal.Release(pointer);
        compositionVisual=compositionTarget=compositionDevice=0;
    }
    [ComImport,Guid("5F10688D-EA55-4D55-A3B0-4DDB55C0C20A"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICanvasResourceWrapperNative{void GetNativeResource(nint device,float dpi,ref Guid iid,out nint resource);}
    private static T Method<T>(nint pointer,int slot)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(pointer),slot*nint.Size));
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int CheckColorSpace(nint self,int space,out uint support);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int SetColorSpace(nint self,int space);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate uint CurrentBuffer(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int GetBuffer(nint self,uint index,ref Guid iid,out nint buffer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int GetDevice(nint self,ref Guid iid,out nint device);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int CreateTarget(nint self,nint window,[MarshalAs(UnmanagedType.Bool)]bool topmost,out nint target);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int CreateVisual(nint self,out nint visual);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int SetContent(nint self,nint content);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Commit(nint self);
    [DllImport("d3d11.dll")]private static extern int CreateDirect3D11SurfaceFromDXGISurface(nint surface,out nint inspectable);
    [DllImport("dcomp.dll")]private static extern int DCompositionCreateDevice(nint dxgiDevice,ref Guid iid,out nint device);
}
