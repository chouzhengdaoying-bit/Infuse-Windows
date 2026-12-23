using System.Diagnostics;
using Luma.Core;
using Luma.Infrastructure;
using Microsoft.Data.Sqlite;

internal static class RepositoryStabilityChecks
{
    public static async Task RunAsync(Action<bool,string> check,string root)
    {
        var path=Path.Combine(root,"busy-library.db");
        var repository=new SqliteMediaRepository(path);
        await repository.InitializeAsync();
        var item=new MediaItem{Id="busy",Title="Original",Path=Path.Combine(root,"busy.mkv"),PositionSeconds=42,Favorite=true};
        await repository.UpsertAsync([item]);
        using var competing=new SqliteConnection($"Data Source={path}");competing.Open();
        using var blocker=competing.BeginTransaction();
        using(var command=competing.CreateCommand())
        {
            command.Transaction=blocker;command.CommandText="UPDATE media SET source_id=source_id";command.ExecuteNonQuery();
        }
        var clock=Stopwatch.StartNew();
        var update=repository.UpsertAsync([item with{Title="Updated"}]);
        check(clock.ElapsedMilliseconds<200&&!update.IsCompleted,"busy SQLite write returns control immediately while its transaction waits");
        await Task.Delay(150);
        var read=await repository.GetByIdAsync(item.Id).WaitAsync(TimeSpan.FromSeconds(2));
        check(read is {Title:"Original",PositionSeconds:42,Favorite:true},"WAL readers keep working during a blocked metadata write");
        using var cancellation=new CancellationTokenSource(50);
        var queued=repository.UpsertAsync([item with{Title="Canceled"}],cancellation.Token);
        try{await queued.WaitAsync(TimeSpan.FromSeconds(1));check(false,"queued writer must cancel");}
        catch(OperationCanceledException){check(true,"queued metadata write cancels without waiting for the active database lock");}
        blocker.Commit();
        await update.WaitAsync(TimeSpan.FromSeconds(3));
        check(await repository.GetByIdAsync(item.Id) is {Title:"Updated",PositionSeconds:42,Favorite:true},"blocked write recovers after lock release and preserves watching state");
        using var canceled=new CancellationTokenSource();canceled.Cancel();
        try{await repository.GetAllAsync(canceled.Token);check(false,"canceled read must cancel");}
        catch(OperationCanceledException){check(true,"canceled library read does not start disk work");}
    }
}
