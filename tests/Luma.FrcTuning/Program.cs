using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
static double N(MpvPlayerController p,string name)=>double.TryParse(p.Read(name),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:0;
var samples=new List<object>();
var phase=Path.GetFullPath(args[1]+".phase.json");
try
{
 var configurations=args.Length>3?new[]{("high","native",true),("super","performance",true)}:new[]{("high","native",true),("super","performance",true),("high","performance",true),("super","native",true),("super","performance",false)};
 if(args.Length>5&&args[5]=="reverse")Array.Reverse(configurations);
 foreach(var settings in configurations)
 {
  var (profile,search,future)=settings;
  await File.WriteAllTextAsync(phase,JsonSerializer.Serialize(new{pid=Environment.ProcessId,profile,search,future,status="warming"}));
  using var host=new NativeVideoHost(0);host.Resize(0,0,1280,720);host.Show(false);
  await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
  await player.OpenAsync(new(){Id="tuning",Title="tuning",Path=args[0]},new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120,GpuAdapter:args.Length>2?args[2]:"AMD Radeon(TM) 890M Graphics",OutputWidth:1280,OutputHeight:720));
  await player.SetAsync("d3d11va-zero-copy","yes");
  var fps=N(player,"container-fps");
  var filter=$"format=d3d11,amf_frc=profile={profile}:mv-search={search}:future-frame={(future?"yes":"no")}:fallback=no,lavfi=[setpts=PTS-{((future?2:1)/fps).ToString("R",CultureInfo.InvariantCulture)}/TB]";
  await player.SetAsync("vf",filter);await player.PlayAsync();await Task.Delay(3000);
  var drops=N(player,"frame-drop-count");var cpu=Process.GetCurrentProcess().TotalProcessorTime;var watch=Stopwatch.StartNew();
  await File.WriteAllTextAsync(phase,JsonSerializer.Serialize(new{pid=Environment.ProcessId,profile,search,future,status="measuring"}));
  await Task.Delay(args.Length>4?int.Parse(args[4]):6500);watch.Stop();
  var delta=N(player,"frame-drop-count")-drops;
  var result=new{profile,search,future,sourceFps=fps,outputFps=N(player,"estimated-vf-fps"),drops=delta,totalDrops=N(player,"frame-drop-count"),elapsedMilliseconds=watch.Elapsed.TotalMilliseconds,cpuMilliseconds=(Process.GetCurrentProcess().TotalProcessorTime-cpu).TotalMilliseconds,privateMiB=Process.GetCurrentProcess().PrivateMemorySize64/1048576.0,decoder=player.Decoder,format=player.Read("video-out-params/hw-pixelformat"),size=player.Read("video-out-params/w")+"x"+player.Read("video-out-params/h"),error=player.LastError};
  samples.Add(result);Console.WriteLine(JsonSerializer.Serialize(result));
 }
 await File.WriteAllTextAsync(args[1],JsonSerializer.Serialize(new{pid=Environment.ProcessId,samples},new JsonSerializerOptions{WriteIndented=true}));
}
finally{await File.WriteAllTextAsync(phase,JsonSerializer.Serialize(new{pid=Environment.ProcessId,status="complete"}));}
