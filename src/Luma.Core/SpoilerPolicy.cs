namespace Luma.Core;

public static class SpoilerPolicy
{
    public static bool Conceal(MediaItem item,bool enabled)=>enabled&&item.Kind==MediaKind.Episode&&!item.Watched;
}
