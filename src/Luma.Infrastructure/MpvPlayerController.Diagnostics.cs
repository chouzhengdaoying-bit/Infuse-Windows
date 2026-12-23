using System.Globalization;

namespace Luma.Infrastructure;

public sealed partial class MpvPlayerController
{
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
