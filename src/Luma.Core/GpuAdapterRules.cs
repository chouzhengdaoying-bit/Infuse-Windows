namespace Luma.Core;

public static class GpuAdapterRules
{
    public static bool IsPhysical(GpuAdapter adapter)=>
        !adapter.Name.Contains("Virtual",StringComparison.OrdinalIgnoreCase)&&
        !adapter.Name.Contains("Indirect Display",StringComparison.OrdinalIgnoreCase)&&
        !adapter.DeviceId.StartsWith("ROOT\\DISPLAY",StringComparison.OrdinalIgnoreCase);

    public static int? NvidiaVersionNumber(string driver)
    {
        var parts=driver.Split('.');
        if(parts.Length==4&&int.TryParse(parts[2],out var family)&&int.TryParse(parts[3],out var build))return family%10*10000+build;
        if(parts.Length==2&&int.TryParse(parts[0],out var major)&&int.TryParse(parts[1],out var minor))return major*100+minor;
        return null;
    }
    public static string NvidiaVersion(string driver)=>NvidiaVersionNumber(driver) is {} number?$"{number/100}.{number%100:00}":driver;
}
