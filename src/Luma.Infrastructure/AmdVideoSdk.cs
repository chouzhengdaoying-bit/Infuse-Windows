using System.Runtime.InteropServices;
using Luma.Core;
namespace Luma.Infrastructure;

internal static class AmdVideoSdk
{
    internal static string ModulePath=>Path.Combine(AppContext.BaseDirectory,"NativeTools","mpv","winfuse-amf.dll");
    [StructLayout(LayoutKind.Sequential)]internal struct Status{public uint Size,Active,Error,Reserved;public ulong SrFrames,HdrFrames;}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetStatus(ref Status status);
    private static readonly Lazy<GetStatus> read=new(()=>Marshal.GetDelegateForFunctionPointer<GetStatus>(NativeLibrary.GetExport(NvidiaRtxVideoSdk.LoadModule(ModulePath),"WinfuseAmfGetStatus")));
    internal static Status Read(){var value=new Status{Size=(uint)Marshal.SizeOf<Status>()};if(read.Value(ref value)==0)throw new InvalidOperationException("AMF status ABI mismatch");return value;}
    internal static string Options(VideoEnhancementMode sr,VideoEnhancementMode hdr,bool displayHdr)=>$"amf_sr={Mode(sr)},amf_hdr={Mode(hdr)},amf_display_hdr={(displayHdr?1:0)}";
    private static int Mode(VideoEnhancementMode value)=>value switch{VideoEnhancementMode.Enabled=>1,VideoEnhancementMode.Disabled=>2,_=>0};
}
