using System.Globalization;
using System.Runtime.InteropServices;

namespace Luma.Infrastructure;

public sealed partial class MpvPlayerController
{
    // One player-core command keeps the clocks in the same sampling interval.
    // Separate synchronous reads may straddle multiple frames on a busy GPU.
    public (double Position, double Audio, double AVSync, bool Paused, long Drops, double Speed) ReadPresentationClock()
    {
        const string fields = "${=time-pos}|${=audio-pts}|${=avsync}|${=pause}|${=frame-drop-count}|${=speed}";
        lock (gate)
        {
            if (handle == 0) throw new InvalidOperationException("Playback is closed.");
            MpvNode result = default;
            nint argv = 0, command = 0, format = 0;
            try
            {
                argv = Marshal.AllocHGlobal(IntPtr.Size * 3);
                command = Marshal.StringToCoTaskMemUTF8("expand-text");
                format = Marshal.StringToCoTaskMemUTF8(fields);
                Marshal.WriteIntPtr(argv, 0, command);
                Marshal.WriteIntPtr(argv, IntPtr.Size, format);
                Marshal.WriteIntPtr(argv, IntPtr.Size * 2, 0);
                Check(mpv_command_ret(handle, argv, out result), "Playback clock");
                if (result.Format != 1 || result.Data == 0) throw new InvalidDataException("Playback clock unavailable.");
                var parts = Marshal.PtrToStringUTF8(result.Data)!.Split('|');
                if (parts.Length != 6 || parts[3] is not ("yes" or "no"))
                    throw new InvalidDataException("Incomplete playback clock.");
                double NumberAt(int i) => double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                    double.IsFinite(value) ? value : -1;
                return (NumberAt(0), NumberAt(1), NumberAt(2), parts[3] == "yes",
                    long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : -1, NumberAt(5));
            }
            finally
            {
                if (result.Format != 0) mpv_free_node_contents(ref result);
                Marshal.FreeHGlobal(argv);
                Marshal.FreeCoTaskMem(command);
                Marshal.FreeCoTaskMem(format);
            }
        }
    }

    private static bool MatroskaSource(string prefix)=>prefix=="mkv"||prefix.EndsWith("/mkv",StringComparison.Ordinal);
    private static bool MatroskaReadFailure(string? text)=>text!=null&&
        (text.StartsWith("Corrupt file detected. Trying to resync starting from position ",StringComparison.Ordinal)||
         text.StartsWith("Invalid EBML length at position ",StringComparison.Ordinal));

    private void RecordPlaybackError(string prefix,string text)
    {
        // ebml_resync_cluster() logs successful resynchronization at error level.
        // Treat that exact, source-qualified result as recovery, never as a new
        // failure. Keep the original anomaly in LastError for diagnostics.
        const string found="Cluster found at ";
        if(MatroskaSource(prefix)&&text.StartsWith(found,StringComparison.Ordinal)&&text.EndsWith('.')&&
           long.TryParse(text.AsSpan(found.Length,text.Length-found.Length-1),NumberStyles.None,CultureInfo.InvariantCulture,out var offset)&&offset>=0)
        {
            containerRecovery="片源读取异常，已重新同步并恢复播放";
            if(errorPrefix==prefix&&MatroskaReadFailure(error))containerErrorRecovered=true;
            return;
        }
        if(string.IsNullOrWhiteSpace(text))return;
        error=text;errorPrefix=prefix;containerErrorRecovered=false;
        if(IsRecoverableAudioError(prefix,text))
        {
            audioErrorPending=true;audioErrorPts=double.NaN;
            mpv_observe_property(handle,10,"audio-pts",5);
        }
    }
}
