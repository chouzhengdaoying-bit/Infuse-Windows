using System.Runtime.InteropServices;

namespace Luma.Infrastructure;

// Only use libbluray from the player's private runtime. Reading an ISO does
// not require a mount point, an external process, or filesystem changes.
internal sealed class BluRayTitle : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Open([MarshalAs(UnmanagedType.LPUTF8Str)]string path,nint keyFile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Release(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Titles(nint handle,byte flags,uint minSeconds);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Main(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Info(nint handle,uint title,uint angle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Select(nint handle,uint title);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Read(nint handle,[Out] byte[] buffer,int length);

    private sealed class Api
    {
        private readonly nint module=NvidiaRtxVideoSdk.LoadModule(
            Path.Combine(AppContext.BaseDirectory,"NativeTools","mpv","libbluray-4.dll"));
        private T Bind<T>(string name) where T:Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,name));
        internal readonly Open OpenDisc;
        internal readonly Release Close,FreeInfo;
        internal readonly Titles GetTitles;
        internal readonly Main GetMain;
        internal readonly Info GetInfo;
        internal readonly Select SelectTitle;
        internal readonly Read ReadBytes;
        internal Api()
        {
            OpenDisc=Bind<Open>("bd_open");
            Close=Bind<Release>("bd_close");FreeInfo=Bind<Release>("bd_free_title_info");
            GetTitles=Bind<Titles>("bd_get_titles");GetMain=Bind<Main>("bd_get_main_title");
            GetInfo=Bind<Info>("bd_get_title_info");SelectTitle=Bind<Select>("bd_select_title");
            ReadBytes=Bind<Read>("bd_read");
        }
    }

    private static readonly Lazy<Api> Runtime=new(()=>new());
    private readonly Api api;
    private nint handle;
    private uint index;
    public double Duration {get;private set;}
    private BluRayTitle(Api api,nint handle){this.api=api;this.handle=handle;}

    public static BluRayTitle? TryOpen(string path)
    {
        if(!OperatingSystem.IsWindows()||!Path.IsPathFullyQualified(path))return null;
        Api api;
        try{api=Runtime.Value;}
        catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException){return null;}
        var handle=api.OpenDisc(path,0);
        if(handle==0)return null;
        var title=new BluRayTitle(api,handle);
        try
        {
            // Match mpv's bd://longest title filtering. BLURAY_TITLE_INFO
            // starts with uint32 index, uint32 playlist and uint64 duration.
            const byte relevant=3;
            var count=api.GetTitles(handle,relevant,0);
            if(count==0)return null;
            var main=api.GetMain(handle);
            if(main<0||main>=count)return null;
            var info=api.GetInfo(handle,(uint)main,0);
            if(info==0)return null;
            try
            {
                var seconds=Marshal.ReadInt64(info,8)/90000d;
                if(seconds<=0||seconds>=TimeSpan.MaxValue.TotalSeconds)return null;
                title.index=(uint)main;
                title.Duration=seconds;
                return title;
            }
            finally{api.FreeInfo(info);}
        }
        finally{if(title.Duration==0)title.Dispose();}
    }

    public async Task WriteProbeAsync(Stream destination,CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(handle==0,this);
        ct.ThrowIfCancellationRequested();
        if(api.SelectTitle(handle,index)==0)throw new IOException("Cannot select Blu-ray playlist.");
        // MediaInfo cannot inspect the A/V tracks inside an ISO. Feed a
        // bounded M2TS prefix through stdin, with no copy of the disc on disk.
        var block=new byte[192*1024];
        for(var i=0;i<32;i++)
        {
            ct.ThrowIfCancellationRequested();
            var bytes=api.ReadBytes(handle,block,block.Length);
            if(bytes<0)throw new IOException("Cannot read Blu-ray playlist.");
            if(bytes==0)break;
            await destination.WriteAsync(block.AsMemory(0,bytes),ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        var closed=Interlocked.Exchange(ref handle,0);
        if(closed!=0)api.Close(closed);
    }
}
