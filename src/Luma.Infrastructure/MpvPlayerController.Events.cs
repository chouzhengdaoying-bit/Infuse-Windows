using System.Runtime.InteropServices;
using Luma.Core;
namespace Luma.Infrastructure;

public sealed record PlaybackDiagnosticsSnapshot(long FrameDrops=0,int SourceWidth=0,int SourceHeight=0,double SourceFps=0,int OutputWidth=0,int OutputHeight=0);

public sealed partial class MpvPlayerController
{
    private static readonly PlaybackDiagnosticsSnapshot emptyDiagnostics=new();
    private PlaybackDiagnosticsSnapshot observedDiagnostics=emptyDiagnostics;
    public PlaybackDiagnosticsSnapshot ObservedDiagnostics=>Snapshot.State==PlaybackState.Closed?emptyDiagnostics:Volatile.Read(ref observedDiagnostics);
    private double observedPosition,observedDuration,observedVolume,observedSpeed,observedFilterFps;
    private bool observedPaused=true,observedEof,observedSeeking;
    private string observedBackend="D3D11 · 软件解码";
    private WakeupCallback? eventWakeup;

    private SemaphoreSlim ObservePlayback(PlaybackOptions options)
    {
        ResetObservedDiagnostics();playbackClock.Reset();
        observedPosition=options.StartSeconds;observedDuration=observedFilterFps=0;
        observedVolume=options.Volume*100;observedSpeed=options.Speed;observedPaused=true;observedEof=observedSeeking=false;
        observedBackend="D3D11"+" · 软件解码";
        var signal=new SemaphoreSlim(0,1);
        // The native callback only wakes the event reader. It never reads properties or takes the player lock.
        eventWakeup=_=>{if(signal.CurrentCount==0)try{signal.Release();}catch(SemaphoreFullException){}};
        mpv_set_wakeup_callback(handle,eventWakeup,0);
        foreach(var (id,name,format) in new (ulong,string,int)[]{(1,"time-pos",5),(2,"duration",5),(3,"volume",5),(4,"speed",5),(5,"pause",3),(6,"eof-reached",3),(7,"hwdec-current",1),(8,"seeking",3),(9,"estimated-vf-fps",5),
            (11,"frame-drop-count",4),(12,"video-dec-params/w",4),(13,"video-dec-params/h",4),(14,"video-out-params/w",4),(15,"video-out-params/h",4),(16,"container-fps",5)})
            Check(mpv_observe_property(handle,id,name,format),name);
        return signal;
    }

    private void ReadObservedProperty(MpvEvent e)
    {
        if(e.Data==0||e.Error<0){ClearObservedDiagnostic(e.Reply);return;}
        var property=Marshal.PtrToStructure<EventProperty>(e.Data);
        if(e.Reply is >=11 and <=16){ReadObservedDiagnostic(e.Reply,property);return;}
        if(property.Format==5&&property.Data!=0)
        {
            var number=Marshal.PtrToStructure<double>(property.Data);if(!double.IsFinite(number))return;
            switch(e.Reply){case 1:observedPosition=Math.Max(0,number);break;case 2:observedDuration=Math.Max(0,number);break;case 3:observedVolume=number;break;case 4:observedSpeed=number;break;case 9:observedFilterFps=number;break;}
            if(e.Reply==10&&audioErrorPending)
            {
                // A loaded device name alone does not prove recovery. Keep the
                // error active until an unpaused output has advanced its audio
                // clock, excluding seeks that merely jump the timestamp.
                if(observedSeeking||observedPaused||string.IsNullOrEmpty(Read("current-ao")))audioErrorPts=double.NaN;
                else if(double.IsNaN(audioErrorPts)||number<audioErrorPts)audioErrorPts=number;
                else if(number-audioErrorPts>.25)
                {audioErrorPending=false;mpv_unobserve_property(handle,10);}
            }
        }
        else if(property.Format==3&&property.Data!=0)
        {
            var flag=Marshal.ReadInt32(property.Data)!=0;
            switch(e.Reply){case 5:observedPaused=flag;break;case 6:observedEof=flag;break;case 8:observedSeeking=flag;break;}
        }
        else if(e.Reply==7&&property.Format==1&&property.Data!=0)
        {
            var decoder=Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(property.Data));
            observedBackend="D3D11"+" · "+(decoder is {Length:>0}&&decoder!="no"?decoder:"软件解码");
        }
    }

    private void ResetObservedDiagnostics()=>Volatile.Write(ref observedDiagnostics,emptyDiagnostics);

    // Property data is valid only until the next native event read. Copy it on
    // the poll thread and publish an immutable snapshot for the UI.
    private void ReadObservedDiagnostic(ulong id,EventProperty property)
    {
        long integer=property.Format==4&&property.Data!=0?Marshal.ReadInt64(property.Data):0;
        int dimension=integer is >0 and <=int.MaxValue?(int)integer:0;
        double fps=property.Format==5&&property.Data!=0?Marshal.PtrToStructure<double>(property.Data):0;
        if(!double.IsFinite(fps)||fps<=0)fps=0;
        var snapshot=Volatile.Read(ref observedDiagnostics);
        snapshot=id switch
        {
            11=>snapshot with{FrameDrops=Math.Max(0,integer)},
            12=>snapshot with{SourceWidth=dimension},
            13=>snapshot with{SourceHeight=dimension},
            14=>snapshot with{OutputWidth=dimension},
            15=>snapshot with{OutputHeight=dimension},
            16=>snapshot with{SourceFps=fps},
            _=>snapshot
        };
        Volatile.Write(ref observedDiagnostics,snapshot);
    }

    private void ClearObservedDiagnostic(ulong id)
    {
        if(id is >=11 and <=16)ReadObservedDiagnostic(id,default);
    }

    [StructLayout(LayoutKind.Sequential)]private struct EventProperty{public nint Name;public int Format;public nint Data;}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void WakeupCallback(nint data);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern int mpv_observe_property(nint h,ulong id,[MarshalAs(UnmanagedType.LPUTF8Str)]string name,int format);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern int mpv_unobserve_property(nint h,ulong id);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern void mpv_set_wakeup_callback(nint h,WakeupCallback? callback,nint data);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl,EntryPoint="mpv_get_property")]private static extern int mpv_get_property_double(nint h,[MarshalAs(UnmanagedType.LPUTF8Str)]string name,int format,out double value);
}
