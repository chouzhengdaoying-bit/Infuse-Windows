using Luma.App;
using Luma.Infrastructure;

internal static class HdrDisplayChecks
{
    internal static void Run(Action<bool, string> check)
    {
        check(MpvDisplayLuminance.TargetPeak(999.9999389648438)=="1000" &&
            MpvDisplayLuminance.TargetPeak(270.5)=="271" && MpvDisplayLuminance.TargetPeak(10000)=="10000",
            "Fractional Windows luminance is rounded to the integer format accepted by mpv target-peak");
        check(MpvDisplayLuminance.TargetPeak(null)=="auto" && MpvDisplayLuminance.TargetPeak(double.NaN)=="auto" &&
            MpvDisplayLuminance.TargetPeak(double.PositiveInfinity)=="auto" && MpvDisplayLuminance.TargetPeak(9.9)=="auto" &&
            MpvDisplayLuminance.TargetPeak(10000.1)=="auto",
            "Unknown or out-of-range display peaks use automatic mapping");
        var hdr = new HdrDisplayProfile("external", true, "HighDynamicRange", true,
            1000, 400, .001, 203, new(.68, .32), new(.265, .69), new(.15, .06), new(.3127, .329));
        check(hdr.HdrEnabled && Math.Abs(hdr.ReferenceWhiteScale - 2.5375) < .0001,
            "HDR UI uses independent 203 nit paper white in linear scRGB");
        check(new double?[]{80,160,400,null}.All(white=>(hdr with {SystemWhiteNits=white}).ReferenceWhiteNits==203),
            "Windows SDR brightness cannot rescale HDR UI");
        check((hdr with {FullFrameNits=150}).ReferenceWhiteNits==150 && (hdr with {PeakNits=120}).ReferenceWhiteNits==120,
            "HDR UI paper white respects actual display luminance limits");
        check(hdr.SameVideoOutput(hdr with {SystemWhiteNits=400}) && !hdr.SameVideoOutput(hdr with {PeakNits=800}) &&
            !hdr.SameVideoOutput(hdr with {ColorKind="StandardDynamicRange"}) && !hdr.SameVideoOutput(hdr with {Device="other"}),
            "SDR brightness leaves video alone while display and HDR changes reconfigure it");
        check(hdr.UiPeakNits == 1000 && !hdr.UsesReferenceWhiteFallback,
            "HDR display peak remains separate from reference white");
        var sdr = hdr with { ColorKind = "StandardDynamicRange", HdrSupported = false, SystemWhiteNits = 120 };
        check(!sdr.HdrEnabled && sdr.UiPeakNits == 120 && sdr.ReferenceWhiteScale == 1.5f,
            "Moving to an SDR display removes HDR headroom and updates its white");
        check(HdrDisplayProfile.Unknown().ReferenceWhiteNits == 80 && HdrDisplayProfile.Unknown().PeakNits == null,
            "Missing system information uses scRGB reference white without inventing a panel peak");
        check(HdrDisplayProfile.Positive(double.NaN) == null && HdrDisplayProfile.Positive(double.PositiveInfinity) == null &&
            HdrDisplayProfile.Positive(0) == null && HdrDisplayProfile.Positive(-80) == null && HdrDisplayProfile.Positive(10001) == null,
            "Invalid driver luminance values cannot poison HDR rendering");
        check(HdrDisplayProfile.Black(0) == 0 && HdrDisplayProfile.Black(-1) == null && HdrChromaticity.From(0, 0) == null &&
            HdrChromaticity.From(double.NaN, .3) == null && HdrChromaticity.From(.3127, .329) != null,
            "OLED black is valid and absent or invalid gamut coordinates stay unknown");
        check(hdr != (hdr with { PeakNits = 800 }) && hdr != (hdr with { SystemWhiteNits = 160 }) &&
            hdr != (hdr with { WhitePoint = new(.33, .34) }),
            "Calibration and SDR brightness changes invalidate cached display parameters");
    }
}
