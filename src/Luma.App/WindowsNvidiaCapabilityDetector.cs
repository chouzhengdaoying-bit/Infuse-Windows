using System.Management;
using Luma.Core;
namespace Luma.App;
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class WindowsNvidiaCapabilityDetector : INvidiaCapabilityDetector
{
    public Task<NvidiaCapabilities> DetectAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var adapters = new List<GpuAdapter>(); string? failure = null;
        try {
            using var query = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, DriverVersion FROM Win32_VideoController");
            using var results = query.Get();
            foreach (ManagementObject row in results) { using (row) { ct.ThrowIfCancellationRequested(); var id = row["PNPDeviceID"]?.ToString() ?? ""; var adapter=new GpuAdapter(row["Name"]?.ToString() ?? "Unknown", id, row["DriverVersion"]?.ToString() ?? "Unknown", id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase));if(GpuAdapterRules.IsPhysical(adapter))adapters.Add(adapter); } }
        } catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { failure = ex.Message; }
        var nvidia = adapters.Any(x => x.IsNvidia);
        var state = failure != null || adapters.Count == 0 ? FeatureAvailability.Unknown : nvidia ? FeatureAvailability.RequiresIntegration : FeatureAvailability.Unavailable;
        var reason = failure != null ? "适配器查询失败：" + failure : nvidia ? "检测到 NVIDIA GPU；尚未验证设备、驱动和原生管线兼容性。" : "未检测到 NVIDIA 适配器。";
        return new NvidiaCapabilities(adapters, new[] { "NVDEC", "RTX Video Super Resolution", "NVIDIA TrueHDR", "NVIDIA VFG" }.Select(name => new FeatureCapability(name, state, name == "NVIDIA VFG" ? reason + " VFX Video Frame Generation，需要 Ada 或 Blackwell 显卡。" : reason)).ToArray());
    }, ct);
}
