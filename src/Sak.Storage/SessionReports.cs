using Microsoft.Data.Sqlite;
using Sak.Core.Correlation;
using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Storage;

/// <summary>
/// Разбор сессии из базы (AGT-07, UI-03): процессы с привязкой к приложениям (PRC-06),
/// изменения файлов и реестра по зонам и классам (COR-01…03), сводки шумных папок (FS-04),
/// намерения агента (AGT-04), потери событий за время сессии (п. 4.4).
/// </summary>
public sealed class SessionReports(SakDatabase database)
{
    public SessionReport? Build(Guid id)
    {
        if (new SessionStore(database).Get(id) is not { } session)
        {
            return null;
        }

        using var connection = database.Open();
        var sid = id.ToString();
        var matcher = new ProcessAppMatcher(Apps(connection));

        var processes = Read(connection, """
            SELECT pid, created, parent_pid, parent_created, image_path, command_line, exited, exit_code
            FROM ProcessInstances WHERE session_id = $id ORDER BY created;
            """, sid, r =>
            {
                ProcessKey? parent = r.IsDBNull(2) || r.IsDBNull(3) ? null : new ProcessKey(r.GetInt32(2), DbTime.FromDb(r.GetInt64(3)));
                var image = r.IsDBNull(4) ? null : r.GetString(4);
                return new ReportProcess(
                    new ProcessKey(r.GetInt32(0), DbTime.FromDb(r.GetInt64(1))),
                    parent,
                    image,
                    r.IsDBNull(5) ? null : r.GetString(5),
                    r.IsDBNull(6) ? null : DbTime.FromDb(r.GetInt64(6)),
                    r.IsDBNull(7) ? null : r.GetInt32(7),
                    matcher.Match(image));
            });

        var fileEvents = Read(connection, """
            SELECT f.time, p.pid, p.created, f.operation, f.path, f.new_path, f.is_directory
            FROM FileEvents f JOIN ProcessInstances p ON p.id = f.process_id WHERE f.session_id = $id;
            """, sid, r => new ObservedFileEvent(
                DbTime.FromDb(r.GetInt64(0)),
                new ProcessKey(r.GetInt32(1), DbTime.FromDb(r.GetInt64(2))),
                Enum.Parse<FileOperation>(r.GetString(3)),
                r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.GetInt64(6) != 0));

        var rawRegistryEvents = Read(connection, """
            SELECT g.time, p.pid, p.created, g.operation, g.key_path, g.value_name
            FROM RegistryEvents g JOIN ProcessInstances p ON p.id = g.process_id WHERE g.session_id = $id;
            """, sid, r => new ObservedRegistryEvent(
                DbTime.FromDb(r.GetInt64(0)),
                new ProcessKey(r.GetInt32(1), DbTime.FromDb(r.GetInt64(2))),
                Enum.Parse<RegistryOperation>(r.GetString(3)),
                r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5)));

        // Безымянные ключи (D-007) получают имя из снимка системы по имени значения.
        var systemStore = new SystemChangeStore(database);
        var snapshotChanges = systemStore.Changes(id);
        var registryEvents = SystemChangeCorrelator.ResolveUnnamedKeys(rawRegistryEvents, snapshotChanges);
        var zones = new ChangeZones(session.WorkingDirectory);
        var files = ChangeCorrelator.Files(fileEvents, zones);
        var noisy = Read(connection, """
            SELECT a.folder, a.files, a.creates, a.writes, a.renames, a.deletes, a.first, a.last, p.image_path, p.pid, p.created
            FROM FileAggregates a JOIN ProcessInstances p ON p.id = a.process_id WHERE a.session_id = $id;
            """, sid, r => (
                Key: new ProcessKey(r.GetInt32(9), DbTime.FromDb(r.GetInt64(10))),
                Folder: r.GetString(0),
                Files: r.GetInt64(1),
                Creates: r.GetInt64(2),
                Writes: r.GetInt64(3),
                Renames: r.GetInt64(4),
                Deletes: r.GetInt64(5),
                First: DbTime.FromDb(r.GetInt64(6)),
                Last: DbTime.FromDb(r.GetInt64(7)),
                Process: r.IsDBNull(8) ? "?" : Path.GetFileName(r.GetString(8))))
            .ToList();
        var noisyTouches = noisy.Select(a => (a.Folder, a.Key, a.First)).ToList();
        var noisySummaries = noisy
            .GroupBy(a => a.Folder, StringComparer.OrdinalIgnoreCase)
            .Select(g => new NoisyFolderSummary(
                g.Key,
                zones.OfFile(g.Key),
                g.Sum(a => a.Files),
                g.Sum(a => a.Creates),
                g.Sum(a => a.Writes),
                g.Sum(a => a.Renames),
                g.Sum(a => a.Deletes),
                [.. g.Select(a => a.Process).Distinct(StringComparer.OrdinalIgnoreCase)],
                g.Min(a => a.First),
                g.Max(a => a.Last)))
            .OrderByDescending(n => n.Files)
            .ToList();

        var intents = Read(connection, """
            SELECT time, agent, tool, summary, phase, details, decision FROM Intents WHERE session_id = $id ORDER BY time;
            """, sid, r => new AgentIntent(
                DbTime.FromDb(r.GetInt64(0)),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6)));

        var systemChanges = SystemChangeCorrelator.Attribute(snapshotChanges, fileEvents, registryEvents, noisyTouches);
        var report = new SessionReport(
            session,
            processes,
            [.. files.Where(f => f.Kind != FileChangeKind.Temporary)],
            [.. files.Where(f => f.Kind == FileChangeKind.Temporary)],
            ChangeCorrelator.Registry(registryEvents),
            noisySummaries,
            intents,
            EventsLost(connection, session.StartedUtc, session.EndedUtc ?? DateTime.UtcNow))
        {
            SystemChanges = systemChanges,
            Notes = systemStore.Notes(id),
        };
        return report with { Declared = IntentMatcher.Match(report), Alerts = SensitiveRules.Evaluate(report) };
    }

    private static List<AppRef> Apps(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, install_location, source FROM Applications WHERE missing_since IS NULL;";
        using var reader = command.ExecuteReader();
        var apps = new List<AppRef>();
        while (reader.Read())
        {
            apps.Add(new AppRef(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2) == "Msix"));
        }

        return apps;
    }

    private static long EventsLost(SqliteConnection connection, DateTime fromUtc, DateTime toUtc)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT coalesce(sum(events_lost), 0) FROM MonitoringPeriods
            WHERE started <= $to AND (ended IS NULL OR ended >= $from);
            """;
        command.Parameters.AddWithValue("$from", DbTime.ToDb(fromUtc));
        command.Parameters.AddWithValue("$to", DbTime.ToDb(toUtc));
        return (long)command.ExecuteScalar()!;
    }

    private static List<T> Read<T>(SqliteConnection connection, string sql, string sessionId, Func<SqliteDataReader, T> map)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", sessionId);
        using var reader = command.ExecuteReader();
        var list = new List<T>();
        while (reader.Read())
        {
            list.Add(map(reader));
        }

        return list;
    }
}
