using Dapper;
using Microsoft.Data.Sqlite;

namespace SmiteData.Api.Data;

public sealed class SmiteDb
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly string _connectionString;

    public SmiteDb(string path)
    {
        FullPath = System.IO.Path.GetFullPath(path);
        var dir = System.IO.Path.GetDirectoryName(FullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = FullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 60,
        }.ToString();
    }

    public string FullPath { get; }

    public async Task<SqliteConnection> OpenAsync(CancellationToken ct = default)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    public async Task<T> WriteAsync<T>(Func<SqliteConnection, SqliteTransaction, Task<T>> work, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenAsync(ct);
            await using var tx = conn.BeginTransaction();
            var result = await work(conn, tx);
            await tx.CommitAsync(ct);
            return result;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task WriteAsync(Func<SqliteConnection, SqliteTransaction, Task> work, CancellationToken ct = default) =>
        WriteAsync<bool>(async (c, t) => { await work(c, t); return true; }, ct);

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await conn.ExecuteAsync("PRAGMA journal_mode=WAL;");
        await conn.ExecuteAsync(Schema);

        // the old python insertGods put the name in id and the id in name -_- this swaps them back.
        // Only touches rows where id is text so it does nothing once it's fixed
        await conn.ExecuteAsync("UPDATE gods SET id = CAST(name AS INTEGER), name = id WHERE typeof(id) = 'text'");
    }

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS gods (id int NOT NULL, name varchar(64) NOT NULL, PRIMARY KEY (id));

        CREATE TABLE IF NOT EXISTS items ('ActiveFlag' varchar(1), 'ChildItemId' SMALLINT, 'DeviceName' varchar(128),
            'Glyph' varchar(1), 'IconId' SMALLINT, 'ItemId' SMALLINT NOT NULL PRIMARY KEY, 'ItemTier' SMALLINT,
            'Price' SMALLINT, 'RootItemId' SMALLINT, 'StartingItem' boolean, 'Type' varchar(64),
            'itemIcon_URL' varchar(255), 'ret_msg' varchar(64));

        CREATE TABLE IF NOT EXISTS matchIds (ID INT NOT NULL PRIMARY KEY, date INT, queueID MEDIUMINT);

        CREATE TABLE IF NOT EXISTS matchInfo (ID INT, Account_Level tinyint, ActivePlayerId int, GodId int not null,
            ItemId1 SMALLINT, ItemId2 SMALLINT, ItemId3 SMALLINT, ItemId4 SMALLINT, ItemId5 SMALLINT, ItemId6 SMALLINT,
            ActiveId1 SMALLINT, ActiveId2 SMALLINT, ActiveId3 SMALLINT, ActiveId4 SMALLINT, Win_Status boolean,
            ret_msg varchar(64), insert_timestamp TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
            CONSTRAINT PK_player PRIMARY KEY (ID, Win_Status, GodId));

        -- which queue/day/hour chunks we already pulled match ids for
        CREATE TABLE IF NOT EXISTS match_id_slices (queueID INT NOT NULL, date INT NOT NULL, hour INT NOT NULL,
            match_count INT NOT NULL, fetched_at TEXT NOT NULL, PRIMARY KEY (queueID, date, hour));

        -- match ids that came back empty or errored so we stop wasting requests on them
        CREATE TABLE IF NOT EXISTS match_fetch_status (ID INT NOT NULL PRIMARY KEY, attempts INT NOT NULL,
            last_result TEXT NOT NULL, last_attempt TEXT NOT NULL);

        -- requests used per day so a restart doesn't forget
        CREATE TABLE IF NOT EXISTS api_usage (day TEXT NOT NULL PRIMARY KEY, requests_used INT NOT NULL,
            request_limit INT NOT NULL, updated_at TEXT NOT NULL);

        -- log of every collection run
        CREATE TABLE IF NOT EXISTS collection_runs (id INTEGER PRIMARY KEY AUTOINCREMENT, trigger TEXT NOT NULL,
            started_at TEXT NOT NULL, finished_at TEXT, outcome TEXT, requests_used INT, slices_fetched INT,
            ids_discovered INT, matches_saved INT, players_saved INT, matches_empty INT, batches_failed INT);

        -- without this the pending query scans all 3.6M match ids
        CREATE INDEX IF NOT EXISTS idx_matchIds_date ON matchIds (date, ID);
        """;
}
