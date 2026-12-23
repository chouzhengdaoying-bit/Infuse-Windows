using System.Runtime.InteropServices;
namespace Luma.Infrastructure;

public record VideoFrame(int Width,int Height,int SourceWidth,int SourceHeight,byte[] Bgra)
{
    public VideoFrame Resize(int maximumDimension)
    {
        var scale=Math.Min(1.0,Math.Max(1,maximumDimension)/(double)Math.Max(Width,Height));
        if(scale>=1)return this;
        var width=Math.Max(1,(int)Math.Round(Width*scale));var height=Math.Max(1,(int)Math.Round(Height*scale));
        var pixels=new byte[checked(width*height*4)];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++)
        {
            var from=((int)((long)y*Height/height)*Width+(int)((long)x*Width/width))*4;var to=(y*width+x)*4;
            pixels[to]=Bgra[from];pixels[to+1]=Bgra[from+1];pixels[to+2]=Bgra[from+2];pixels[to+3]=Bgra[from+3];
        }
        return new(width,height,SourceWidth,SourceHeight,pixels);
    }
}
public sealed partial class MpvPlayerController
{
    // Readback is reduced before allocating managed pixels. No JPEG encoding, file IO or decode.
    public VideoFrame CaptureFrame(int maximumDimension=640,bool rendered=true,bool reducedReadback=true,bool fullSize=false)
    {
        nint client;
        lock(gate)
        {
            if(handle==0)throw new InvalidOperationException("视频尚未打开。");
            client=mpv_create_client(handle,"winfuse_frame");
            if(client==0)throw new InvalidOperationException("无法获取视频帧客户端。");
        }
        // The separate client retains the core while readback runs, without holding
        // the UI/control lock. Closing waits for this client to detach naturally.
        try
        {
            var arguments=new List<string>{"screenshot-raw",rendered?"window":"video","bgr0"};
            if(reducedReadback&&!fullSize)arguments.Add(Math.Clamp(maximumDimension,24,1280).ToString(System.Globalization.CultureInfo.InvariantCulture));
            var values=arguments.Select(Marshal.StringToCoTaskMemUTF8).ToArray();var argv=Marshal.AllocHGlobal((values.Length+1)*IntPtr.Size);MpvNode result=default;
            try
            {
                for(int i=0;i<values.Length;i++)Marshal.WriteIntPtr(argv,i*IntPtr.Size,values[i]);Marshal.WriteIntPtr(argv,values.Length*IntPtr.Size,0);
                var error=mpv_command_ret(client,argv,out result);
                if(error<0&&reducedReadback)
                {
                    // Older stock libmpv builds don't accept the bounded-readback argument.
                    if(result.Format!=0){mpv_free_node_contents(ref result);result=default;}
                    Marshal.WriteIntPtr(argv,3*IntPtr.Size,0);error=mpv_command_ret(client,argv,out result);
                }
                Check(error,"获取视频帧");
                if(result.Format!=8)throw new IOException("无可用视频帧。");
                var list=Marshal.PtrToStructure<MpvNodeList>(result.Data);
                MpvNode Field(string key)
                {
                    for(int i=0;i<list.Count;i++)if(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(list.Keys,i*IntPtr.Size))==key)return Marshal.PtrToStructure<MpvNode>(list.Values+i*Marshal.SizeOf<MpvNode>());
                    throw new IOException("视频帧缺失字段。");
                }
                var sourceWidth=checked((int)Field("w").Integer);var sourceHeight=checked((int)Field("h").Integer);var stride=checked((int)Field("stride").Integer);
                var bytes=Marshal.PtrToStructure<MpvByteArray>(Field("data").Data);
                if(sourceWidth<=0||sourceHeight<=0||stride<sourceWidth*4||bytes.Size<(ulong)stride*(ulong)sourceHeight)throw new IOException("视频帧尺寸无效。");
                var scale=fullSize?1.0:Math.Min(1.0,Math.Clamp(maximumDimension,24,1280)/(double)Math.Max(sourceWidth,sourceHeight));
                var width=Math.Max(1,(int)Math.Round(sourceWidth*scale));var height=Math.Max(1,(int)Math.Round(sourceHeight*scale));
                var output=new byte[checked(width*height*4)];
                if(width==sourceWidth&&height==sourceHeight)
                {
                    for(int y=0;y<height;y++)Marshal.Copy(bytes.Data+y*stride,output,y*width*4,width*4);
                    for(int a=3;a<output.Length;a+=4)output[a]=255;
                    return new(width,height,sourceWidth,sourceHeight,output);
                }
                var row=new byte[checked(sourceWidth*4)];
                for(int y=0;y<height;y++)
                {
                    Marshal.Copy(bytes.Data+(int)((long)y*sourceHeight/height)*stride,row,0,row.Length);
                    for(int x=0;x<width;x++){var from=(int)((long)x*sourceWidth/width)*4;var to=(y*width+x)*4;output[to]=row[from];output[to+1]=row[from+1];output[to+2]=row[from+2];output[to+3]=255;}
                }
                return new(width,height,sourceWidth,sourceHeight,output);
            }
            finally{if(result.Format!=0)mpv_free_node_contents(ref result);Marshal.FreeHGlobal(argv);foreach(var value in values)Marshal.FreeCoTaskMem(value);}
        }
        finally{mpv_destroy(client);}
    }
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern nint mpv_create_client(nint handle,[MarshalAs(UnmanagedType.LPUTF8Str)]string name);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern void mpv_destroy(nint handle);
    [StructLayout(LayoutKind.Explicit,Size=16)]private struct MpvNode{[FieldOffset(0)]public nint Data;[FieldOffset(0)]public long Integer;[FieldOffset(8)]public int Format;}
    [StructLayout(LayoutKind.Sequential)]private struct MpvNodeList{public int Count;public nint Values,Keys;}
    [StructLayout(LayoutKind.Sequential)]private struct MpvByteArray{public nint Data;public ulong Size;}
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern int mpv_command_ret(nint handle,nint arguments,out MpvNode result);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern void mpv_free_node_contents(ref MpvNode node);
}
