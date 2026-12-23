using System.Text;
namespace Luma.Infrastructure;
public static class ChineseText
{
    private sealed class Node{public Dictionary<char,Node> Next=new();public string? Value;}
    private static readonly Lazy<Node> Tree=new(()=>
    {
        var root=new Node();foreach(var name in new[]{"TSCharacters.txt","TSPhrases.txt"})
        {using var stream=typeof(ChineseText).Assembly.GetManifestResourceStream("Luma.Infrastructure.Data."+name)!;using var reader=new StreamReader(stream);
            while(reader.ReadLine() is {} line){if(line.Length==0||line[0]=='#')continue;var parts=line.Split('\t');if(parts.Length!=2)continue;var node=root;foreach(var c in parts[0]){if(!node.Next.TryGetValue(c,out var next))node.Next[c]=next=new();node=next;}node.Value=parts[1].Split(' ')[0];}
        }return root;
    });
    public static string Simplified(string text)
    {
        var result=new StringBuilder(text.Length);for(int i=0;i<text.Length;){var node=Tree.Value;string? value=null;var end=i;
            for(int j=i;j<text.Length&&node.Next.TryGetValue(text[j],out node!);j++)if(node.Value!=null){value=node.Value;end=j+1;}
            if(value==null)result.Append(text[i++]);else{result.Append(value);i=end;}}
        return result.ToString();
    }
}
