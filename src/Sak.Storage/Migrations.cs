namespace Sak.Storage;

/// <summary>
/// Миграции схемы. Номер версии хранится в <c>PRAGMA user_version</c>. Миграция применяется
/// в одной транзакции; уже выпущенные миграции не меняются — только добавляются новые.
/// </summary>
/// <remarks>
/// Время везде — UTC в тиках .NET (INTEGER): точное совпадение с <c>ProcessKey.CreatedUtc</c>
/// без потерь на округлении. Ключ экземпляра процесса — пара (pid, created) (PRC-03).
/// </remarks>
internal static class Migrations
{
    public static readonly IReadOnlyList<Migration> All =
    [
        new(1, """
            CREATE TABLE MonitoringPeriods (
                id           INTEGER PRIMARY KEY,
                mode         TEXT    NOT NULL,
                started      INTEGER NOT NULL,
                ended        INTEGER,
                end_reason   TEXT,
                events_lost  INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE Sessions (
                id              TEXT    PRIMARY KEY,
                program         TEXT    NOT NULL,
                command         TEXT    NOT NULL,
                launch_method   TEXT    NOT NULL,
                working_dir     TEXT    NOT NULL,
                root_pid        INTEGER,
                root_created    INTEGER,
                started         INTEGER NOT NULL,
                ended           INTEGER,
                status          TEXT    NOT NULL,
                exit_code       INTEGER
            );

            CREATE TABLE ProcessInstances (
                id              INTEGER PRIMARY KEY,
                pid             INTEGER NOT NULL,
                created         INTEGER NOT NULL,
                parent_pid      INTEGER,
                parent_created  INTEGER,
                image_path      TEXT,
                command_line    TEXT,
                exited          INTEGER,
                exit_code       INTEGER,
                already_running INTEGER NOT NULL DEFAULT 0,
                session_id      TEXT REFERENCES Sessions(id),
                UNIQUE (pid, created)
            );
            CREATE INDEX ix_processes_session ON ProcessInstances(session_id);

            CREATE TABLE FileEvents (
                id           INTEGER PRIMARY KEY,
                process_id   INTEGER NOT NULL REFERENCES ProcessInstances(id),
                time         INTEGER NOT NULL,
                operation    TEXT    NOT NULL,
                path         TEXT    NOT NULL,
                raw_path     TEXT    NOT NULL,
                new_path     TEXT,
                is_directory INTEGER NOT NULL DEFAULT 0,
                session_id   TEXT REFERENCES Sessions(id)
            );
            CREATE INDEX ix_file_events_session ON FileEvents(session_id, time);
            CREATE INDEX ix_file_events_path ON FileEvents(path);

            CREATE TABLE RegistryEvents (
                id           INTEGER PRIMARY KEY,
                process_id   INTEGER NOT NULL REFERENCES ProcessInstances(id),
                time         INTEGER NOT NULL,
                operation    TEXT    NOT NULL,
                key_path     TEXT    NOT NULL,
                raw_key_path TEXT    NOT NULL,
                value_name   TEXT,
                container    TEXT,
                session_id   TEXT REFERENCES Sessions(id)
            );
            CREATE INDEX ix_registry_events_session ON RegistryEvents(session_id, time);
            """),
        new(2, """
            -- Каталог приложений (CAT-04, COR-06): одна строка на ключ идентичности.
            CREATE TABLE Applications (
                id                INTEGER PRIMARY KEY,
                source            TEXT    NOT NULL,
                source_id         TEXT    NOT NULL,
                install_key       TEXT    NOT NULL DEFAULT '',
                name              TEXT    NOT NULL,
                publisher         TEXT,
                version           TEXT,
                install_location  TEXT,
                uninstall_command TEXT,
                first_seen        INTEGER NOT NULL,
                last_seen         INTEGER NOT NULL,
                missing_since     INTEGER,
                path_missing      INTEGER NOT NULL DEFAULT 0,
                UNIQUE (source, source_id, install_key)
            );
            """),
        new(3, """
            -- Сводки шумных папок (FS-04): вместо отдельных событий. session_id '' — вне сессий.
            CREATE TABLE FileAggregates (
                id         INTEGER PRIMARY KEY,
                folder     TEXT    NOT NULL,
                process_id INTEGER NOT NULL REFERENCES ProcessInstances(id),
                session_id TEXT    NOT NULL DEFAULT '',
                files      INTEGER NOT NULL DEFAULT 0,
                creates    INTEGER NOT NULL DEFAULT 0,
                writes     INTEGER NOT NULL DEFAULT 0,
                renames    INTEGER NOT NULL DEFAULT 0,
                deletes    INTEGER NOT NULL DEFAULT 0,
                first      INTEGER NOT NULL,
                last       INTEGER NOT NULL,
                UNIQUE (folder, process_id, session_id)
            );
            CREATE INDEX ix_file_aggregates_session ON FileAggregates(session_id);

            -- Намерения агентов (AGT-04): инструмент или команда, параметры, время.
            CREATE TABLE Intents (
                id         INTEGER PRIMARY KEY,
                session_id TEXT REFERENCES Sessions(id),
                time       INTEGER NOT NULL,
                agent      TEXT    NOT NULL,
                tool       TEXT    NOT NULL,
                summary    TEXT    NOT NULL,
                phase      TEXT    NOT NULL,
                details    TEXT
            );
            CREATE INDEX ix_intents_session ON Intents(session_id, time);
            """),
        new(4, """
            -- Системные изменения сессии: разница снимков «до и после» (SYS-02, SYS-04, SYS-05).
            CREATE TABLE SystemChanges (
                id         INTEGER PRIMARY KEY,
                session_id TEXT    NOT NULL REFERENCES Sessions(id),
                time       INTEGER NOT NULL,
                kind       TEXT    NOT NULL,
                name       TEXT    NOT NULL,
                change     TEXT    NOT NULL,
                before     TEXT,
                after      TEXT,
                reg_key    TEXT,
                reg_value  TEXT,
                file_path  TEXT
            );
            CREATE INDEX ix_system_changes_session ON SystemChanges(session_id);

            -- Пометки к сессии: что не удалось прочитать, почему отчёт неполный (UI-06).
            CREATE TABLE SessionNotes (
                id         INTEGER PRIMARY KEY,
                session_id TEXT    NOT NULL REFERENCES Sessions(id),
                time       INTEGER NOT NULL,
                text       TEXT    NOT NULL
            );
            """),
        new(5, """
            -- Решение Sak по действию агента: NULL — разрешено, иначе «blocked: правило: причина» (AGT-13).
            ALTER TABLE Intents ADD COLUMN decision TEXT;
            """),
    ];

    public static int Latest => All[^1].Version;
}

internal sealed record Migration(int Version, string Sql);
