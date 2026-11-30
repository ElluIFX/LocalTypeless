using Microsoft.Data.Sqlite;

namespace LocalTypeless.Core;

public sealed record DictationHistoryEntry(DateTimeOffset RecordedAt, string Text);

public sealed class DictationHistoryStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "dictation-history.db");
    private readonly object _gate = new();
    private volatile HistoryRetention _retention = HistoryRetention.SevenDays;

    public HistoryRetention Retention
    {
        get => _retention;
        set => _retention = value;
    }

    public static DateTimeOffset Cutoff(HistoryRetention retention, DateTimeOffset now) => retention switch
    {
        HistoryRetention.OneDay => now.AddDays(-1),
        HistoryRetention.SevenDays => now.AddDays(-7),
        HistoryRetention.OneMonth => now.AddMonths(-1),
        HistoryRetention.OneYear => now.AddYears(-1),
        _ => now
    };

    public bool HasEntries()
    {
        lock (_gate)
        {
            if (!File.Exists(_path)) return false;
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM dictation_history)";
            return (long)command.ExecuteScalar()! != 0;
        }
    }

    public void Prune()
    {
        lock (_gate)
        {
            if (!File.Exists(_path)) return;
            using var connection = Open();
            Prune(connection, _retention, DateTimeOffset.UtcNow);
        }
    }

    public void Save(Guid id, DateTimeOffset recordedAt, string text, bool replace)
    {
        lock (_gate)
        {
            var retention = _retention;
            if (retention == HistoryRetention.Off || replace && !File.Exists(_path)) return;
            using var connection = Open();
            Prune(connection, retention, DateTimeOffset.UtcNow);
            using var command = connection.CreateCommand();
            command.CommandText = replace
                ? "UPDATE dictation_history SET text = $text WHERE id = $id"
                : "INSERT INTO dictation_history (id, recorded_at, text) VALUES ($id, $at, $text) ON CONFLICT(id) DO NOTHING";
            command.Parameters.AddWithValue("$id", id.ToString("N"));
            command.Parameters.AddWithValue("$text", text);
            if (!replace) command.Parameters.AddWithValue("$at", recordedAt.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
        }
    }

    public List<DictationHistoryEntry> Query(DateOnly? date, string query, int offset, int limit,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var retention = _retention;
            if (retention == HistoryRetention.Off || !File.Exists(_path)) return [];
            var start = Cutoff(retention, DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
            var end = long.MaxValue;
            if (date is { } day)
            {
                start = Math.Max(start, LocalMidnight(day).ToUnixTimeMilliseconds());
                end = LocalMidnight(day.AddDays(1)).ToUnixTimeMilliseconds();
            }
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT recorded_at, text FROM dictation_history
                WHERE recorded_at >= $start AND recorded_at < $end
                    AND ($query = '' OR instr(lower(text), lower($query)) > 0)
                ORDER BY recorded_at DESC, id DESC
                LIMIT $limit OFFSET $offset
                """;
            command.Parameters.AddWithValue("$start", start);
            command.Parameters.AddWithValue("$end", end);
            command.Parameters.AddWithValue("$query", query);
            command.Parameters.AddWithValue("$limit", limit);
            command.Parameters.AddWithValue("$offset", offset);
            using var results = command.ExecuteReader();
            var entries = new List<DictationHistoryEntry>();
            while (results.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(results.GetInt64(0)), results.GetString(1)));
            }
            return entries;
        }
    }

    private static DateTimeOffset LocalMidnight(DateOnly day) =>
        new(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            DefaultTimeout = 5,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA secure_delete = ON;
                CREATE TABLE IF NOT EXISTS dictation_history (
                    id TEXT PRIMARY KEY NOT NULL,
                    recorded_at INTEGER NOT NULL,
                    text TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS dictation_history_date ON dictation_history (recorded_at DESC, id DESC);
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void Prune(SqliteConnection connection, HistoryRetention retention, DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        if (retention == HistoryRetention.Off)
            command.CommandText = "DELETE FROM dictation_history";
        else
        {
            command.CommandText = "DELETE FROM dictation_history WHERE recorded_at < $cutoff";
            command.Parameters.AddWithValue("$cutoff", Cutoff(retention, now).ToUnixTimeMilliseconds());
        }
        command.ExecuteNonQuery();
    }
}
