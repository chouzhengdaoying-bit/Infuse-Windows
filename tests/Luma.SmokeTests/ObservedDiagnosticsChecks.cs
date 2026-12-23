using System.Reflection;
using System.Runtime.InteropServices;
using Luma.Core;
using Luma.Infrastructure;

internal static class ObservedDiagnosticsChecks
{
    internal static void Run(Action<bool,string> check)
    {
        // The controller is never opened: these fixtures contain copied mpv
        // property events only, without loading the native playback library.
        var player=new MpvPlayerController();
        var type=typeof(MpvPlayerController);
        var read=type.GetMethod("ReadObservedProperty",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var reset=type.GetMethod("ResetObservedDiagnostics",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var eventType=type.GetNestedType("MpvEvent",BindingFlags.NonPublic)!;
        void State(PlaybackState state)=>type.GetProperty(nameof(player.Snapshot))!.SetValue(player,player.Snapshot with{State=state});
        void Emit(ulong id,int format,long integer=0,double number=0,bool missingProperty=false,int error=0)
        {
            nint value=0,property=0;
            try
            {
                if(format!=0)
                {
                    value=Marshal.AllocHGlobal(8);
                    Marshal.WriteInt64(value,format==5?BitConverter.DoubleToInt64Bits(number):integer);
                }
                if(!missingProperty)
                {
                    property=Marshal.AllocHGlobal(Marshal.SizeOf<Property>());
                    Marshal.StructureToPtr(new Property{Format=format,Data=value},property,false);
                }
                var e=Activator.CreateInstance(eventType)!;
                eventType.GetField("Id")!.SetValue(e,22);
                eventType.GetField("Error")!.SetValue(e,error);
                eventType.GetField("Reply")!.SetValue(e,id);
                eventType.GetField("Data")!.SetValue(e,property);
                read.Invoke(player,[e]);
            }
            finally
            {
                if(property!=0)Marshal.FreeHGlobal(property);
                if(value!=0)Marshal.FreeHGlobal(value);
            }
        }

        check(player.ObservedDiagnostics==new PlaybackDiagnosticsSnapshot(),"closed diagnostics start empty without native playback");
        State(PlaybackState.Ready);
        var before=player.ObservedDiagnostics;
        Emit(11,4,integer:3_000_000_000);
        Emit(12,4,integer:1920);Emit(13,4,integer:1080);
        Emit(14,4,integer:3840);Emit(15,4,integer:2160);Emit(16,5,number:23.976);
        check(player.ObservedDiagnostics==new PlaybackDiagnosticsSnapshot(3_000_000_000,1920,1080,23.976,3840,2160),"int64 frame drops and source/output dimensions map independently of double FPS");
        check(before==new PlaybackDiagnosticsSnapshot(),"published diagnostics remain immutable after later events");
        var populated=player.ObservedDiagnostics;
        Emit(10,5,number:99);
        check(ReferenceEquals(populated,player.ObservedDiagnostics),"audio recovery observation ID 10 never changes diagnostics");

        Emit(12,0);
        check(player.ObservedDiagnostics.SourceWidth==0&&player.ObservedDiagnostics.SourceHeight==1080,"unavailable source dimension clears the old reconfiguration value");
        Emit(14,4,integer:(long)int.MaxValue+1);
        Emit(15,4,integer:-1);Emit(11,4,integer:-1);
        check(player.ObservedDiagnostics is{OutputWidth:0,OutputHeight:0,FrameDrops:0},"overflow dimensions and negative native counters never become HUD values");
        foreach(var invalid in new[]{double.NaN,double.PositiveInfinity,-1d})
        {
            Emit(16,5,number:24);Emit(16,5,number:invalid);
            check(player.ObservedDiagnostics.SourceFps==0,"invalid FPS clears the previous observation");
        }
        Emit(13,5,number:720);Emit(16,4,integer:24);
        check(player.ObservedDiagnostics is{SourceHeight:0,SourceFps:0},"unexpected native formats clear only their diagnostic fields");
        Emit(15,4,integer:1080);Emit(15,0,missingProperty:true);
        Emit(14,4,integer:1920);Emit(14,4,integer:3840,error:-1);
        check(player.ObservedDiagnostics is{OutputWidth:0,OutputHeight:0},"missing and failed property events clear cached output dimensions");

        Emit(12,4,integer:1920);Emit(16,5,number:24);
        State(PlaybackState.Closed);
        check(player.ObservedDiagnostics==new PlaybackDiagnosticsSnapshot(),"closed sessions expose no previous playback diagnostics");
        State(PlaybackState.Ready);reset.Invoke(player,null);
        check(player.ObservedDiagnostics==new PlaybackDiagnosticsSnapshot(),"observation reset removes every prior-session diagnostic");
        check(player.SynchronousPropertyReads==0,"diagnostic event mapping and UI cache reads perform no synchronous native property reads");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Property{public nint Name;public int Format;public nint Data;}
}
