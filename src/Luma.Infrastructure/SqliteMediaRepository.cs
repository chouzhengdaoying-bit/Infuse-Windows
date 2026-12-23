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

    public Task UpsertAsync(IEnumerable<MediaItem> items,CancellationToken ct=default) => WriteAsync(db =>
    {
        using var transaction = db.BeginTransaction();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested(); using var cmd = db.CreateCommand(); cmd.Transaction = transaction;
            cmd.CommandText = "INSERT INTO media(id,source_id,path,payload) VALUES($id,$source,$path,$payload) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload, source_id=excluded.source_id, path=excluded.path";
            cmd.Parameters.AddWithValue("$id",item.Id); cmd.Parameters.AddWithValue("$source",item.SourceId);
            cmd.Parameters.AddWithValue("$path",item.Path); cmd.Parameters.AddWithValue("$payload",JsonSerializer.Serialize(item));
            cmd.ExecuteNonQuery();
        }
        ct.ThrowIfCancellationRequested(); transaction.Commit();
    }, ct);

    public Task RemoveDemoItemsAsync(CancellationToken ct=default) => WriteAsync(db =>
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM media WHERE json_extract(payload, '$.IsDemo') = 1";
        cmd.ExecuteNonQuery();
    }, ct);

    public Task RemoveSourceAsync(string sourceId,CancellationToken ct=default) => WriteAsync(db =>
    {
        using var transaction = db.BeginTransaction(); using var cmd = db.CreateCommand(); cmd.Transaction = transaction;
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
            foreach (var disc in discs)
            {
                ct.ThrowIfCancellationRequested(); using var cmd = db.CreateCommand(); cmd.Transaction = transaction;
                // Only obsolete library records are removed; the files and other sources remain intact.
                cmd.CommandText = "DELETE FROM media WHERE source_id=$source AND substr(path,1,length($prefix))=$prefix COLLATE NOCASE";
                cmd.Parameters.AddWithValue("$source",disc.SourceId);
                cmd.Parameters.AddWithValue("$prefix",Path.Combine(disc.Path,"BDMV")+Path.DirectorySeparatorChar);
                cmd.ExecuteNonQuery();
            }
            ct.ThrowIfCancellationRequested(); transaction.Commit();
        }, ct);
    }

    public Task SaveSourceAsync(MediaSource source,CancellationToken ct=default) => WriteAsync(db =>
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO sources VALUES($id,$payload) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload";
        cmd.Parameters.AddWithValue("$id",source.Id); cmd.Parameters.AddWithValue("$payload",JsonSerializer.Serialize(source));
        cmd.ExecuteNonQuery();
    }, ct);

    public Task<IReadOnlyList<MediaSource>> GetSourcesAsync(CancellationToken ct=default) => ReadAsync<IReadOnlyList<MediaSource>>(db =>
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT payload FROM sources";
        using var reader = cmd.ExecuteReader(); var sources = new List<MediaSource>();
        while (reader.Read()) { ct.ThrowIfCancellationRequested(); sources.Add(JsonSerializer.Deserialize<MediaSource>(reader.GetString(0))!); }
        return sources;
    }, ct);
}
