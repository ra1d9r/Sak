using Sak.Core.Ipc;

namespace Sak.Storage;

/// <summary>
/// Каталог приложений в базе (CAT-04, COR-06): повторное сканирование обновляет записи по ключу
/// идентичности, не создавая дублей, и отмечает приложения, исчезнувшие из каталога, и
/// приложения, у которых пропала папка установки.
/// </summary>
public sealed class CatalogStore(SakDatabase database)
{
    private const int NamesLimit = 20;

    public CatalogUpdate Apply(IReadOnlyList<CatalogEntry> apps, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(apps);
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();

        var existing = new Dictionary<(string, string, string), (long Id, string? Version, bool Missing)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT id, source, source_id, install_key, version, missing_since FROM Applications;";
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                existing[(reader.GetString(1), reader.GetString(2), reader.GetString(3))] =
                    (reader.GetInt64(0), reader.IsDBNull(4) ? null : reader.GetString(4), !reader.IsDBNull(5));
            }
        }

        var firstScan = existing.Count == 0;
        int added = 0, versionChanged = 0, returned = 0, pathMissing = 0;
        var addedNames = new List<string>();
        var seen = new HashSet<long>();

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO Applications (source, source_id, install_key, name, publisher, version, install_location, uninstall_command, first_seen, last_seen, path_missing)
            VALUES ($source, $source_id, $install_key, $name, $publisher, $version, $location, $uninstall, $now, $now, $path_missing)
            ON CONFLICT (source, source_id, install_key) DO UPDATE SET
                name = excluded.name, publisher = excluded.publisher, version = excluded.version,
                install_location = excluded.install_location, uninstall_command = excluded.uninstall_command,
                last_seen = excluded.last_seen, missing_since = NULL, path_missing = excluded.path_missing
            RETURNING id;
            """;
        foreach (var app in apps)
        {
            var key = (app.Source, app.SourceId, app.InstallKey);
            if (existing.TryGetValue(key, out var old))
            {
                versionChanged += old.Version != app.Version ? 1 : 0;
                returned += old.Missing ? 1 : 0;
            }
            else if (addedNames.Count < NamesLimit)
            {
                addedNames.Add(app.Name);
            }

            insert.Parameters.Clear();
            insert.Parameters.AddWithValue("$source", app.Source);
            insert.Parameters.AddWithValue("$source_id", app.SourceId);
            insert.Parameters.AddWithValue("$install_key", app.InstallKey);
            insert.Parameters.AddWithValue("$name", app.Name);
            insert.Parameters.AddWithValue("$publisher", DbTime.Null(app.Publisher));
            insert.Parameters.AddWithValue("$version", DbTime.Null(app.Version));
            insert.Parameters.AddWithValue("$location", DbTime.Null(app.InstallLocation));
            insert.Parameters.AddWithValue("$uninstall", DbTime.Null(app.UninstallCommand));
            insert.Parameters.AddWithValue("$now", DbTime.ToDb(nowUtc));
            insert.Parameters.AddWithValue("$path_missing", app.PathExists == false ? 1 : 0);
            var id = (long)insert.ExecuteScalar()!;
            if (!existing.ContainsKey(key) && seen.Add(id))
            {
                added++;
            }

            seen.Add(id);
            pathMissing += app.PathExists == false ? 1 : 0;
        }

        // Не найденные в этом сканировании и ещё не отмеченные — исчезли.
        var disappearedNames = new List<string>();
        var disappeared = 0;
        using (var gone = connection.CreateCommand())
        {
            gone.Transaction = transaction;
            gone.CommandText = "SELECT id, name FROM Applications WHERE missing_since IS NULL;";
            var ids = new List<long>();
            using (var reader = gone.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (!seen.Contains(reader.GetInt64(0)))
                    {
                        ids.Add(reader.GetInt64(0));
                        if (disappearedNames.Count < NamesLimit)
                        {
                            disappearedNames.Add(reader.GetString(1));
                        }
                    }
                }
            }

            using var mark = connection.CreateCommand();
            mark.Transaction = transaction;
            mark.CommandText = "UPDATE Applications SET missing_since = $now WHERE id = $id;";
            mark.Parameters.AddWithValue("$now", DbTime.ToDb(nowUtc));
            var idParameter = mark.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Integer);
            foreach (var id in ids)
            {
                idParameter.Value = id;
                mark.ExecuteNonQuery();
            }

            disappeared = ids.Count;
        }

        transaction.Commit();
        return new CatalogUpdate(
            seen.Count,
            firstScan ? 0 : added,
            versionChanged,
            returned,
            disappeared,
            pathMissing,
            firstScan,
            firstScan ? [] : addedNames,
            disappearedNames);
    }

    /// <summary>Сколько записей в каталоге и сколько из них исчезли.</summary>
    public (long Total, long Missing) Count()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*), count(missing_since) FROM Applications;";
        using var reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt64(1));
    }
}
