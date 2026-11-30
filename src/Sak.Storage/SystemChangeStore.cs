using Sak.Core.SystemState;

namespace Sak.Storage;

/// <summary>Системные изменения сессии (разница снимков «до и после», SYS-05) и пометки о неполноте снимков.</summary>
public sealed class SystemChangeStore(SakDatabase database)
{
    public void Save(Guid sessionId, IReadOnlyList<SystemChange> changes, IEnumerable<string> problems, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(changes);
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO SystemChanges (session_id, time, kind, name, change, before, after, reg_key, reg_value, file_path)
                VALUES ($session, $time, $kind, $name, $change, $before, $after, $reg_key, $reg_value, $file_path);
                """;
            foreach (var c in changes)
            {
                insert.Parameters.Clear();
                insert.Parameters.AddWithValue("$session", sessionId.ToString());
                insert.Parameters.AddWithValue("$time", DbTime.ToDb(nowUtc));
                insert.Parameters.AddWithValue("$kind", c.Item.Kind.ToString());
                insert.Parameters.AddWithValue("$name", c.Item.Name);
                insert.Parameters.AddWithValue("$change", c.Kind.ToString());
                insert.Parameters.AddWithValue("$before", DbTime.Null(c.Before));
                insert.Parameters.AddWithValue("$after", DbTime.Null(c.After));
                insert.Parameters.AddWithValue("$reg_key", DbTime.Null(c.Item.RegistryKey));
                insert.Parameters.AddWithValue("$reg_value", DbTime.Null(c.Item.RegistryValue));
                insert.Parameters.AddWithValue("$file_path", DbTime.Null(c.Item.FilePath));
                insert.ExecuteNonQuery();
            }
        }

        using (var note = connection.CreateCommand())
        {
            note.Transaction = transaction;
            note.CommandText = "INSERT INTO SessionNotes (session_id, time, text) VALUES ($session, $time, $text);";
            foreach (var problem in problems.Distinct())
            {
                note.Parameters.Clear();
                note.Parameters.AddWithValue("$session", sessionId.ToString());
                note.Parameters.AddWithValue("$time", DbTime.ToDb(nowUtc));
                note.Parameters.AddWithValue("$text", problem);
                note.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    public IReadOnlyList<SystemChange> Changes(Guid sessionId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT kind, name, change, before, after, reg_key, reg_value, file_path FROM SystemChanges WHERE session_id = $id ORDER BY id;";
        command.Parameters.AddWithValue("$id", sessionId.ToString());
        using var r = command.ExecuteReader();
        var list = new List<SystemChange>();
        while (r.Read())
        {
            string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            var before = Text(3);
            var after = Text(4);
            var item = new SystemObject(Enum.Parse<SystemObjectKind>(r.GetString(0)), r.GetString(1), after ?? before ?? string.Empty, Text(5), Text(6), Text(7));
            list.Add(new SystemChange(item, Enum.Parse<SystemChangeKind>(r.GetString(2)), before, after));
        }

        return list;
    }

    public IReadOnlyList<string> Notes(Guid sessionId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT text FROM SessionNotes WHERE session_id = $id ORDER BY id;";
        command.Parameters.AddWithValue("$id", sessionId.ToString());
        using var r = command.ExecuteReader();
        var list = new List<string>();
        while (r.Read())
        {
            list.Add(r.GetString(0));
        }

        return list;
    }
}
