using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using WinRT;
namespace Luma.App;
internal sealed class SwapChainVideoHost(SwapChainPanel panel) : IDisposable
{
    [ComImport,Guid("63aad0b8-7c24-40ff-85a8-640d944cc325"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISwapChainPanelNative{void SetSwapChain(nint swapChain);}
    private ISwapChainPanelNative? native;
    private nint chain2;
    [StructLayout(LayoutKind.Sequential)]private struct Matrix{public float M11,M12,M21,M22,M31,M32;}
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int SetMatrix(nint self,ref Matrix matrix);
    public void Attach(nint swapChain)
    {
        Detach();
        native=panel.As<ISwapChainPanelNative>();native.SetSwapChain(swapChain);
        var iid=new Guid("a8be2ac4-199f-4946-b331-79599fb98de7");Marshal.ThrowExceptionForHR(Marshal.QueryInterface(swapChain,ref iid,out chain2));UpdateScale();
    }
    public void UpdateScale()
    {
        if(chain2==0)return;var vtable=Marshal.ReadIntPtr(chain2);var set=Marshal.GetDelegateForFunctionPointer<SetMatrix>(Marshal.ReadIntPtr(vtable,34*IntPtr.Size));
        var matrix=new Matrix{M11=1/panel.CompositionScaleX,M22=1/panel.CompositionScaleY};Marshal.ThrowExceptionForHR(set(chain2,ref matrix));
    }
    public void Show(bool visible){/* XAML controls compose above video; keep playback visible during dialogs. */}
    internal bool Attached=>chain2!=0;
    internal void Detach()
    {
        try{native?.SetSwapChain(0);}
        finally
        {
            native=null;
            if(chain2!=0){Marshal.Release(chain2);chain2=0;}
        }
    }
    public void Dispose()=>Detach();
}
