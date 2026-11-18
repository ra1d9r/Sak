using System.Globalization;
using Microsoft.Data.Sqlite;
using Sak.Core.Processes;
using Sak.Core.Sessions;

namespace Sak.Storage;

/// <summary>Сессии наблюдения в базе (AGT-02).</summary>
public sealed class SessionStore(SakDatabase database)
{
    private const string Columns = "id, program, command, launch_method, working_dir, root_pid, root_created, started, ended, status, exit_code";

    public void Add(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Sessions (id, program, command, launch_method, working_dir, root_pid, root_created, started, ended, status, exit_code)
            VALUES ($id, $program, $command, $launch, $dir, $root_pid, $root_created, $started, $ended, $status, $exit_code);
            """;
        Bind(command, session);
        command.ExecuteNonQuery();
    }

    /// <summary>Обновляет корневой процесс, окончание, статус и код завершения.</summary>
    public void Update(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Sessions SET root_pid = $root_pid, root_created = $root_created, ended = $ended,
                status = $status, exit_code = $exit_code
            WHERE id = $id;
            """;
        Bind(command, session);
        if (command.ExecuteNonQuery() == 0)
        {
            throw new InvalidOperationException($"Сессии {session.Id} нет в базе.");
        }
    }

    public Session? Get(Guid id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM Sessions WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>Сессии, новые сверху.</summary>
    public IReadOnlyList<Session> List(int limit = 500)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM Sessions ORDER BY started DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var sessions = new List<Session>();
        while (reader.Read())
        {
            sessions.Add(Read(reader));
        }

        return sessions;
    }

    /// <summary>
    /// Помечает незавершённые сессии прерванными (п. 4.4): вызывается при запуске службы —
    /// сессия, оставшаяся «идущей» с прошлого запуска, оборвалась вместе с ним.
    /// </summary>
    public int MarkInterrupted(DateTime nowUtc)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Sessions SET status = $interrupted, ended = coalesce(ended, $now) WHERE status = $running;";
        command.Parameters.AddWithValue("$interrupted", nameof(SessionStatus.Interrupted));
        command.Parameters.AddWithValue("$running", nameof(SessionStatus.Running));
        command.Parameters.AddWithValue("$now", DbTime.ToDb(nowUtc));
        return command.ExecuteNonQuery();
    }

    /// <summary>Число событий сессии: файлы, реестр, процессы.</summary>
    public SessionCounts Count(Guid id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT count(*) FROM ProcessInstances WHERE session_id = $id),
                (SELECT count(*) FROM FileEvents WHERE session_id = $id),
                (SELECT count(*) FROM RegistryEvents WHERE session_id = $id);
            """;
        command.Parameters.AddWithValue("$id", id.ToString());
        using var reader = command.ExecuteReader();
        reader.Read();
        return new SessionCounts(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    private static void Bind(SqliteCommand command, Session s)
    {
        command.Parameters.AddWithValue("$id", s.Id.ToString());
        command.Parameters.AddWithValue("$program", s.Program);
        command.Parameters.AddWithValue("$command", s.Command);
        command.Parameters.AddWithValue("$launch", s.LaunchMethod.ToString());
        command.Parameters.AddWithValue("$dir", s.WorkingDirectory);
        command.Parameters.AddWithValue("$root_pid", DbTime.Null(s.RootProcess?.Pid));
        command.Parameters.AddWithValue("$root_created", s.RootProcess is { } root ? DbTime.ToDb(root.CreatedUtc) : DBNull.Value);
        command.Parameters.AddWithValue("$started", DbTime.ToDb(s.StartedUtc));
        command.Parameters.AddWithValue("$ended", DbTime.ToDb(s.EndedUtc));
        command.Parameters.AddWithValue("$status", s.Status.ToString());
        command.Parameters.AddWithValue("$exit_code", DbTime.Null(s.ExitCode));
    }

    private static Session Read(SqliteDataReader r)
    {
        ProcessKey? root = r.IsDBNull(5) || r.IsDBNull(6)
            ? null
            : new ProcessKey(r.GetInt32(5), DbTime.FromDb(r.GetInt64(6)));
        return new Session(
            Guid.Parse(r.GetString(0)),
            r.GetString(1),
            r.GetString(2),
            Enum.Parse<LaunchMethod>(r.GetString(3)),
            r.GetString(4),
            DbTime.FromDb(r.GetInt64(7)),
            root,
            r.IsDBNull(8) ? null : DbTime.FromDb(r.GetInt64(8)),
            Enum.Parse<SessionStatus>(r.GetString(9)),
            r.IsDBNull(10) ? null : r.GetInt32(10));
    }
}

/// <summary>Сколько записано по сессии.</summary>
public sealed record SessionCounts(long Processes, long FileEvents, long RegistryEvents)
{
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"процессов {Processes}, файловых событий {FileEvents}, событий реестра {RegistryEvents}");
}
