using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Globalization;
using System.Text.Json;
static double N(MpvPlayerController p,string name)=>double.TryParse(p.Read(name),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:0;
var results=new List<object>();
foreach(var size in new[]{1,3,6})
{
 var width=640*size;var height=360*size;
 var fixture=Path.Combine(Path.GetTempPath(),"winfuse-frc-pattern-"+Guid.NewGuid().ToString("N")+".y4m");
 try
 {
  await using(var file=File.Create(fixture))
  {
   await file.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"YUV4MPEG2 W{width} H{height} F24:1 Ip A1:1 C420jpeg\n"));
   var plane=new byte[width*height*3/2];
   for(int n=0;n<36;n++)
   {
    for(int y=0;y<height;y++)for(int x=0;x<width;x++)plane[y*width+x]=(byte)(35+((x/(24*size)+y/(24*size))%2)*10);
    Array.Fill(plane,(byte)128,width*height,width*height/2);
    for(int y=140*size;y<220*size;y++)for(int x=0;x<90*size;x++)plane[y*width+(40+n*6)*size+x]=(byte)(210+(x%(9*size)<3*size?15:0));
    await file.WriteAsync("FRAME\n"u8.ToArray());await file.WriteAsync(plane);
   }
  }
  foreach(var setting in new[]{("high","native"),("high","performance"),("super","performance")})
  {
   var (profile,search)=setting;
   using var host=new NativeVideoHost(0);host.Resize(0,0,1280,720);host.Show(false);
   await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
   await player.OpenAsync(new(){Id="pattern",Title="pattern",Path=fixture},new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:.125,GpuAdapter:"AMD Radeon(TM) 890M Graphics",OutputWidth:1280,OutputHeight:720));
   await player.SetAsync("d3d11va-zero-copy","yes");
   await player.SetAsync("vf",$"format=d3d11,amf_frc=profile={profile}:mv-search={search}:future-frame=yes:fallback=no,lavfi=[setpts=PTS-0.08333333333333333/TB]");
   await player.PlayAsync();await Task.Delay(200);await player.PauseAsync();await Task.Delay(200);
   var frames=new List<(double Time,double Center,int Width)>();
   for(int i=0;i<14;i++)
   {
    await player.FrameStepAsync();await Task.Delay(100);var frame=player.CaptureFrame(640);
    var count=0;long sum=0;var min=640;var max=0;
    for(int y=120;y<240;y++)for(int x=0;x<640;x++)if(frame.Bgra[(y*640+x)*4]>190){count++;sum+=x;min=Math.Min(min,x);max=Math.Max(max,x);}
    if(count<6000)throw new Exception("Pattern lost");frames.Add((N(player,"time-pos"),(double)sum/count,max-min+1));
   }
   var measured=frames.Skip(2).ToArray();var moves=measured.Zip(measured.Skip(1),(a,b)=>b.Center-a.Center).ToArray();
   var error=measured.Max(x=>Math.Abs(x.Center-(84.5+x.Time*144))/144);
   var result=new{width,height,profile,search,frames=measured.Select(x=>new{x.Time,x.Center,x.Width}),minimumMovement=moves.Min(),maximumMovement=moves.Max(),timestampErrorSeconds=error,passed=moves.All(x=>x>2&&x<4)&&error<.006&&measured.All(x=>x.Width>=88&&x.Width<=91)};
   results.Add(result);Console.WriteLine(JsonSerializer.Serialize(new{width,profile,search,result.passed,result.minimumMovement,result.maximumMovement,error}));
  }
 }
 finally{File.Delete(fixture);}
}
await File.WriteAllTextAsync(args[0],JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
