using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Luma.Infrastructure;

// Read container metadata by seeking past video payloads. Never decode a frame,
// load a whole movie, or write beside the user's media. Matroska element IDs:
// https://www.matroska.org/technical/elements.html
public sealed class EmbeddedArtwork(string directory)
{
    public static EmbeddedArtwork Shared {get;}=new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","embedded-artwork"));
    private const int Maximum=20*1024*1024;
    private readonly SemaphoreSlim slot=new(1,1);
    public async Task<string?> ResolveAsync(string path,CancellationToken ct=default)
    {
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!File.Exists(path))return null;
        await slot.WaitAsync(ct).ConfigureAwait(false);
        try{return await Task.Run(()=>Extract(path,ct),ct).ConfigureAwait(false);}
        finally{slot.Release();}
    }
    private string? Extract(string path,CancellationToken ct)
    {
        var info=new FileInfo(path);
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{info.FullName.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|v1")));
        var target=Path.Combine(directory,key+".image");
        if(File.Exists(target))return target;
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        byte[]? image=Path.GetExtension(path).ToLowerInvariant() switch
        {".mkv" or ".mka" or ".webm"=>Matroska(stream,ct),".mp4" or ".m4v" or ".mov" or ".m4a"=>Mp4(stream,0,stream.Length,0,false,ct),_=>null};
        if(image==null||!IsImage(image))return null;
        ct.ThrowIfCancellationRequested();Directory.CreateDirectory(directory);
        var temporary=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllBytes(temporary,image);ct.ThrowIfCancellationRequested();File.Move(temporary,target,true);return target;}
        finally{File.Delete(temporary);}
    }
    private static bool IsImage(byte[] value)=>value.Length>8&&
        (value[0]==0xff&&value[1]==0xd8&&value[2]==0xff||value.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}));
    private static byte[] Read(Stream stream,long offset,int count)
    {var bytes=new byte[count];stream.Position=offset;stream.ReadExactly(bytes);return bytes;}
    private static (ulong Value,bool Unknown) Vint(Stream stream,bool id)
    {
        var first=stream.ReadByte();if(first<=0)throw new InvalidDataException("Invalid EBML integer");
        var count=1;var marker=0x80;while((first&marker)==0){marker>>=1;count++;}
        if(count>(id?4:8))throw new InvalidDataException("Oversized EBML integer");
        ulong value=(ulong)(id?first:first&(marker-1));var unknown=!id&&value==(ulong)(marker-1);
        for(var i=1;i<count;i++){var next=stream.ReadByte();if(next<0)throw new EndOfStreamException();value=(value<<8)|(byte)next;unknown&=next==255;}
        return(value,unknown);
    }
    private static IEnumerable<(ulong Id,long Start,long End)> Elements(Stream stream,long start,long end,CancellationToken ct)
    {
        var count=0;while(start<end&&count++<100000)
        {
            ct.ThrowIfCancellationRequested();stream.Position=start;var id=Vint(stream,true).Value;var size=Vint(stream,false);
            var content=stream.Position;if(content>end||!size.Unknown&&size.Value>(ulong)(end-content))throw new InvalidDataException("EBML element exceeds container");
            var next=size.Unknown?end:content+(long)size.Value;
            yield return(id,content,next);if(next<=start)yield break;start=next;
        }
    }
    private static byte[]? Matroska(Stream stream,CancellationToken ct)
    {
        (long Start,int Count,int Rank)? best=null;
        foreach(var segment in Elements(stream,0,stream.Length,ct).Where(x=>x.Id==0x18538067))
        foreach(var attachments in Elements(stream,segment.Start,segment.End,ct).Where(x=>x.Id==0x1941A469))
        foreach(var file in Elements(stream,attachments.Start,attachments.End,ct).Where(x=>x.Id==0x61A7))
        {
            string name="",type="";long offset=0,length=0;
            foreach(var part in Elements(stream,file.Start,file.End,ct))
            {
                if(part.Id==0x466E&&part.End-part.Start<=4096)name=Encoding.UTF8.GetString(Read(stream,part.Start,(int)(part.End-part.Start)));
                if(part.Id==0x4660&&part.End-part.Start<=256)type=Encoding.ASCII.GetString(Read(stream,part.Start,(int)(part.End-part.Start)));
                if(part.Id==0x465C){offset=part.Start;length=part.End-part.Start;}
            }
            if(length is <=8 or >Maximum||!(type is "image/jpeg" or "image/png")&&!new[]{".jpg",".jpeg",".png"}.Contains(Path.GetExtension(name).ToLowerInvariant()))continue;
            var rank=name.StartsWith("cover",StringComparison.OrdinalIgnoreCase)||name.StartsWith("poster",StringComparison.OrdinalIgnoreCase)?2:1;
            if(best==null||rank>best.Value.Rank)best=(offset,(int)length,rank);
        }
        return best is {} chosen?Read(stream,chosen.Start,chosen.Count):null;
    }
    private static byte[]? Mp4(Stream stream,long start,long end,int depth,bool cover,CancellationToken ct)
    {
        if(depth>8)return null;
        var count=0;while(end-start>=8&&count++<100000)
        {
            ct.ThrowIfCancellationRequested();var head=Read(stream,start,8);long size=BinaryPrimitives.ReadUInt32BigEndian(head);var kind=Encoding.ASCII.GetString(head,4,4);var header=8;
            if(size==1){if(end-start<16)break;var large=BinaryPrimitives.ReadUInt64BigEndian(Read(stream,start+8,8));if(large>long.MaxValue)return null;size=(long)large;header=16;}
            if(size==0)size=end-start;if(size<header||size>end-start)return null;
            var content=start+header;var next=start+size;
            if(kind=="data"&&cover&&next-content is >8 and <=Maximum+8)
            {var data=Read(stream,content+8,(int)(next-content-8));if(IsImage(data))return data;}
            if(kind is "moov" or "udta" or "meta" or "ilst" or "covr")
            {var result=Mp4(stream,content+(kind=="meta"?4:0),next,depth+1,kind=="covr",ct);if(result!=null)return result;}
            start=next;
        }
        return null;
    }
}
