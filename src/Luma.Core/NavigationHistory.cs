namespace Luma.Core;

public sealed class NavigationHistory<T>
{
    private readonly Stack<T> back=new(),forward=new();
    public void Visit(T current){back.Push(current);forward.Clear();}
    public bool Back(T current,out T previous)
    {
        if(!back.TryPop(out previous!))return false;
        forward.Push(current);return true;
    }
    public bool Forward(T current,out T next)
    {
        if(!forward.TryPop(out next!))return false;
        back.Push(current);return true;
    }
}
