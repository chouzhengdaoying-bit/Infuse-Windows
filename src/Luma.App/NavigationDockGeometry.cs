namespace Luma.App;

// A capsule and its selection are concentric offsets of the same contour.
// Derive both end positions too: independent width/left literals drifted by
// half a DIP at Home and Search, especially at fractional display scaling.
internal static class NavigationDockGeometry
{
    public const int Count=4;
    public const float Height=80,Inset=5,ContentInset=14,ItemWidth=108,Spacing=4;
    public const float Step=ItemWidth+Spacing;
    public const float Width=2*ContentInset+Count*ItemWidth+(Count-1)*Spacing;
    public const float Radius=Height/2;
    public const float LensHeight=Height-2*Inset,LensRadius=Radius-Inset;
    public const float LensWidth=Width-2*Inset-(Count-1)*Step;
    public static float Left(int index)=>Inset+Step*Math.Clamp(index,0,Count-1);
    public static bool Contains(float x,float y,float width=Width,float height=Height)
    {
        var radius=height/2;var centerX=Math.Clamp(x,radius,width-radius);
        return (x-centerX)*(x-centerX)+(y-radius)*(y-radius)<=radius*radius;
    }
    public static int Hit(float x,float y,int selected)
    {
        if(!Contains(x,y))return -1;
        if(Contains(x-Left(selected),y-Inset,LensWidth,LensHeight))return selected;
        return Math.Clamp((int)MathF.Round((x-(ContentInset+ItemWidth/2))/Step),0,Count-1);
    }
}
