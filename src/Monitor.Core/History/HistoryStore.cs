using Microsoft.Data.Sqlite;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Core.History;

public enum HistoryRange { Hour, Day, Week }

/// <summary>One point on a history graph. For raw seconds Min = Avg = Max.</summary>
public sealed record HistoryPoint(DateTimeOffset Time, double? Min, double? Avg, double? Max, double? Load, HeatStatus Worst);

public sealed record HistoryOptions
{
    /// <summary>Full 1-second resolution is kept this long.</summary>
    public TimeSpan RawRetention { get; init; } = TimeSpan.FromHours(24);
    /// <summary>1-minute min/avg/max is kept this long.</summary>
    public TimeSpan MinuteRetention { get; init; } = TimeSpan.FromDays(30);
    /// <summary>Episodes are kept this long.</summary>
    public TimeSpan EpisodeRetention { get; init; } = TimeSpan.FromDays(30);
    /// <summary>Hard cap on the database size; the oldest data goes first when it's exceeded.</summary>
    public long MaxBytes { get; init; } = 256L * 1024 * 1024;
}

/// <summary>
/// History in SQLite: per component, one row per second (temperature, load, clock, power, status) for 24 h,
/// aggregated into 1-minute min/avg/max rows kept 30 days, plus hot episodes. Size-capped and cleaned by
/// <see cref="Maintain"/>. Owned by the service; the app reads it only through the pipe.
/// Not thread-safe: the service calls it from one place under a lock.
/// </summary>
public sealed class HistoryStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly HistoryOptions _o;
    private readonly Dictionary<string, long> _componentIds = new();
    private long? _currentMinute;

    public HistoryStore(string path, HistoryOptions? options = null)
    {
        _o = options ?? new HistoryOptions();
        if (path != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA auto_vacuum = INCREMENTAL;");   // only effective on a new file; lets us give space back
        Exec("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
        Exec("""
            CREATE TABLE IF NOT EXISTS components (id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE, name TEXT NOT NULL, kind TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS samples (ts INTEGER NOT NULL, comp INTEGER NOT NULL, temp REAL, load REAL, clock REAL, power REAL, status INTEGER NOT NULL,
                PRIMARY KEY (comp, ts)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS minutes (ts INTEGER NOT NULL, comp INTEGER NOT NULL, tmin REAL, tavg REAL, tmax REAL, lavg REAL, smax INTEGER NOT NULL,
                PRIMARY KEY (comp, ts)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS episodes (id INTEGER PRIMARY KEY, comp INTEGER NOT NULL, start INTEGER NOT NULL, end INTEGER NOT NULL,
                peak REAL NOT NULL, peak_status INTEGER NOT NULL, throttled INTEGER NOT NULL, critical INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS episodes_start ON episodes(start);
            """);
        // v2 (task 04): "who heated it up" per episode, as JSON (program names only). Older databases get the column added.
        if (Scalar("SELECT COUNT(*) FROM pragma_table_info('episodes') WHERE name = 'programs'") == 0)
            Exec("ALTER TABLE episodes ADD COLUMN programs TEXT;");
        using var cmd = Cmd("SELECT id, key FROM components");
        using var r = cmd.ExecuteReader();
        while (r.Read()) _componentIds[r.GetString(1)] = r.GetInt64(0);
    }

    // ---------------- writing ----------------

    /// <summary>Stores one second of statuses. Aggregates the previous minute when a new minute starts.</summary>
    public void Append(DateTimeOffset time, IReadOnlyList<ComponentStatus> statuses)
    {
        var ts = time.ToUnixTimeSeconds();
        var minute = ts / 60 * 60;
        using var tx = _db.BeginTransaction();
        if (_currentMinute is { } cur && minute > cur) AggregateMinutes(cur, minute, tx);
        _currentMinute = minute;

        using var cmd = Cmd("INSERT OR REPLACE INTO samples VALUES ($ts, $c, $t, $l, $k, $p, $s)", tx);
        var pc = cmd.Parameters.Add("$c", SqliteType.Integer);
        var pt = cmd.Parameters.Add("$t", SqliteType.Real);
        var pl = cmd.Parameters.Add("$l", SqliteType.Real);
        var pk = cmd.Parameters.Add("$k", SqliteType.Real);
        var pp = cmd.Parameters.Add("$p", SqliteType.Real);
        var ps = cmd.Parameters.Add("$s", SqliteType.Integer);
        cmd.Parameters.AddWithValue("$ts", ts);
        foreach (var s in statuses)
        {
            pc.Value = ComponentId(s.ComponentId, s.Name, s.Kind, tx);
            pt.Value = (object?)s.Temperature ?? DBNull.Value;
            pl.Value = (object?)s.Load ?? DBNull.Value;
            pk.Value = (object?)s.Clock ?? DBNull.Value;
            pp.Value = (object?)s.Power ?? DBNull.Value;
            ps.Value = (int)s.Status;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void AddEpisode(HeatEpisode e)
    {
        using var tx = _db.BeginTransaction();
        using var cmd = Cmd("INSERT INTO episodes (comp, start, end, peak, peak_status, throttled, critical, programs) VALUES ($c, $s, $e, $p, $ps, $th, $cr, $pg)", tx);
        cmd.Parameters.AddWithValue("$pg", e.TopPrograms is { Count: > 0 } pg
            ? System.Text.Json.JsonSerializer.Serialize(pg, Providers.SnapshotJson.Options) : DBNull.Value);
        cmd.Parameters.AddWithValue("$c", ComponentId(e.ComponentId, e.ComponentName, e.Kind, tx));
        cmd.Parameters.AddWithValue("$s", e.Start.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$e", e.End.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$p", e.PeakTemperature);
        cmd.Parameters.AddWithValue("$ps", (int)e.PeakStatus);
        cmd.Parameters.AddWithValue("$th", e.ThrottledSeconds);
        cmd.Parameters.AddWithValue("$cr", e.CriticalSeconds);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    // ---------------- reading ----------------

    public IReadOnlyList<HistoryPoint> GetHistory(string componentKey, HistoryRange range, DateTimeOffset now)
    {
        if (!_componentIds.TryGetValue(componentKey, out var comp)) return [];
        var to = now.ToUnixTimeSeconds();
        var (sql, from) = range switch
        {
            HistoryRange.Hour => ("SELECT ts, temp, temp, temp, load, status FROM samples WHERE comp=$c AND ts>=$f AND ts<=$t ORDER BY ts", to - 3600),
            HistoryRange.Day => ("SELECT ts, tmin, tavg, tmax, lavg, smax FROM minutes WHERE comp=$c AND ts>=$f AND ts<=$t ORDER BY ts", to - 86400),
            HistoryRange.Week => ("""
                SELECT ts/600*600, MIN(tmin), AVG(tavg), MAX(tmax), AVG(lavg), MAX(smax) FROM minutes
                WHERE comp=$c AND ts>=$f AND ts<=$t GROUP BY ts/600 ORDER BY 1
                """, to - 7 * 86400),
            _ => throw new ArgumentOutOfRangeException(nameof(range)),
        };
        using var cmd = Cmd(sql);
        cmd.Parameters.AddWithValue("$c", comp);
        cmd.Parameters.AddWithValue("$f", from);
        cmd.Parameters.AddWithValue("$t", to);
        var points = new List<HistoryPoint>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            points.Add(new HistoryPoint(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)),
                D(r, 1), D(r, 2), D(r, 3), D(r, 4), (HeatStatus)r.GetInt32(5)));
        return points;
    }

    public IReadOnlyList<HeatEpisode> GetEpisodes(DateTimeOffset from, DateTimeOffset to)
    {
        using var cmd = Cmd("""
            SELECT c.key, c.name, c.kind, e.start, e.end, e.peak, e.peak_status, e.throttled, e.critical, e.programs
            FROM episodes e JOIN components c ON c.id = e.comp WHERE e.end >= $f AND e.start <= $t ORDER BY e.start DESC LIMIT 500
            """);
        cmd.Parameters.AddWithValue("$f", from.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$t", to.ToUnixTimeSeconds());
        var list = new List<HeatEpisode>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new HeatEpisode(r.GetString(0), r.GetString(1), Enum.Parse<ComponentKind>(r.GetString(2)),
                DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(3)), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(4)),
                r.GetDouble(5), (HeatStatus)r.GetInt32(6), r.GetInt32(7), r.GetInt32(8),
                TopPrograms: r.IsDBNull(9) ? null
                    : System.Text.Json.JsonSerializer.Deserialize<List<Tips.ProgramUsage>>(r.GetString(9), Providers.SnapshotJson.Options)));
        return list;
    }

    public long SizeBytes => Scalar("PRAGMA page_count") * Scalar("PRAGMA page_size");
    public long CountSamples() => Scalar("SELECT COUNT(*) FROM samples");
    public long CountMinutes() => Scalar("SELECT COUNT(*) FROM minutes");

    // ---------------- maintenance ----------------

    /// <summary>Deletes expired data, enforces the size cap and returns freed pages. Call about once an hour.</summary>
    public void Maintain(DateTimeOffset now)
    {
        var t = now.ToUnixTimeSeconds();
        using (var tx = _db.BeginTransaction())
        {
            Exec("DELETE FROM samples WHERE ts < $x", tx, ("$x", t - (long)_o.RawRetention.TotalSeconds));
            Exec("DELETE FROM minutes WHERE ts < $x", tx, ("$x", t - (long)_o.MinuteRetention.TotalSeconds));
            Exec("DELETE FROM episodes WHERE end < $x", tx, ("$x", t - (long)_o.EpisodeRetention.TotalSeconds));
            tx.Commit();
        }
        Exec("PRAGMA wal_checkpoint(TRUNCATE); PRAGMA incremental_vacuum;");

        // Size cap: drop the oldest 10 % of each table until under the cap (raw seconds first: they're the bulk).
        for (var i = 0; i < 20 && SizeBytes > _o.MaxBytes; i++)
        {
            foreach (var table in new[] { "samples", "minutes" })
            {
                var min = Scalar($"SELECT IFNULL(MIN(ts), 0) FROM {table}");
                var max = Scalar($"SELECT IFNULL(MAX(ts), 0) FROM {table}");
                if (max > min) Exec($"DELETE FROM {table} WHERE ts < $x", null, ("$x", min + (max - min) / 10));
            }
            Exec("PRAGMA wal_checkpoint(TRUNCATE); PRAGMA incremental_vacuum;");
        }
    }

    public void Dispose()
    {
        if (_currentMinute is { } cur)
        {
            using var tx = _db.BeginTransaction();
            AggregateMinutes(cur, cur + 60, tx);   // keep the partial last minute
            tx.Commit();
        }
        _db.Dispose();
    }

    // ---------------- helpers ----------------

    private void AggregateMinutes(long fromInclusive, long toExclusive, SqliteTransaction tx) =>
        Exec("""
            INSERT OR REPLACE INTO minutes
            SELECT ts/60*60, comp, MIN(temp), AVG(temp), MAX(temp), AVG(load), MAX(status)
            FROM samples WHERE ts >= $f AND ts < $t GROUP BY comp, ts/60
            """, tx, ("$f", fromInclusive), ("$t", toExclusive));

    private long ComponentId(string key, string name, ComponentKind kind, SqliteTransaction tx)
    {
        if (_componentIds.TryGetValue(key, out var id)) return id;
        using var cmd = Cmd("INSERT INTO components (key, name, kind) VALUES ($k, $n, $d) ON CONFLICT(key) DO UPDATE SET name=$n RETURNING id", tx);
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$d", kind.ToString());
        id = (long)cmd.ExecuteScalar()!;
        _componentIds[key] = id;
        return id;
    }

    private static double? D(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Math.Round(r.GetDouble(i), 1);

    private SqliteCommand Cmd(string sql, SqliteTransaction? tx = null)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        c.Transaction = tx;
        return c;
    }

    private void Exec(string sql, SqliteTransaction? tx = null, params (string Name, object Value)[] ps)
    {
        using var c = Cmd(sql, tx);
        foreach (var (n, v) in ps) c.Parameters.AddWithValue(n, v);
        c.ExecuteNonQuery();
    }

    private long Scalar(string sql)
    {
        using var c = Cmd(sql);
        return Convert.ToInt64(c.ExecuteScalar());
    }
}
