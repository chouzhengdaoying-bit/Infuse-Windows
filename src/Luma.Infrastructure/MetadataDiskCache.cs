namespace Luma.Infrastructure;

public record CacheStorage(long Bytes,int Files,int Retained=0);

public sealed class MetadataDiskCache(string root)
{
    public static MetadataDiskCache Shared {get;}=new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma"));
    private static readonly string[] Directories=["artwork","video-artwork-v2","embedded-artwork"];
    // Only generated cache files in these exact folders. Never traverse linked
    // directories or touch the library, credentials, preferences or source art.
    private IEnumerable<string> Files()
    {
        foreach(var name in Directories)
        {
            var folder=Path.Combine(root,name);
            if(!Directory.Exists(folder)||(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)continue;
            foreach(var file in Directory.EnumerateFiles(folder,"*",SearchOption.TopDirectoryOnly))
                if((Path.GetExtension(file) is ".image" or ".jpg")&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)==0)yield return file;
        }
    }
    public Task<CacheStorage> MeasureAsync(CancellationToken ct=default)=>Task.Run(()=>
    {
        long bytes=0;var count=0;
        foreach(var file in Files()){ct.ThrowIfCancellationRequested();try{bytes+=new FileInfo(file).Length;count++;}catch(FileNotFoundException){}}
        return new CacheStorage(bytes,count);
    },ct);
    public Task<CacheStorage> ClearAsync(CancellationToken ct=default)=>Task.Run(()=>
    {
        long bytes=0;var count=0;var retained=0;
        foreach(var file in Files())
        {
            ct.ThrowIfCancellationRequested();try{var size=new FileInfo(file).Length;File.Delete(file);bytes+=size;count++;}
            catch(FileNotFoundException){}catch(IOException){retained++;}catch(UnauthorizedAccessException){retained++;}
        }
        return new CacheStorage(bytes,count,retained);
    },ct);
}
