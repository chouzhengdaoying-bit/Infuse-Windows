using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Luma.Core;
using Luma.Infrastructure;
internal static class NfsNativeCheck
{
    public static Task RunAsync()
    {
        // Reserve then close a loopback port: test the real native DLL's bounded failure path.
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        var clock=Stopwatch.StartNew();string error;
        try{using var connection=NfsMediaSource.Connect(new("nfs","fixture",SourceKind.Nfs,$"nfs://127.0.0.1:{port}/fixture?version=4"),new());throw new Exception("Unexpected successful connection");}
        catch(IOException ex){error=ex.Message;}
        clock.Stop();if(clock.Elapsed.TotalSeconds>30)throw new Exception("Native failure exceeded bound");
        Console.WriteLine(JsonSerializer.Serialize(new{version="0.6.11",nativeLoaded=true,closedPortRejected=true,milliseconds=clock.Elapsed.TotalMilliseconds,error,realNasValidated=false}));
        return Task.CompletedTask;
    }
}
