using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;

namespace Luma.App;

// Local, read-only QA: never synthesizes input or invokes a control. Enabled
// explicitly by a .input-qa file beside the executable, absent from releases.
internal static class InputSurfaceAudit
{
    public static void Attach(Grid root,Func<bool>? defer=null)
    {
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
        string previous="";
        timer.Tick+=(_,_)=>
        {
            if(!File.Exists(Path.Combine(AppContext.BaseDirectory,".input-qa"))||defer?.Invoke()==true||!root.IsLoaded||root.XamlRoot==null)return;
            var rows=new List<object>();
            foreach(var control in Descendants(root).OfType<Control>().Where(c=>c is ButtonBase or ComboBox or TextBox or Slider or PlayerSeekBar or PlayerValueSlider))
            {
                if(!control.IsLoaded||!control.IsEnabled||control.ActualWidth<8||control.ActualHeight<8||!Visible(control,root))continue;
                var transform=control.TransformToVisual(root);
                var center=transform.TransformPoint(new(control.ActualWidth/2,control.ActualHeight/2));
                var bounds=transform.TransformBounds(new(0,0,control.ActualWidth,control.ActualHeight));
                if(bounds.Right<=0||bounds.Bottom<=0||bounds.Left>=root.ActualWidth||bounds.Top>=root.ActualHeight)continue;
                var centerHit=Hit(center,root,control);
                var misses=new List<string>();
                foreach(var x in new[]{.15,.5,.85})foreach(var y in new[]{.15,.5,.85})
                {
                    var point=transform.TransformPoint(new(control.ActualWidth*x,control.ActualHeight*y));
                    if(point.X<0||point.Y<0||point.X>=root.ActualWidth||point.Y>=root.ActualHeight)continue;
                    if(!Hit(point,root,control).Target)misses.Add($"{x},{y}");
                }
                rows.Add(new {type=control.GetType().Name,name=AutomationProperties.GetName(control),width=control.ActualWidth,height=control.ActualHeight,
                    centerReceivesInput=centerHit.Target,obstruction=centerHit.Obstruction,
                    dragging=control is PlayerSeekBar seek?seek.IsScrubbing:control is PlayerValueSlider slider&&slider.IsDragging,misses});
            }
            var json=JsonSerializer.Serialize(rows);
            if(json==previous)return;previous=json;
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"input-surfaces.jsonl"),json+Environment.NewLine);
        };
        root.Loaded+=(_,_)=>timer.Start();root.Unloaded+=(_,_)=>timer.Stop();
    }
    // Do not silently omit a control whose center is covered: that is precisely
    // the regression this audit must expose. The first hit owns pointer input;
    // finding the button somewhere underneath it is insufficient.
    internal static (bool Target,string? Obstruction) Hit(Windows.Foundation.Point point,Grid root,Control target)
    {
        var hit=VisualTreeHelper.FindElementsInHostCoordinates(point,root).FirstOrDefault();
        for(DependencyObject? node=hit;node!=null;node=VisualTreeHelper.GetParent(node))
            if(ReferenceEquals(node,target))return(true,null);
        return(false,hit==null?"no hit":hit.GetType().Name+":"+AutomationProperties.GetName(hit));
    }
    private static bool Visible(UIElement control,Grid root)
    {
        for(DependencyObject? node=control;node!=null;node=VisualTreeHelper.GetParent(node))
        {
            if(node is UIElement element&&(element.Visibility!=Visibility.Visible||!element.IsHitTestVisible||element.Opacity==0))return false;
            if(ReferenceEquals(node,root))return true;
        }
        return false;
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);yield return child;
            foreach(var descendant in Descendants(child))yield return descendant;
        }
    }
}
