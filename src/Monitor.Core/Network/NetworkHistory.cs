using Microsoft.Data.Sqlite;
using PcHeatMonitor.Core.History;

namespace PcHeatMonitor.Core.Network;

/// <summary>
/// Internet history (task 11) in its own SQLite file in the app's data folder (<c>network.db</c>): one row per minute
/// (download, upload, router latency, jitter, loss, signal, worst verdict) and every drop. Same library and retention
/// rules as the heat history (<see cref="HistoryOptions"/>: minutes and drops 30 days, size-capped). Not in the service's
/// <c>history.db</c>: the app only reads that one through the read-only pipe. Network names are never stored.
/// </summary>
public sealed class NetworkHistory : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly HistoryOptions _o;

    public NetworkHistory(string path, HistoryOptions? options = null)
    {
        _o = options ?? new HistoryOptions { MaxBytes = 16L * 1024 * 1024 };
        if (path != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA auto_vacuum = INCREMENTAL;");
        Exec("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
        Exec("""
            CREATE TABLE IF NOT EXISTS minutes (ts INTEGER PRIMARY KEY, down REAL NOT NULL, up REAL NOT NULL, rtt REAL, jitter REAL,
                loss REAL NOT NULL, signal REAL, verdict INTEGER NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS drops (start INTEGER PRIMARY KEY, end INTEGER) WITHOUT ROWID;
            """);
    }

    public void AddMinute(NetworkMinute m)
    {
        using var cmd = Cmd("INSERT OR REPLACE INTO minutes VALUES ($ts, $d, $u, $r, $j, $l, $s, $v)");
        cmd.Parameters.AddWithValue("$ts", m.Time.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$d", m.DownMbps);
        cmd.Parameters.AddWithValue("$u", m.UpMbps);
        cmd.Parameters.AddWithValue("$r", (object?)m.RouterMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$j", (object?)m.JitterMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$l", m.LossPercent);
        cmd.Parameters.AddWithValue("$s", (object?)m.SignalPercent ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$v", (int)m.Worst);
        cmd.ExecuteNonQuery();
    }

    /// <summary>A drop started (end unknown yet) or ended.</summary>
    public void SaveDrop(NetworkDrop d)
    {
        using var cmd = Cmd("INSERT OR REPLACE INTO drops VALUES ($s, $e)");
        cmd.Parameters.AddWithValue("$s", d.Start.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$e", d.End is { } e ? e.ToUnixTimeSeconds() : DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Drops that started at or after <paramref name="since"/>. One left open by a crash is closed at its start (length unknown).</summary>
    public IReadOnlyList<NetworkDrop> Drops(DateTimeOffset since)
    {
        using var cmd = Cmd("SELECT start, end FROM drops WHERE start >= $s ORDER BY start");
        cmd.Parameters.AddWithValue("$s", since.ToUnixTimeSeconds());
        using var r = cmd.ExecuteReader();
        var list = new List<NetworkDrop>();
        while (r.Read())
        {
            var start = DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0));
            list.Add(new NetworkDrop(start, r.IsDBNull(1) ? start : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(1))));
        }
        return list;
    }

    public IReadOnlyList<NetworkMinute> Minutes(DateTimeOffset since)
    {
        using var cmd = Cmd("SELECT ts, down, up, rtt, jitter, loss, signal, verdict FROM minutes WHERE ts >= $s ORDER BY ts");
        cmd.Parameters.AddWithValue("$s", since.ToUnixTimeSeconds());
        using var r = cmd.ExecuteReader();
        var list = new List<NetworkMinute>();
        while (r.Read())
            list.Add(new NetworkMinute(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)), r.GetDouble(1), r.GetDouble(2),
                r.IsDBNull(3) ? null : r.GetDouble(3), r.IsDBNull(4) ? null : r.GetDouble(4), r.GetDouble(5),
                r.IsDBNull(6) ? null : r.GetDouble(6), (NetworkVerdict)r.GetInt32(7)));
        return list;
    }

    /// <summary>Drops old rows (retention) and, past the size cap, the oldest minutes first.</summary>
    public void Maintain(DateTimeOffset now)
    {
        Exec($"DELETE FROM minutes WHERE ts < {(now - _o.MinuteRetention).ToUnixTimeSeconds()};");
        Exec($"DELETE FROM drops WHERE start < {(now - _o.EpisodeRetention).ToUnixTimeSeconds()};");
        for (var i = 0; i < 10 && SizeBytes() > _o.MaxBytes; i++)
            Exec("DELETE FROM minutes WHERE ts IN (SELECT ts FROM minutes ORDER BY ts LIMIT 5000);");
        Exec("PRAGMA incremental_vacuum;");
    }

    public long SizeBytes()
    {
        using var cmd = Cmd("SELECT page_count * page_size FROM pragma_page_count(), pragma_page_size()");
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private SqliteCommand Cmd(string sql)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        return c;
    }

    private void Exec(string sql)
    {
        using var c = Cmd(sql);
        c.ExecuteNonQuery();
    }

    public void Dispose() => _db.Dispose();
}
