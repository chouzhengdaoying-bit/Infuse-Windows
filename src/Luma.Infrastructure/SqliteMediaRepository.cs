using System.Text.Json;
using Luma.Core;
using Microsoft.Data.Sqlite;
namespace Luma.Infrastructure;

public sealed class SqliteMediaRepository(string databasePath) : IMediaRepository
{
    // SQLite's async API runs synchronously. All connections and lock retries
    // belong on workers; the write gate also keeps concurrent updates bounded.
    private readonly SemaphoreSlim writes = new(1, 1);
    private SqliteConnection Connect() => new(new SqliteConnectionStringBuilder
        { DataSource = databasePath, DefaultTimeout = 5 }.ToString());

    private Task<T> ReadAsync<T>(Func<SqliteConnection,T> read, CancellationToken ct) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        using var db = Connect(); db.Open();
        var value = read(db); ct.ThrowIfCancellationRequested(); return value;
    }, ct);

    private async Task WriteAsync(Action<SqliteConnection> write, CancellationToken ct)
    {
        await writes.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
                using var db = Connect(); db.Open(); write(db);
            }, ct).ConfigureAwait(false);
        }
        finally { writes.Release(); }
    }

    public Task InitializeAsync(CancellationToken ct = default) => WriteAsync(db =>
    {
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS media (id TEXT PRIMARY KEY, source_id TEXT NOT NULL, path TEXT NOT NULL UNIQUE COLLATE NOCASE, payload TEXT NOT NULL); CREATE TABLE IF NOT EXISTS sources (id TEXT PRIMARY KEY, payload TEXT NOT NULL); PRAGMA user_version=1;";
        command.ExecuteNonQuery();
    }, ct);

    public Task<IReadOnlyList<MediaItem>> GetAllAsync(CancellationToken ct = default) => ReadAsync<IReadOnlyList<MediaItem>>(db =>
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT payload FROM media";
        using var reader = cmd.ExecuteReader(); var items = new List<MediaItem>();
        while (reader.Read()) { ct.ThrowIfCancellationRequested(); items.Add(JsonSerializer.Deserialize<MediaItem>(reader.GetString(0))!); }
        return items;
    }, ct);

    public Task<MediaItem?> GetByIdAsync(string id,CancellationToken ct=default) => ReadAsync(db =>
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT payload FROM media WHERE id=$id";
        cmd.Parameters.AddWithValue("$id",id);
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<MediaItem>(json) : null;
    }, ct);

    public async Task<MediaItem?> UpdateExistingAsync(string id,Func<MediaItem,MediaItem> update,CancellationToken ct=default)
    {
        MediaItem? result=null;
        await UpdateExistingAsync([id],current=>result=update(current),ct).ConfigureAwait(false);
        return result;
    }

    // Read the latest payload under the same write transaction as the change.
    // A late provider response must never recreate a source removed during I/O.
    public Task UpdateExistingAsync(IEnumerable<string> ids,Func<MediaItem,MediaItem> update,CancellationToken ct=default) => WriteAsync(db =>
    {
        using var transaction=db.BeginTransaction();
        using var read=db.CreateCommand();using var save=db.CreateCommand();
        read.Transaction=save.Transaction=transaction;
        read.CommandText="SELECT payload FROM media WHERE id=$id";
        var key=read.Parameters.Add("$id",SqliteType.Text);
        save.CommandText="UPDATE media SET payload=$payload WHERE id=$id";
        var target=save.Parameters.Add("$id",SqliteType.Text);
        var payload=save.Parameters.Add("$payload",SqliteType.Text);
        foreach(var id in ids.Distinct(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            key.Value=id;
            if(read.ExecuteScalar() is not string json)continue;
            var current=JsonSerializer.Deserialize<MediaItem>(json)??throw new InvalidDataException("Invalid media record");
            var next=update(current);
            if(ReferenceEquals(next,current))continue;
            if(next.Id!=id||next.Path!=current.Path||next.SourceId!=current.SourceId)
                throw new InvalidOperationException("An in-place update cannot replace a media source");
            target.Value=id;payload.Value=JsonSerializer.Serialize(next with{AdditionalSourceIds=current.AdditionalSourceIds});save.ExecuteNonQuery();
        }
        ct.ThrowIfCancellationRequested();transaction.Commit();
    },ct);

    public async Task<MediaItem> OpenLocalItemAsync(MediaItem file,bool disc,CancellationToken ct=default)
    {
        // A rescan or provider update may have completed while opening the file.
        // Keep the current ownership, edits and progress, even for a disc root.
        var result=file;
        await WriteAsync(db=>
        {
            using var tx=db.BeginTransaction();
            using var read=db.CreateCommand();
            read.Transaction=tx;
            read.CommandText="SELECT payload FROM media WHERE id=$id OR path=$path COLLATE NOCASE ORDER BY id=$id DESC LIMIT 1";
            read.Parameters.AddWithValue("$id",file.Id);
            read.Parameters.AddWithValue("$path",file.Path);
            if(read.ExecuteScalar() is string json)
            {
                var current=JsonSerializer.Deserialize<MediaItem>(json)??throw new InvalidDataException("Invalid media record");
                if(!string.Equals(current.Path,file.Path,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("File identity changed");
                result=current with
                {
                    Unavailable=false,Title=current.EditedTitle??(disc&&!current.HasMetadata?file.Title:current.Title),
                    Year=current.Year??file.Year,DurationSeconds=current.DurationSeconds??file.DurationSeconds
                };
                if(result==current)return;
            }
            else if(file.SourceId!="opened-files")return;
            Upsert(db,tx,[result],ct);
            ct.ThrowIfCancellationRequested();tx.Commit();
        },ct);
        return result;
    }

    public Task UpsertAsync(IEnumerable<MediaItem> items,CancellationToken ct=default) => WriteAsync(db =>
    {
        using var transaction = db.BeginTransaction();
        Upsert(db,transaction,items,ct);
        ct.ThrowIfCancellationRequested(); transaction.Commit();
    }, ct);

    private static void Upsert(SqliteConnection db,SqliteTransaction transaction,IEnumerable<MediaItem> items,CancellationToken ct)
    {
        using var cmd=db.CreateCommand();
        cmd.Transaction=transaction;
        cmd.CommandText="INSERT INTO media(id,source_id,path,payload) VALUES($id,$source,$path,$payload) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload, source_id=excluded.source_id, path=excluded.path";
        var id=cmd.Parameters.Add("$id",SqliteType.Text);
        var source=cmd.Parameters.Add("$source",SqliteType.Text);
        var path=cmd.Parameters.Add("$path",SqliteType.Text);
        var payload=cmd.Parameters.Add("$payload",SqliteType.Text);
        foreach(var item in items)
        {
            ct.ThrowIfCancellationRequested();
            id.Value=item.Id;source.Value=item.SourceId;path.Value=item.Path;
            payload.Value=JsonSerializer.Serialize(item);
            cmd.ExecuteNonQuery();
        }
    }

    public Task RemoveDemoItemsAsync(CancellationToken ct=default) => WriteAsync(db =>
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM media WHERE json_extract(payload, '$.IsDemo') = 1";
        cmd.ExecuteNonQuery();
    }, ct);

    // Only rows shared by overlapping folders need a JSON membership lookup.
    // Existing databases need no migration and still have exactly one row per path.
    private const string SharedMembership = """
        instr(payload,'"AdditionalSourceIds"')>0 AND EXISTS (
            SELECT 1 FROM json_each(media.payload,'$.AdditionalSourceIds') WHERE value=$source
        )
        """;

    private static List<MediaItem> ReadMembers(SqliteConnection db,SqliteTransaction transaction,string sourceId,bool sharedOnly,CancellationToken ct)
    {
        using var read=db.CreateCommand();
        read.Transaction=transaction;
        read.CommandText="SELECT payload FROM media WHERE "+
            (sharedOnly?"(source_id=$source AND instr(payload,'\"AdditionalSourceIds\"')>0) OR ":"source_id=$source OR ")+SharedMembership;
        read.Parameters.AddWithValue("$source",sourceId);
        var members=new List<MediaItem>();
        using var reader=read.ExecuteReader();
        while(reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            members.Add(JsonSerializer.Deserialize<MediaItem>(reader.GetString(0))??throw new InvalidDataException("Invalid media record"));
        }
        return members;
    }

    public Task ImportLibraryAsync(IReadOnlyList<MediaSource> sources,IReadOnlyList<MediaItem> items,CancellationToken ct=default)=>WriteAsync(db=>
    {
        using var transaction=db.BeginTransaction();
        foreach(var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            SaveSource(db,transaction,source);
        }
        Upsert(db,transaction,items.Where(item=>!item.IsDemo),ct);
        ct.ThrowIfCancellationRequested();transaction.Commit();
    },ct);

    public Task RemoveSourceAsync(string sourceId,CancellationToken ct=default) => WriteAsync(db =>
    {
        using var transaction = db.BeginTransaction(); using var cmd = db.CreateCommand(); cmd.Transaction = transaction;
        var shared=ReadMembers(db,transaction,sourceId,true,ct);
        if(shared.Count>0)Upsert(db,transaction,shared.Select(x=>MediaAvailability.WithoutSource(x,sourceId)).OfType<MediaItem>(),ct);
        cmd.CommandText = "DELETE FROM media WHERE source_id=$id; DELETE FROM sources WHERE id=$id";
        cmd.Parameters.AddWithValue("$id",sourceId); cmd.ExecuteNonQuery();
        ct.ThrowIfCancellationRequested(); transaction.Commit();
    }, ct);

    public Task ReplaceDiscFragmentsAsync(IReadOnlyList<MediaItem> discs,CancellationToken ct=default)
    {
        if (discs.Count == 0) return Task.CompletedTask;
        return WriteAsync(db =>
        {
            using var transaction = db.BeginTransaction();
            DeleteFragments(db,transaction,discs,ct);
            ct.ThrowIfCancellationRequested(); transaction.Commit();
        }, ct);
    }

    private static void DeleteFragments(SqliteConnection db,SqliteTransaction transaction,
                                        IEnumerable<MediaItem> discs,CancellationToken ct)
    {
        foreach (var disc in discs)
        {
            ct.ThrowIfCancellationRequested(); using var cmd = db.CreateCommand(); cmd.Transaction = transaction;
            // Only obsolete library records are removed; the files and other sources remain intact.
            cmd.CommandText = "DELETE FROM media WHERE source_id=$source AND substr(path,1,length($prefix))=$prefix COLLATE NOCASE";
            cmd.Parameters.AddWithValue("$source",disc.SourceId);
            cmd.Parameters.AddWithValue("$prefix",Path.Combine(disc.Path,"BDMV")+Path.DirectorySeparatorChar);
            cmd.ExecuteNonQuery();
        }
    }

    public Task SaveSourceAsync(MediaSource source,CancellationToken ct=default) =>
        WriteAsync(db=>SaveSource(db,null,source),ct);

    private static void SaveSource(SqliteConnection db,SqliteTransaction? tx,MediaSource source)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText = "INSERT INTO sources VALUES($id,$payload) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload";
        cmd.Parameters.AddWithValue("$id",source.Id); cmd.Parameters.AddWithValue("$payload",JsonSerializer.Serialize(source));
        cmd.ExecuteNonQuery();
    }

    // A server request can overlap an edit, a progress save, or removal of the
    // source. Merge only after obtaining the SQLite writer lock. No filesystem
    // or network calls occur between BeginTransaction and Commit.
    public async Task<bool> CommitScanAsync(MediaSource source,ScanResult scan,bool requireExisting,CancellationToken ct=default)
    {
        var committed=false;
        await WriteAsync(db=>
        {
            using var tx=db.BeginTransaction();
            using var read=db.CreateCommand();
            read.Transaction=tx;
            read.Parameters.AddWithValue("$source",source.Id);
            if(requireExisting)
            {
                read.CommandText="SELECT 1 FROM sources WHERE id=$source";
                if(read.ExecuteScalar()==null)return;
            }
            var previous=ReadMembers(db,tx,source.Id,false,ct).ToDictionary(x=>x.Id,StringComparer.Ordinal);
            var discs=new List<MediaItem>();
            var changed=new List<MediaItem>();
            read.CommandText="SELECT payload FROM media WHERE id=$id";
            var id=read.Parameters.Add("$id",SqliteType.Text);
            foreach(var found in scan.Items)
            {
                ct.ThrowIfCancellationRequested();
                if(found.SourceId!=source.Id)throw new InvalidDataException("Invalid media source");
                var disc=scan.DiscIds.Contains(found.Id);
                if(disc)discs.Add(found);
                if(!previous.TryGetValue(found.Id,out var existing))
                {
                    // A local path can also occur in a nested source.
                    id.Value=found.Id;
                    if(read.ExecuteScalar() is string json)existing=JsonSerializer.Deserialize<MediaItem>(json);
                }
                var merged=MediaAvailability.MergeScanItem(existing,found,disc,previous.Values);
                if(merged!=existing)changed.Add(merged);
            }
            Upsert(db,tx,changed.Concat(MediaAvailability.Reconcile(previous.Values,source,scan)),ct);
            DeleteFragments(db,tx,discs,ct);
            SaveSource(db,tx,source);
            ct.ThrowIfCancellationRequested();
            tx.Commit();
            committed=true;
        },ct).ConfigureAwait(false);
        return committed;
    }

    public Task<IReadOnlyList<MediaSource>> GetSourcesAsync(CancellationToken ct=default) => ReadAsync<IReadOnlyList<MediaSource>>(db =>
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT payload FROM sources";
        using var reader = cmd.ExecuteReader(); var sources = new List<MediaSource>();
        while (reader.Read()) { ct.ThrowIfCancellationRequested(); sources.Add(JsonSerializer.Deserialize<MediaSource>(reader.GetString(0))!); }
        return sources;
    }, ct);
}
