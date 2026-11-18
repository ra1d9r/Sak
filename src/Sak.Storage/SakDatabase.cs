using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Sak.Storage;

/// <summary>
/// База данных Sak (SQLite, п. 4.11 ТЗ): открытие, режим WAL, миграции с резервной копией (п. 4.4).
/// </summary>
/// <remarks>
/// Каждое обращение открывает своё соединение (<see cref="Open"/>): соединения SQLite
/// дёшевы, а пул Microsoft.Data.Sqlite их переиспользует. Режим WAL позволяет читать
/// (окно, CLI) во время пакетной записи службы и сохраняет записанное до сбоя.
/// </remarks>
public sealed class SakDatabase
{
    private readonly string _connectionString;

    private SakDatabase(string path)
    {
        FilePath = path;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
    }

    public string FilePath { get; }

    /// <summary>Версия схемы после открытия.</summary>
    public int SchemaVersion { get; private set; }

    /// <summary>Резервная копия, сделанная перед миграцией при открытии; <c>null</c>, если миграции не было.</summary>
    public string? LastBackupPath { get; private set; }

    /// <summary>
    /// Открывает базу, создавая файл и папку при необходимости, и доводит схему до текущей версии.
    /// Перед изменением схемы непустой базы делается резервная копия рядом с файлом.
    /// </summary>
    public static SakDatabase Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var database = new SakDatabase(path);
        using (var connection = database.Open())
        {
            using var wal = connection.CreateCommand();
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            wal.ExecuteNonQuery();
        }

        database.Migrate();
        return database;
    }

    /// <summary>Новое открытое соединение с настройками Sak.</summary>
    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragmas = connection.CreateCommand();
        pragmas.CommandText = "PRAGMA foreign_keys = ON; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;";
        pragmas.ExecuteNonQuery();
        return connection;
    }

    private void Migrate()
    {
        using var connection = Open();
        var version = UserVersion(connection);
        if (version > Migrations.Latest)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"Схема базы {FilePath} новее программы: версия {version}, программа знает до {Migrations.Latest}."));
        }

        if (version < Migrations.Latest && version > 0)
        {
            LastBackupPath = Backup(connection, version);
        }

        foreach (var migration in Migrations.All.Where(m => m.Version > version))
        {
            using var transaction = connection.BeginTransaction();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = migration.Sql;
                command.ExecuteNonQuery();
            }

            using (var setVersion = connection.CreateCommand())
            {
                setVersion.Transaction = transaction;

                // PRAGMA не принимает параметры; номер версии — константа из кода, не ввод.
#pragma warning disable CA2100
                setVersion.CommandText = string.Create(CultureInfo.InvariantCulture, $"PRAGMA user_version = {migration.Version};");
#pragma warning restore CA2100
                setVersion.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        SchemaVersion = UserVersion(connection);
    }

    private string Backup(SqliteConnection connection, int version)
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var backupPath = string.Create(CultureInfo.InvariantCulture, $"{FilePath}.v{version}-{stamp}.bak");
        using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backupPath, Pooling = false }.ToString());
        backup.Open();
        connection.BackupDatabase(backup);
        return backupPath;
    }

    private static int UserVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
