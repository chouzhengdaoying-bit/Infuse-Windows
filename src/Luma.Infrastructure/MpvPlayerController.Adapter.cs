using System.Runtime.InteropServices;
namespace Luma.Infrastructure;
public sealed partial class MpvPlayerController
{
    // Inspect the device attached to the live swap chain, rather than reporting a preference.
    private (string Name,string Luid)? SwapChainAdapter()
    {
        var swap=SwapChain;if(swap==0)return null;nint device=0,adapter=0,description=0;
        try
        {
            var iid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            if(Method<GetDevice>(swap,7)(swap,ref iid,out device)<0||device==0)return null;
            if(Method<GetAdapter>(device,7)(device,out adapter)<0||adapter==0)return null;
            description=Marshal.AllocHGlobal(304);
            if(Method<GetDescription>(adapter,8)(adapter,description)<0)return null;
            // DXGI_ADAPTER_DESC ends with the adapter LUID on both ABIs.
            var luid=Marshal.ReadInt64(description,256+4*sizeof(uint)+3*IntPtr.Size);
            return (Marshal.PtrToStringUni(description,128)!.TrimEnd('\0').Trim(),luid.ToString("x16"));
        }
        finally{if(description!=0)Marshal.FreeHGlobal(description);if(adapter!=0)Marshal.Release(adapter);if(device!=0)Marshal.Release(device);}
    }
    private static T Method<T>(nint pointer,int slot) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(pointer),slot*IntPtr.Size));
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int GetDevice(nint self,ref Guid iid,out nint device);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int GetAdapter(nint self,out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int GetDescription(nint self,nint description);
}
