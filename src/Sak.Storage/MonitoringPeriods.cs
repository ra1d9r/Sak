using Microsoft.Data.Sqlite;

namespace Sak.Storage;

/// <summary>
/// Периоды наблюдения (FS-05): когда Sak собирал события и в каком режиме. Всё вне
/// периодов — время без наблюдения; история за него не считается полной.
/// </summary>
public sealed class MonitoringPeriods(SakDatabase database)
{
    /// <summary>Начинает период; возвращает его идентификатор.</summary>
    public long Start(string mode, DateTime startedUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO MonitoringPeriods (mode, started) VALUES ($mode, $started) RETURNING id;";
        command.Parameters.AddWithValue("$mode", mode);
        command.Parameters.AddWithValue("$started", DbTime.ToDb(startedUtc));
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Заканчивает период с причиной и числом потерянных событий ETW (п. 4.4).</summary>
    public void End(long id, DateTime endedUtc, string reason, long eventsLost)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE MonitoringPeriods SET ended = $ended, end_reason = $reason, events_lost = $lost WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$ended", DbTime.ToDb(endedUtc));
        command.Parameters.AddWithValue("$reason", reason);
        command.Parameters.AddWithValue("$lost", eventsLost);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Закрывает периоды, оставшиеся открытыми после сбоя: конец — последнее записанное
    /// событие периода или его начало. Вызывается при запуске службы.
    /// </summary>
    public int CloseAbandoned()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE MonitoringPeriods SET
                ended = max(started, coalesce((SELECT max(time) FROM FileEvents WHERE time >= MonitoringPeriods.started), started),
                                     coalesce((SELECT max(time) FROM RegistryEvents WHERE time >= MonitoringPeriods.started), started)),
                end_reason = 'сбой'
            WHERE ended IS NULL;
            """;
        return command.ExecuteNonQuery();
    }

    public IReadOnlyList<MonitoringPeriod> List(DateTime fromUtc)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, mode, started, ended, end_reason, events_lost FROM MonitoringPeriods
            WHERE ended IS NULL OR ended >= $from ORDER BY started;
            """;
        command.Parameters.AddWithValue("$from", DbTime.ToDb(fromUtc));
        using var reader = command.ExecuteReader();
        var periods = new List<MonitoringPeriod>();
        while (reader.Read())
        {
            periods.Add(Read(reader));
        }

        return periods;
    }

    private static MonitoringPeriod Read(SqliteDataReader r) => new(
        r.GetInt64(0),
        r.GetString(1),
        DbTime.FromDb(r.GetInt64(2)),
        r.IsDBNull(3) ? null : DbTime.FromDb(r.GetInt64(3)),
        r.IsDBNull(4) ? null : r.GetString(4),
        r.GetInt64(5));
}

/// <summary>Период наблюдения; <see cref="EndedUtc"/> = <c>null</c> — идёт сейчас.</summary>
public sealed record MonitoringPeriod(long Id, string Mode, DateTime StartedUtc, DateTime? EndedUtc, string? EndReason, long EventsLost);
