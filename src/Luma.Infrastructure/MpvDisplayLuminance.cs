using System.Globalization;

namespace Luma.Infrastructure;

public static class MpvDisplayLuminance
{
    // mpv declares target-peak as an integer choice, although Windows reports
    // luminance as a floating point value. Preserve the original measurement
    // elsewhere and round only at this API boundary, for both initial options
    // and updates after a display or calibration change.
    public static string TargetPeak(double? nits) => nits is >= 10 and <= 10000 && double.IsFinite(nits.Value)
        ? Math.Round(nits.Value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)
        : "auto";
}
