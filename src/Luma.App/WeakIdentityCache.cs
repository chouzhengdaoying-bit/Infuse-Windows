namespace Luma.App;

// A decoded image can leave the strong LRU while an existing page still owns
// it. Keep its identity without retaining that page's pixels after navigation.
internal sealed class WeakIdentityCache<TKey,TValue> where TKey:notnull where TValue:class
{
    private readonly Dictionary<TKey,WeakReference<TValue>> values=[];
    private int additions;
    public bool TryGetValue(TKey key,out TValue? value)
    {
        value=null;
        if(!values.TryGetValue(key,out var reference))return false;
        if(reference.TryGetTarget(out value))return true;
        values.Remove(key);return false;
    }
    public void Remember(TKey key,TValue value)
    {
        values[key]=new(value);
        if(++additions%64==0)Prune();
    }
    internal void Prune()
    {
        foreach(var pair in values.ToArray())
            if(!pair.Value.TryGetTarget(out _))values.Remove(pair.Key);
    }
    internal int Count=>values.Count;
    internal void Clear()=>values.Clear();
}
