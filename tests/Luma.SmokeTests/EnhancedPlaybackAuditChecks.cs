using Luma.App;
using System.Text.Json;

internal static class EnhancedPlaybackAuditChecks
{
    internal static void Run(Action<bool,string> check)
    {
        static string Metadata(int generated,int late=0,int budget=0,int factor=3)=>JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["quality"]="high",["multiplier"]=factor.ToString(),["delivery-multiplier"]=factor.ToString(),
            ["active"]="yes",["generated"]=generated.ToString(),["late-skipped"]=late.ToString(),["budget-skipped"]=budget.ToString()
        });
        static EnhancedPlaybackAudit.Result RunCase(string drops,string metadata,double position=110,bool abnormal=false)
        {
            var audit=new EnhancedPlaybackAudit();
            audit.Observe(5,10,24,"11",Metadata(60),false);
            audit.Observe(105,position,24,drops,metadata,abnormal);
            return audit.Evaluate();
        }
        check(RunCase("12",Metadata(4860)) is {Passed:true,VoDrops:1,Generated:4800,TargetFps:72},"soak counts in-window output and excludes startup");
        check(!RunCase("3100",Metadata(4860)).Passed,"normal audio cannot mask heavy renderer drops");
        check(!RunCase("12",Metadata(4780,80)).Passed&&!RunCase("11",Metadata(4780,0,80)).Passed,"soak rejects lost synthesis");
        check(!RunCase("11",Metadata(2400)).Passed&&!RunCase("11",Metadata(4860,factor:2)).Passed,"soak rejects incomplete generation and a fallback multiplier");
        check(!RunCase("11",Metadata(4860),70).Passed&&!RunCase("11",Metadata(4860),abnormal:true).Passed,"soak rejects slow or abnormal playback clocks");
        check(!RunCase("0",Metadata(4860)).Passed,"soak rejects a reset instead of counting negative frame loss");
    }
}
