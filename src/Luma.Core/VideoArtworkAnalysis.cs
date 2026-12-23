namespace Luma.Core;

// Small SDR frame analysis, independent of a graphics device or UI dispatcher.
public static class VideoArtworkAnalysis
{
    public readonly record struct Result(int Left,int Top,int Width,int Height,double Score,double ClippedFraction);
    public static Result Analyze(byte[] bgra,int width,int height)
    {
        if(width<4||height<4||bgra.Length!=checked(width*height*4))throw new ArgumentException("Invalid artwork pixels");
        bool Black(int x,int y){var p=(y*width+x)*4;return Math.Max(bgra[p],Math.Max(bgra[p+1],bgra[p+2]))<14;}
        bool Row(int y){var black=0;for(var x=0;x<width;x++)if(Black(x,y))black++;return black>=width*.985;}
        bool Column(int x,int top,int bottom){var black=0;for(var y=top;y<bottom;y++)if(Black(x,y))black++;return black>=(bottom-top)*.985;}
        var top=0;var bottom=height;var left=0;var right=width;
        while(top<height/4&&Row(top))top++;
        while(bottom>height-height/4&&Row(bottom-1))bottom--;
        while(left<width/4&&Column(left,top,bottom))left++;
        while(right>width-width/4&&Column(right-1,top,bottom))right--;
        // An all-black or very dark shot has no reliable matte boundary.
        if(top==height/4||bottom==height-height/4||left==width/4||right==width-width/4){top=0;bottom=height;left=0;right=width;}
        double sum=0,squared=0,detail=0;var count=0;var mid=0;var clipped=0;
        // Score the area which a portrait fill actually shows, not letterbox edges.
        var centerLeft=Math.Max(left,(left+right)/2-(bottom-top)/3);var centerRight=Math.Min(right,(left+right)/2+(bottom-top)/3);
        for(var y=top;y<bottom;y+=2)for(var x=centerLeft;x<centerRight;x+=2)
        {
            var p=(y*width+x)*4;var l=(bgra[p]*.0722+bgra[p+1]*.7152+bgra[p+2]*.2126)/255;
            sum+=l;squared+=l*l;count++;if(l>.08&&l<.90)mid++;
            if(bgra[p]>248&&bgra[p+1]>248&&bgra[p+2]>248)clipped++;
            if(x+2<centerRight){var n=p+8;var next=(bgra[n]*.0722+bgra[n+1]*.7152+bgra[n+2]*.2126)/255;detail+=Math.Abs(l-next);}
        }
        var mean=sum/count;var variance=Math.Max(0,squared/count-mean*mean);var clippedFraction=(double)clipped/count;
        var score=(double)mid/count+Math.Sqrt(variance)*.8+detail/count*2-clippedFraction*2;
        return new(left,top,right-left,bottom-top,score,clippedFraction);
    }
}
