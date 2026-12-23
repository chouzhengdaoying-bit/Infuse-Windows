using System.Runtime.InteropServices;
using DiscUtils.Nfs;
namespace Luma.Infrastructure;

public interface IReadOnlyNfsFileSystem : IDisposable
{
    bool FileExists(string path);
    string[] GetDirectories(string path);
    string[] GetFiles(string path);
    long GetFileLength(string path);
    Stream OpenFile(string path,FileMode mode,FileAccess access);
}
internal sealed class NfsV3FileSystem(NfsFileSystem fileSystem) : IReadOnlyNfsFileSystem
{
    public bool FileExists(string path)=>fileSystem.FileExists(path);
    public string[] GetDirectories(string path)=>fileSystem.GetDirectories(path);
    public string[] GetFiles(string path)=>fileSystem.GetFiles(path);
    public long GetFileLength(string path)=>fileSystem.GetFileLength(path);
    public Stream OpenFile(string path,FileMode mode,FileAccess access)
    {if(mode!=FileMode.Open||access!=FileAccess.Read)throw new NotSupportedException("NFS 来源仅支持读取。");return fileSystem.OpenFile(path,mode,access);}
    public void Dispose()=>fileSystem.Dispose();
}

// One context per scan/range request. libnfs synchronous calls must be serialized.
internal sealed class NfsV4FileSystem : IReadOnlyNfsFileSystem
{
    private readonly object gate=new();
    private nint context;
    private readonly HashSet<nint> handles=[];
    private readonly Dictionary<string,Entry[]> directories=[];
    private sealed record Entry(string Path,bool Directory,long Size);
    public NfsV4FileSystem(Uri uri,int uid,int gid)
    {
        context=Api.Init();if(context==0)throw new IOException("无法创建 NFSv4 连接。");
        try
        {
            Check(Api.Version(context,4));Api.Uid(context,uid);Api.Gid(context,gid);
            Api.Timeout(context,8000);Api.Reconnect(context,1);
            if(uri.Port>0)Api.Port(context,uri.Port);
            Check(Api.Mount(context,uri.Host,Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/')));
        }
        catch{Dispose();throw;}
    }
    internal static string Normalize(string path)
    {
        var parts=path.Replace('\\','/').Split('/',StringSplitOptions.RemoveEmptyEntries);
        if(parts.Any(x=>x is "." or ".."||x.Contains('\0')))throw new ArgumentException("无效的 NFS 文件路径。");
        return string.Join('/',parts);
    }
    private void EnsureOpen()=>ObjectDisposedException.ThrowIf(context==0,this);
    private void Check(int result){if(result<0)throw new IOException("NFSv4: "+(Marshal.PtrToStringUTF8(Api.Error(context))??"请求失败"));}
    private Entry[] List(string path)
    {
        path=Normalize(path);lock(gate)
        {
            EnsureOpen();if(directories.TryGetValue(path,out var cached))return cached;
            Check(Api.OpenDir(context,"/"+path,out var directory));var entries=new List<Entry>();
            try
            {
                nint pointer;while((pointer=Api.ReadDir(context,directory))!=0)
                {
                    var row=Marshal.PtrToStructure<DirEntry>(pointer);var name=Marshal.PtrToStringUTF8(row.Name);
                    if(string.IsNullOrEmpty(name)||name is "." or ".."||name.IndexOfAny(['/', '\\'])>=0||row.Type is not (1 or 2))continue;
                    if(entries.Count>=100000)throw new IOException("NFS 目录超过 100000 项，请缩小读取范围。");
                    entries.Add(new(path.Length>0?path+"/"+name:name,row.Type==2,checked((long)row.Size)));
                }
            }
            finally{Api.CloseDir(context,directory);}
            // Cache within this short-lived session: no extra STAT per scanned file.
            if(directories.Count>=8)directories.Remove(directories.Keys.First());
            directories[path]=entries.ToArray();return directories[path];
        }
    }
    public string[] GetDirectories(string path)=>List(path).Where(x=>x.Directory).Select(x=>x.Path).ToArray();
    public string[] GetFiles(string path)=>List(path).Where(x=>!x.Directory).Select(x=>x.Path).ToArray();
    public bool FileExists(string path){path=Normalize(path);var slash=path.LastIndexOf('/');return List(slash<0?"":path[..slash]).Any(x=>!x.Directory&&x.Path==path);}
    public long GetFileLength(string path)
    {
        path=Normalize(path);lock(gate)
        {
            EnsureOpen();var slash=path.LastIndexOf('/');var parent=slash<0?"":path[..slash];
            if(directories.TryGetValue(parent,out var rows))return rows.First(x=>!x.Directory&&x.Path==path).Size;
            var buffer=Marshal.AllocHGlobal(17*8);
            try{Check(Api.Stat(context,"/"+path,buffer));if((Marshal.ReadInt64(buffer,16)&0xf000)!=0x8000)throw new IOException("NFS 路径不是普通文件。");var size=Marshal.ReadInt64(buffer,56);if(size<0)throw new IOException("NFS 文件大小超出支持范围。");return size;}
            finally{Marshal.FreeHGlobal(buffer);}
        }
    }
    public Stream OpenFile(string path,FileMode mode,FileAccess access)
    {
        if(mode!=FileMode.Open||access!=FileAccess.Read)throw new NotSupportedException("NFS 来源仅支持读取。");
        path=Normalize(path);lock(gate){EnsureOpen();var size=GetFileLength(path);Check(Api.Open(context,"/"+path,0,out var handle));handles.Add(handle);return new ReadStream(this,handle,size);}
    }
    private int Read(nint handle,byte[] buffer,int offset,int count,long position)
    {
        lock(gate)
        {
            EnsureOpen();if(!handles.Contains(handle))throw new ObjectDisposedException(nameof(ReadStream));
            var pin=GCHandle.Alloc(buffer,GCHandleType.Pinned);
            try{var result=Api.Pread(context,handle,pin.AddrOfPinnedObject()+offset,(nuint)Math.Min(count,1024*1024),(ulong)position);Check(result);return result;}
            finally{pin.Free();}
        }
    }
    private void Close(nint handle){lock(gate){if(context!=0&&handles.Remove(handle))Api.Close(context,handle);}}
    public void Dispose(){lock(gate){if(context==0)return;foreach(var handle in handles)Api.Close(context,handle);handles.Clear();Api.Destroy(context);context=0;directories.Clear();}}
    [StructLayout(LayoutKind.Sequential)]private struct DirEntry{public nint Next,Name;public ulong Inode;public uint Type,Mode;public ulong Size;}
    private sealed class ReadStream(NfsV4FileSystem owner,nint handle,long length) : Stream
    {
        private bool disposed;private long position;
        private void Ensure()=>ObjectDisposedException.ThrowIf(disposed,this);
        public override bool CanRead=>!disposed;public override bool CanSeek=>!disposed;public override bool CanWrite=>false;
        public override long Length{get{Ensure();return length;}}
        public override long Position{get{Ensure();return position;}set{Ensure();ArgumentOutOfRangeException.ThrowIfNegative(value);position=value;}}
        public override int Read(byte[] buffer,int offset,int count)
        {
            Ensure();ArgumentNullException.ThrowIfNull(buffer);ArgumentOutOfRangeException.ThrowIfNegative(offset);ArgumentOutOfRangeException.ThrowIfNegative(count);
            if(offset>buffer.Length-count)throw new ArgumentException("缓冲区范围无效。");
            if(count==0||position>=length)return 0;var read=owner.Read(handle,buffer,offset,(int)Math.Min(count,length-position),position);position+=read;return read;
        }
        public override long Seek(long offset,SeekOrigin origin){Position=checked((origin switch{SeekOrigin.Begin=>0,SeekOrigin.Current=>position,SeekOrigin.End=>length,_=>throw new ArgumentException("无效的查找方式。")})+offset);return position;}
        public override void Flush(){Ensure();}
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){if(!disposed){disposed=true;owner.Close(handle);}base.Dispose(disposing);}
    }
    private static class Api
    {
        private static readonly nint library=Load();
        private static nint Load()
        {
            var path=Path.Combine(AppContext.BaseDirectory,"NativeTools","Nfs","libnfs.dll");
            if(!OperatingSystem.IsWindows()||!File.Exists(path))throw new IOException("NFSv4 组件缺失，请重新解压完整 Winfuse 安装包。");
            var data=Marshal.AllocHGlobal(512);try{if(WSAStartup(0x0202,data)!=0)throw new IOException("无法初始化网络组件。");}finally{Marshal.FreeHGlobal(data);}
            return NativeLibrary.Load(path);
        }
        [DllImport("ws2_32.dll")]private static extern int WSAStartup(ushort version,nint data);
        private static T Bind<T>(string name)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library,"nfs_"+name));
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate nint InitFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate void ContextFn(nint context);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate nint ErrorFn(nint context);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int VersionFn(nint context,int version);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate void SetFn(nint context,int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int MountFn(nint context,[MarshalAs(UnmanagedType.LPUTF8Str)]string host,[MarshalAs(UnmanagedType.LPUTF8Str)]string export);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int PathFn(nint context,[MarshalAs(UnmanagedType.LPUTF8Str)]string path,out nint handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate nint ReadDirFn(nint context,nint directory);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate void CloseDirFn(nint context,nint directory);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int StatFn(nint context,[MarshalAs(UnmanagedType.LPUTF8Str)]string path,nint stat);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int OpenFn(nint context,[MarshalAs(UnmanagedType.LPUTF8Str)]string path,int flags,out nint handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int CloseFn(nint context,nint handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int PreadFn(nint context,nint handle,nint buffer,nuint count,ulong offset);
        internal static readonly InitFn Init=Bind<InitFn>("init_context");internal static readonly ContextFn Destroy=Bind<ContextFn>("destroy_context");
        internal static readonly ErrorFn Error=Bind<ErrorFn>("get_error");internal static readonly VersionFn Version=Bind<VersionFn>("set_version");
        internal static readonly SetFn Uid=Bind<SetFn>("set_uid"),Gid=Bind<SetFn>("set_gid"),Timeout=Bind<SetFn>("set_timeout"),Reconnect=Bind<SetFn>("set_autoreconnect"),Port=Bind<SetFn>("set_nfsport");
        internal static readonly MountFn Mount=Bind<MountFn>("mount");internal static readonly PathFn OpenDir=Bind<PathFn>("opendir");
        internal static readonly ReadDirFn ReadDir=Bind<ReadDirFn>("readdir");internal static readonly CloseDirFn CloseDir=Bind<CloseDirFn>("closedir");
        internal static readonly StatFn Stat=Bind<StatFn>("stat64");internal static readonly OpenFn Open=Bind<OpenFn>("open");internal static readonly CloseFn Close=Bind<CloseFn>("close");internal static readonly PreadFn Pread=Bind<PreadFn>("pread");
    }
}
