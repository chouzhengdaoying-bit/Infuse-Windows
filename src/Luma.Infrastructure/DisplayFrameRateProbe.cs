using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Luma.Infrastructure;

public static partial class DisplayFrameRateProbe
{
    public static async Task<double?> MeasureAsync(string executable,int processId,double expectedMaximum,CancellationToken ct)
    {
        if(!File.Exists(executable))return null;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(7));
        var session="Winfuse-Fps-"+Guid.NewGuid().ToString("N");
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var argument in new[]{"--process_id",processId.ToString(CultureInfo.InvariantCulture),"--output_stdout","--no_console_stats","--v1_metrics","--exclude_dropped","--no_track_gpu","--no_track_input","--timed","2","--terminate_after_timed","--terminate_on_proc_exit","--session_name",session,"--set_circular_buffer_size","1024"})info.ArgumentList.Add(argument);
        using var process=new Process{StartInfo=info};
        try
        {
            process.Start();var errors=process.StandardError.ReadToEndAsync(deadline.Token);var lines=new List<string>();
            while(await process.StandardOutput.ReadLineAsync(deadline.Token) is {} line)
                if(lines.Count<6000&&line.Length<8192)lines.Add(line);
            await process.WaitForExitAsync(deadline.Token);await errors;
            return process.ExitCode==0?Parse(lines,processId,expectedMaximum):null;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return null;}
        catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException){return null;}
        finally{await StopCollectorAsync(executable,session,process);}
    }
    public static double? Parse(IEnumerable<string> lines,int processId,double expectedMaximum=0)
    {
        var columns=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);var chains=new Dictionary<string,List<(double Time,double Interval,bool Independent)>>();
        foreach(var line in lines)
        {
            var values=Csv(line);
            if(values.Contains("SwapChainAddress",StringComparer.OrdinalIgnoreCase)&&values.Contains("MsBetweenDisplayChange",StringComparer.OrdinalIgnoreCase))
            {columns=values.Select((name,index)=>(name,index)).ToDictionary(x=>x.name,x=>x.index,StringComparer.OrdinalIgnoreCase);continue;}
            if(columns.Count==0)continue;
            string Field(string key)=>columns.TryGetValue(key,out var index)&&index<values.Length?values[index]:"";
            if(!int.TryParse(Field("ProcessID"),out var pid)||pid!=processId)continue;
            if(!double.TryParse(Field("MsBetweenDisplayChange"),NumberStyles.Float,CultureInfo.InvariantCulture,out var interval)||!double.IsFinite(interval)||interval<=0||interval>1000)continue;
            if(!double.TryParse(Field(columns.ContainsKey("TimeInMs")?"TimeInMs":"TimeInSeconds"),NumberStyles.Float,CultureInfo.InvariantCulture,out var time)||!double.IsFinite(time))continue;
            if(!columns.ContainsKey("TimeInMs"))time*=1000;
            var key=Field("SwapChainAddress");if(key.Length==0)continue;
            if(!chains.TryGetValue(key,out var chain))chains[key]=chain=[];
            chain.Add((time,interval,Field("PresentMode").Contains("Independent Flip",StringComparison.Ordinal)));
        }
        var candidates=chains.Values.Where(x=>x.Count>=15&&x[^1].Time-x[0].Time>=1000).Select(x=>new{Count=x.Count,Fps=1000/x.Skip(3).Average(y=>y.Interval),Independent=x.Count(y=>y.Independent)>x.Count/2})
            .Where(x=>double.IsFinite(x.Fps)&&x.Fps>=1&&x.Fps<=1000&&(expectedMaximum<=0||x.Fps<=expectedMaximum*1.15)).ToArray();
        if(candidates.Any(x=>x.Independent))candidates=candidates.Where(x=>x.Independent).ToArray();
        var ordered=candidates.OrderByDescending(x=>x.Count).ToArray();if(ordered.Length==0)return null;
        // A busy UI swap chain must not silently become a video frame-rate result.
        if(ordered.Length>1&&ordered[1].Count>ordered[0].Count*.8&&Math.Abs(ordered[1].Fps-ordered[0].Fps)>2)return null;
        return ordered[0].Fps;
    }
    private static string[] Csv(string line)
    {
        var fields=new List<string>();var field=new StringBuilder();var quoted=false;
        for(var i=0;i<line.Length;i++)
        {
            var c=line[i];
            if(c=='"'){if(quoted&&i+1<line.Length&&line[i+1]=='"'){field.Append('"');i++;}else quoted=!quoted;}
            else if(c==','&&!quoted){fields.Add(field.ToString());field.Clear();}else field.Append(c);
        }
        fields.Add(field.ToString());return fields.ToArray();
    }
}
