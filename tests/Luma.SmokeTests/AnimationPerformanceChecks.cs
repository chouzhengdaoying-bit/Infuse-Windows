using Luma.App;
using Luma.Core;

internal static class AnimationPerformanceChecks
{
    public static void Run(Action<bool,string> check,string root)
    {
        check(AnimationPerformancePolicy.Resolve(true)==AnimationPerformanceMode.HighPerformance,"plugged-in animation follows the display regardless of GPU vendor or integrated status");
        check(AnimationPerformancePolicy.Resolve(false)==AnimationPerformanceMode.Balanced&&AnimationPerformancePolicy.Resolve(null)==AnimationPerformanceMode.Balanced,"battery or unavailable power state uses 60 fps");
        var prefs=new UiPreferences();
        prefs.Choices["动画性能"]="高性能";prefs.Choices["插帧倍数"]="8×";
        var path=Path.Combine(root,"animation-mode.json");prefs.Save(path);var migrated=UiPreferences.Load(path);
        check(!migrated.Choices.ContainsKey("动画性能")&&migrated.GetChoice("插帧倍数","")=="3×","legacy manual animation choices are removed and 8x migrates to 3x");
        foreach(var multiplier in new[]{2,3,4,5,6,7,8,int.MaxValue,-1})
            check(FrameInterpolationSelection.ClampMultiplier(multiplier)==Math.Clamp(multiplier,2,3),$"runtime interpolation is limited to 2-3x: requested {multiplier}");
        foreach(var legacy in new[]{4,5,6,7,8})
        {
            prefs.Choices["插帧倍数"]=legacy+"×";prefs.Save(path);
            check(UiPreferences.Load(path).GetChoice("插帧倍数","")=="3×",$"saved legacy {legacy}x migrates to 3x before displaying settings");
        }
        foreach(var duration in new[]{180.0,210,240,260,300,380})
        {
            var balanced=AnimationPerformancePolicy.SampleTimes(duration,true,48).ToArray();
            check(balanced[0]==0&&balanced[^1]==duration&&balanced.Zip(balanced.Skip(1)).All(x=>x.Second>x.First&&x.Second-x.First<=1000.0/60+.00001)&&balanced.Length==(int)Math.Ceiling(duration*.06)+1,$"60 fps samples preserve duration and endpoints: {duration} ms");
        }
        check(AnimationPerformancePolicy.SampleTimes(180,false,48).Count()==49&&AnimationPerformancePolicy.QuantizeTime(16)==0&&Math.Abs(AnimationPerformancePolicy.QuantizeTime(17)-1000.0/60)<.00001,"display-driven curve remains interpolated; balanced optics share the 60 Hz clock");
        var curve=Enumerable.Range(0,1001).Select(i=>AnimationPerformancePolicy.SceneProgress(i/1000.0)).ToArray();
        check(curve[0]==0&&curve[^1]==1&&curve.Zip(curve.Skip(1)).All(x=>x.Second>=x.First)&&curve[500]>.9,"sampled scene easing retains the fast continuous arrival curve");
    }
}
