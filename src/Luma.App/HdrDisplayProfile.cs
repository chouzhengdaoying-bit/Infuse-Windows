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
    // 80 nits is the scRGB convention and is used only when Windows supplies
    // no valid SDR white value. It is not a display capability estimate.
    public double ReferenceWhiteNits => Positive(SystemWhiteNits) ?? 80;
    public bool UsesReferenceWhiteFallback => Positive(SystemWhiteNits) == null;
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
