using System.Numerics;

namespace Luma.App;

internal static class GlassLensProfile
{
    // Calibrated from the held Infuse references. No legacy 30% attenuation:
    // shoulder depth and spectral separation are independent optical controls.
    public static float Displacement(double strength,bool moving)=>(float)(moving?24:12+6*Math.Sqrt(Math.Clamp(strength,0,1)));
    public static float Dispersion(bool moving)=>moving?4.6f:1.4f;
    public static byte[] NormalMap(int width,int height,int radius)
    {
        var pixels=new byte[checked(width*height*4)];
        radius=Math.Clamp(radius,0,Math.Min(width,height)/2);
        var shoulder=Math.Clamp(radius*.48f,Math.Min(3,Math.Min(width,height)*.26f),Math.Min(width,height)*.26f);
        for(var y=0;y<height;y++)for(var x=0;x<width;x++)
        {
            var p=new Vector2(x+.5f-width/2f,y+.5f-height/2f);
            var q=Vector2.Abs(p)-new Vector2(width/2f-radius,height/2f-radius);
            var outside=Vector2.Max(q,Vector2.Zero);
            var distance=outside.Length()+Math.Min(Math.Max(q.X,q.Y),0)-radius;
            var normal=outside.LengthSquared()>.001f
                ?Vector2.Normalize(outside)*new Vector2(Math.Sign(p.X),Math.Sign(p.Y))
                :q.X>q.Y?new Vector2(Math.Sign(p.X),0):new Vector2(0,Math.Sign(p.Y));
            // Zero derivative at both ends avoids a bright etched-looking rim.
            var depth=Math.Clamp(-distance/shoulder,0,1);
            var bend=1-depth*depth*(3-2*depth);
            var i=(y*width+x)*4;pixels[i]=128;pixels[i+3]=255;
            pixels[i+2]=(byte)Math.Clamp(Math.Round(127.5-normal.X*bend*116),0,255);
            pixels[i+1]=(byte)Math.Clamp(Math.Round(127.5-normal.Y*bend*116),0,255);
        }
        return pixels;
    }
    public static byte[] NormalMap16(int width,int height,int radius,float edgeWidth=0)
    {
        var pixels=new byte[checked(width*height*8)];
        radius=Math.Clamp(radius,0,Math.Min(width,height)/2);
        var shoulder=edgeWidth>0?Math.Min(edgeWidth,Math.Min(width,height)/2f):Math.Clamp(radius*.48f,Math.Min(3,Math.Min(width,height)*.26f),Math.Min(width,height)*.26f);
        void Write(int offset,float value)=>System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(offset,2),BitConverter.HalfToUInt16Bits((Half)value));
        for(var y=0;y<height;y++)for(var x=0;x<width;x++)
        {
            var p=new Vector2(x+.5f-width/2f,y+.5f-height/2f);
            var q=Vector2.Abs(p)-new Vector2(width/2f-radius,height/2f-radius);
            var outside=Vector2.Max(q,Vector2.Zero);
            var distance=outside.Length()+Math.Min(Math.Max(q.X,q.Y),0)-radius;
            var normal=outside.LengthSquared()>.001f?Vector2.Normalize(outside)*new Vector2(Math.Sign(p.X),Math.Sign(p.Y)):
                q.X>q.Y?new Vector2(Math.Sign(p.X),0):new Vector2(0,Math.Sign(p.Y));
            var depth=Math.Clamp(-distance/shoulder,0,1);var bend=1-depth*depth*(3-2*depth);
            var offset=(y*width+x)*8;
            // Exactly neutral 0.5 in the centre. Half-float shoulders avoid
            // visible 8-bit displacement steps as the lens relaxes and moves.
            Write(offset,.5f-normal.X*bend*(116f/255));Write(offset+2,.5f-normal.Y*bend*(116f/255));
            Write(offset+4,.5f);Write(offset+6,1);
        }
        return pixels;
    }
}
