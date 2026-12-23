namespace Luma.App;

// All values are Windows' current display description, including the user's
// calibration profile. Unknown values stay unknown; a guessed panel peak must
// never be reported as a measurement. scRGB remains device independent: DWM
// applies the monitor's gamut/white-point transform, not the UI renderer.
internal sealed record HdrDisplayProfile(
    string Device, bool Available, string ColorKind, bool HdrSupported,
    double? PeakNits, double? FullFrameNits, double? BlackNits,
    double? SystemWhiteNits, HdrChromaticity? Red, HdrChromaticity? Green,
    HdrChromaticity? Blue, HdrChromaticity? WhitePoint)
{
    internal static HdrDisplayProfile Unknown(string device = "") =>
        new(device, false, "Unknown", false, null, null, null, null, null, null, null, null);
    public bool HdrEnabled => Available && ColorKind == "HighDynamicRange";
    // HDR graphics use independent application paper white. 203 nits is a
    // rendering policy, not a measured panel capability. Actual display limits
    // still constrain the UI; SDR output retains Windows' reference white.
    public double ReferenceWhiteNits => HdrEnabled
        ? Math.Min(203, Math.Min(Positive(PeakNits) ?? 203, Positive(FullFrameNits) ?? 203))
        : Positive(SystemWhiteNits) ?? 80;
    public bool UsesReferenceWhiteFallback => !HdrEnabled && Positive(SystemWhiteNits) == null;
    public bool SameVideoOutput(HdrDisplayProfile other) =>
        (this with { SystemWhiteNits = other.SystemWhiteNits }) == other;
    public float ReferenceWhiteScale => (float)(ReferenceWhiteNits / 80);
    public double UiPeakNits => HdrEnabled ? Math.Max(ReferenceWhiteNits, Positive(PeakNits) ?? ReferenceWhiteNits) : ReferenceWhiteNits;
    internal static double? Positive(double? value) => value is {} v && double.IsFinite(v) && v > 0 && v <= 10000 ? v : null;
    internal static double? Black(double value) => double.IsFinite(value) && value >= 0 && value <= 10000 ? value : null;
}

internal sealed record HdrChromaticity(double X, double Y)
{
    internal static HdrChromaticity? From(double x, double y) =>
        double.IsFinite(x) && double.IsFinite(y) && x >= 0 && y > 0 && x <= 1 && y <= 1 && x + y <= 1.001 ? new(x, y) : null;
}
