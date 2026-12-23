using System.Numerics;
namespace Luma.App;
// Unit-mass spring response: x'' + 2*zeta*omega*x' + omega^2*(x-target)=0.
// Leading/trailing edges have separate damping; both optics and Composition
// sample this same trajectory. These are calibrated Windows parameters.
internal static class NavigationLensMotion
{
    public const double GlyphSelectionMilliseconds=150,MoveMilliseconds=450,SettleMilliseconds=300,PulseMilliseconds=300;
    public const double OpticalReturnMilliseconds=180;
    private const double FrontMilliseconds=140;
    public static readonly Vector2 HeldScale=new(.90f,1.25f);
    internal readonly record struct Frame(Vector2 Position,Vector2 Scale,Vector2 ScaleVelocity=default);
    internal readonly record struct OpticalFrame(float Refraction,float RestOpacity);
    private static double Smooth(double value){value=Math.Clamp(value,0,1);return value*value*value*(value*(value*6-15)+10);}
    public static OpticalFrame SampleOptics(double elapsed,double movementMilliseconds,bool returning=true,float initialRefraction=1,float initialRestOpacity=0)
    {
        // Refraction is already relaxing while the trailing edge decelerates.
        // Blur starts at arrival; neither curve changes velocity at that boundary.
        var launch=Smooth(elapsed/24);
        var relaxation=returning?Smooth((elapsed-(movementMilliseconds-70))/(70+OpticalReturnMilliseconds)):0;
        var blur=returning?Smooth((elapsed-movementMilliseconds)/OpticalReturnMilliseconds):0;
        var refraction=(initialRefraction+(1-initialRefraction)*launch)*(1-relaxation);
        var rest=initialRestOpacity*(1-launch);
        return new((float)refraction,(float)(rest+(1-rest)*blur));
    }
    private readonly record struct Response(double Value,double Velocity);
    private static Response Spring(double time,double initial,double target,double velocity,double frequency,double damping)
    {
        var displacement=initial-target;
        if(damping>=1)
        {
            var b=velocity+frequency*displacement;var decay=Math.Exp(-frequency*time);
            return new(target+(displacement+b*time)*decay,(b-frequency*(displacement+b*time))*decay);
        }
        var attenuation=damping*frequency;var oscillation=frequency*Math.Sqrt(1-damping*damping);
        var b2=(velocity+attenuation*displacement)/oscillation;
        var cosine=Math.Cos(oscillation*time);var sine=Math.Sin(oscillation*time);var envelope=Math.Exp(-attenuation*time);
        return new(target+envelope*(displacement*cosine+b2*sine),envelope*((b2*oscillation-attenuation*displacement)*cosine-(displacement*oscillation+attenuation*b2)*sine));
    }
    private static double FrontProgress(double milliseconds)
    {
        if(milliseconds>=FrontMilliseconds)return 1;
        var seconds=milliseconds/1000;var duration=FrontMilliseconds/1000;var u=seconds/duration;
        var response=Spring(seconds,0,1,5,28,1);var end=Spring(duration,0,1,5,28,1);
        // A terminal velocity constraint makes contact gentle, without adding
        // an initial pause or a second acceleration at every animation stop.
        return response.Value/end.Value-end.Velocity*duration/end.Value*u*u*u*(u-1);
    }
    public static Frame Sample(double elapsed,Vector2 start,Vector2 target,int direction,float width,Vector2 initialScale)
    {
        if(elapsed>=MoveMilliseconds)return new(target,Vector2.One);
        elapsed=Math.Max(0,elapsed);var front=FrontProgress(elapsed);
        var tail=Spring(elapsed/1000,0,1,1.8,11.2,.55).Value;
        var startRight=start.X+width*initialScale.X;
        double leading,trailing,extension;
        if(direction>=0)
        {
            leading=startRight+(target.X+width-startRight)*front;
            trailing=start.X+(target.X-start.X)*tail;
            extension=leading-trailing-width;
        }
        else
        {
            leading=start.X+(target.X-start.X)*front;
            trailing=startRight+(target.X+width-startRight)*tail;
            extension=trailing-leading-width;
        }
        // Finite elastic extension prevents a long jump becoming an enormous
        // bubble. The rear still compresses and rebounds after the front stops.
        var limit=extension>=0?72d:18d;
        var initialExtension=width*(initialScale.X-1);
        extension=limit*Math.Tanh(extension/limit)+(initialExtension-limit*Math.Tanh(initialExtension/limit))*(1-front);
        var landing=Smooth((elapsed-360)/90);extension*=1-landing;
        var left=(float)(direction>=0?leading-width-extension:leading);
        // Stretch thins the lens; landing compression makes it taller. Keep
        // the sampled shape continuous when a press/drag/rebound is interrupted.
        var vertical=Math.Pow(1+extension/width,-.6)+(initialScale.Y-Math.Pow(initialScale.X,-.6))*(1-front);
        return new(new(left,target.Y),new((float)(1+extension/width),(float)vertical));
    }
    public static Frame SamplePress(double elapsed,Vector2 target,float width,Vector2 initialScale,Vector2 initialVelocity,bool expanding)
    {
        var final=expanding?HeldScale:Vector2.One;
        if(elapsed>=PulseMilliseconds)return new(new(target.X-width*(final.X-1)/2,target.Y),final);
        var seconds=Math.Max(0,elapsed)/1000;
        var horizontal=Spring(seconds,initialScale.X,final.X,initialVelocity.X,expanding?32:29,.76);
        var vertical=Spring(seconds,initialScale.Y,final.Y,initialVelocity.Y,expanding?32:29,.76);
        var scale=new Vector2((float)horizontal.Value,(float)vertical.Value);
        return new(new(target.X-width*(scale.X-1)/2,target.Y),scale,new((float)horizontal.Velocity,(float)vertical.Velocity));
    }
    public static Frame SampleDrag(float pointerCenter,float previousCenter,float width,float top,float minimumCenter,float maximumCenter)
    {
        var center=Math.Clamp(pointerCenter,minimumCenter,maximumCenter);
        var delta=center-previousCenter;
        var trail=Math.Min(Math.Abs(delta)*.65f,width*.48f);
        // Velocity adds a trailing extension; it never replaces the held
        // baseline. Stopping the mouse still leaves the full pressed lens.
        var left=center-width*HeldScale.X/2-(delta>=0?trail:0);
        var horizontal=HeldScale.X+trail/width;
        return new(new(left,top),new(horizontal,HeldScale.Y*MathF.Pow(HeldScale.X/horizontal,.6f)));
    }
}
