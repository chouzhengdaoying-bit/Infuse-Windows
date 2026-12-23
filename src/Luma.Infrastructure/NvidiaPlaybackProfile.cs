using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Luma.Infrastructure;

public static class NvidiaPlaybackProfile
{
    private const uint LegacyFrameGeneration=0xB0D384C0;
    private static readonly object Gate=new();
    private static nint nvapi;
    private static readonly HashSet<string> prepared=new(StringComparer.OrdinalIgnoreCase);
    public static (int SettingsWritten,bool Saved) LastPreparation {get;private set;}
    public static void PrepareVfg(string executable)=>PrepareProfile(executable);
    private static void PrepareProfile(string executable)
    {
        lock(Gate)
        {
            executable=Path.GetFullPath(executable);var cacheKey=executable;if(prepared.Contains(cacheKey))return;
            LastPreparation=default;
            nvapi=nvapi==0?NativeLibrary.Load(Path.Combine(Environment.SystemDirectory,"nvapi64.dll")):nvapi;
            Check(Function<Simple>(0x0150e828)());
            Check(Function<CreateSession>(0x0694d52e)(out var session));
            try
            {
                Check(Function<Session>(0x375dbd6b)(session));
                using var application=Block(16396,3);WriteText(application.Pointer,8,Path.GetFullPath(executable));
                var find=Function<FindApplication>(0xeee566b2)(session,Path.GetFullPath(executable),out var profile,application.Pointer);
                var dirty=false;
                if(find==-166)
                {
                    var name="Winfuse D3D11";
                    var found=Function<FindProfile>(0x7e4a9a0b)(session,name,out profile);
                    if(found!=0)
                    {
                        using var info=Block(4116,1);WriteText(info.Pointer,4,name);
                        Check(Function<CreateProfile>(0xcc176068)(session,info.Pointer,out profile));
                    }
                    WriteText(application.Pointer,4104,"Winfuse");
                    Check(Function<CreateApplication>(0x4347a9de)(session,profile,application.Pointer));
                    dirty=true;
                }
                else Check(find);
                // Keep diagnostic overlays disabled in the application's scoped profile.
                var settings=new List<(uint,uint)>{(LegacyFrameGeneration,0u),(0xB053C379u,0u),(0xB01B8B02u,0u)};
                // Request G-SYNC and vsync for this executable; never change global display settings.
                settings.AddRange([(0x10A879CFu,0u),(0x10A879ACu,0u),(0x10A879CEu,1u),(0x00A879CFu,0x47814940u)]);
                foreach(var (id,value) in settings)
                {
                    using var existing=Block(12320,1);
                    uint reserved=0;
                    var read=Function<GetSetting>(0xea99498d)(session,profile,id,existing.Pointer,ref reserved);
                    // An inherited matching value is insufficient: retain an
                    // explicit app-scoped override even if globals later change.
                    if(read==0&&Marshal.ReadInt32(existing.Pointer,4104)==0&&Marshal.ReadInt32(existing.Pointer,4108)==0&&
                       Marshal.ReadInt32(existing.Pointer,4112)==0&&unchecked((uint)Marshal.ReadInt32(existing.Pointer,8220))==value)continue;
                    using var setting=Block(12320,1);
                    Marshal.WriteInt32(setting.Pointer,4100,unchecked((int)id));Marshal.WriteInt32(setting.Pointer,8220,(int)value);
                    // Current NVIDIA drivers expose feature settings through this extended DRS entry.
                    Check(Function<SetSetting>(0x8a2cf5f5)(session,profile,setting.Pointer,0,0));
                    dirty=true;LastPreparation=(LastPreparation.SettingsWritten+1,false);
                }
                if(dirty){Check(Function<Session>(0xfcbc7e14)(session));LastPreparation=(LastPreparation.SettingsWritten,true);}
                foreach(var (id,value) in settings)
                {
                    using var setting=Block(12320,1);Marshal.WriteInt32(setting.Pointer,4100,unchecked((int)id));
                    uint reserved=0;Check(Function<GetSetting>(0xea99498d)(session,profile,id,setting.Pointer,ref reserved));
                    if(unchecked((uint)Marshal.ReadInt32(setting.Pointer,8220))!=value)throw new InvalidOperationException("NVIDIA driver setting readback mismatch.");
                }
                prepared.Add(cacheKey);
            }
            finally{Function<Session>(0xdad9cff8)(session);}
        }
    }
    private static T Function<T>(uint id)where T:Delegate
    {
        var pointer=Marshal.GetDelegateForFunctionPointer<Query>(NativeLibrary.GetExport(nvapi,"nvapi_QueryInterface"))(id);
        if(pointer==0)throw new NotSupportedException("当前 NVIDIA 驱动不支持播放配置接口。");
        return Marshal.GetDelegateForFunctionPointer<T>(pointer);
    }
    private static void Check(int status){if(status!=0)throw new InvalidOperationException("NVIDIA 驱动配置失败："+status);}
    private static Buffer Block(int size,int version)=>new(size,version);
    private static void WriteText(nint block,int offset,string text){var bytes=System.Text.Encoding.Unicode.GetBytes(text+'\0');if(bytes.Length>4096)throw new ArgumentException("程序路径过长。");Marshal.Copy(bytes,0,block+offset,bytes.Length);}
    private sealed class Buffer:IDisposable
    {
        public nint Pointer{get;}
        public Buffer(int size,int version){Pointer=Marshal.AllocHGlobal(size);Marshal.Copy(new byte[size],0,Pointer,size);Marshal.WriteInt32(Pointer,size|(version<<16));}
        public void Dispose()=>Marshal.FreeHGlobal(Pointer);
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate nint Query(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Simple();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int CreateSession(out nint session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Session(nint session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Unicode)]private delegate int FindApplication(nint session,[MarshalAs(UnmanagedType.LPWStr)]string path,out nint profile,nint application);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Unicode)]private delegate int FindProfile(nint session,[MarshalAs(UnmanagedType.LPWStr)]string name,out nint profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int CreateProfile(nint session,nint info,out nint profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int CreateApplication(nint session,nint profile,nint application);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int SetSetting(nint session,nint profile,nint setting,uint reserved,uint reserved2);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetSetting(nint session,nint profile,uint id,nint setting,ref uint reserved);
}
