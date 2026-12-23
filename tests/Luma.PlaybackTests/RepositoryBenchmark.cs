using System.Diagnostics;
using System.Text.Json;
using Luma.Core;
using Luma.Infrastructure;

internal static class RepositoryBenchmark
{
    public static async Task RunAsync(string report)
    {
        var directory=Path.Combine(Path.GetTempPath(),"Winfuse-library-benchmark-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        try
        {
            var repo=new SqliteMediaRepository(Path.Combine(directory,"library.db"));await repo.InitializeAsync();
            var items=Enumerable.Range(0,5000).Select(i=>new MediaItem{Id="fixture-"+i,Title="Fixture "+i,Path="fixture://"+i,Overview=new string('x',4096),Favorite=i==4999,PositionSeconds=i==4999?42:0}).ToArray();
            await repo.UpsertAsync(items);await repo.GetAllAsync();await repo.GetByIdAsync("fixture-4999");
            async Task<object> Measure(bool indexed)
            {
                GC.Collect();GC.WaitForPendingFinalizers();var bytes=GC.GetTotalAllocatedBytes(true);var watch=Stopwatch.StartNew();
                for(int i=0;i<10;i++)
                {
                    var value=indexed?await repo.GetByIdAsync("fixture-4999"):(await repo.GetAllAsync()).FirstOrDefault(x=>x.Id=="fixture-4999");
                    if(value is not {Favorite:true,PositionSeconds:42})throw new Exception("Progress lookup changed the stored item");
                }
                return new{totalMilliseconds=watch.Elapsed.TotalMilliseconds,managedAllocatedBytes=GC.GetTotalAllocatedBytes(true)-bytes,iterations=10};
            }
            var old=await Measure(false);var indexed=await Measure(true);
            // An unrelated invalid payload must not be parsed while saving this item's progress.
            using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+Path.Combine(directory,"library.db")))
            {await db.OpenAsync();using var cmd=db.CreateCommand();cmd.CommandText="UPDATE media SET payload='invalid-json' WHERE id='fixture-0'";await cmd.ExecuteNonQueryAsync();}
            if(await repo.GetByIdAsync("fixture-4999") is not {PositionSeconds:42})throw new Exception("Lookup read unrelated records");
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var json=JsonSerializer.Serialize(new{items=5000,overviewBytesPerItem=4096,old,indexed,unrelatedRecordsNotParsed=true},new JsonSerializerOptions{WriteIndented=true});await File.WriteAllTextAsync(report,json);Console.WriteLine(json);
        }
        finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(!Path.GetFullPath(directory).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))throw new IOException("Unexpected temporary directory");Directory.Delete(directory,true);}
    }
}
