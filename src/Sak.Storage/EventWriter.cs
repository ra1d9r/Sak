using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Storage;

/// <summary>
/// Пакетная запись событий в базу (п. 4.11 ТЗ). Принимает события из потока сборщика
/// без ожидания диска и пишет их своим потоком пакетами — одна транзакция на пакет.
/// </summary>
/// <remarks>
/// <para>
/// Очередь ограничена <c>capacity</c>: если диск не успевает, лишние события отбрасываются
/// и считаются в <see cref="Dropped"/> — поток сборщика не блокируется, иначе ETW терял бы события.
/// </para>
/// <para>
/// Ошибка записи пакета не останавливает запись (п. 4.4): пакет считается в <see cref="FailedBatches"/>,
/// причина передаётся в <c>onError</c>.
/// </para>
/// </remarks>
public sealed class EventWriter : IEventSink, IAsyncDisposable
{
    private const int MaxBatch = 5_000;

    private readonly SakDatabase _database;
    private readonly Channel<StoredEvent> _queue;
    private readonly Action<Exception>? _onError;
    private readonly Dictionary<ProcessKey, long> _processIds = [];
    private readonly Task _loop;
    private long _written;
    private long _dropped;
    private long _batches;
    private long _failedBatches;

    public EventWriter(SakDatabase database, int capacity = 200_000, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
        _onError = onError;
        _queue = Channel.CreateBounded<StoredEvent>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            // Wait: TryWrite при полной очереди возвращает false (DropWrite молча отбросил бы и вернул true).
            FullMode = BoundedChannelFullMode.Wait,
        });
        _loop = Task.Run(RunAsync);
    }

    /// <summary>Записано событий.</summary>
    public long Written => Interlocked.Read(ref _written);

    /// <summary>Отброшено: очередь была полна.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    public long Batches => Interlocked.Read(ref _batches);

    public long FailedBatches => Interlocked.Read(ref _failedBatches);

    public void Publish(SystemEvent systemEvent) => Publish(systemEvent, null);

    /// <param name="sessionId">Сессия, к которой относится событие; <c>null</c> — вне сессий.</param>
    public void Publish(SystemEvent systemEvent, Guid? sessionId)
    {
        ArgumentNullException.ThrowIfNull(systemEvent);
        if (!_queue.Writer.TryWrite(new StoredEvent(systemEvent, sessionId)))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    /// <summary>Дописывает очередь и останавливает запись.</summary>
    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        await _loop.ConfigureAwait(false);
    }

    private async Task RunAsync()
    {
        var batch = new List<StoredEvent>(MaxBatch);
        while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (batch.Count < MaxBatch && _queue.Reader.TryRead(out var item))
            {
                batch.Add(item);
            }

            try
            {
                WriteBatch(batch);
                Interlocked.Add(ref _written, batch.Count);
                Interlocked.Increment(ref _batches);
            }
            catch (Exception e) when (e is SqliteException or InvalidOperationException or IOException)
            {
                // Кэш мог разойтись с базой после отката транзакции.
                _processIds.Clear();
                Interlocked.Increment(ref _failedBatches);
                _onError?.Invoke(e);
            }

            batch.Clear();
        }
    }

    private void WriteBatch(List<StoredEvent> batch)
    {
        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        using var commands = new BatchCommands(connection, transaction);
        var added = new List<ProcessKey>();
        try
        {
            foreach (var (systemEvent, sessionId) in batch)
            {
                switch (systemEvent)
                {
                    case ProcessStartedEvent started:
                        Remember(started.Instance.Key, commands.UpsertProcess(started.Instance, started.AlreadyRunning, sessionId), added);
                        break;
                    case ProcessStoppedEvent stopped:
                        Remember(stopped.Instance.Key, commands.UpsertProcess(stopped.Instance, alreadyRunning: false, sessionId), added);
                        break;
                    case FileEvent file:
                        commands.InsertFile(file, ProcessId(file.Process, sessionId, commands, added), sessionId);
                        break;
                    case RegistryEvent registry:
                        commands.InsertRegistry(registry, ProcessId(registry.Process, sessionId, commands, added), sessionId);
                        break;
                }
            }

            transaction.Commit();
        }
        catch
        {
            foreach (var key in added)
            {
                _processIds.Remove(key);
            }

            throw;
        }
    }

    private long ProcessId(ProcessKey key, Guid? sessionId, BatchCommands commands, List<ProcessKey> added)
    {
        if (_processIds.TryGetValue(key, out var id))
        {
            return id;
        }

        // Событие процесса, запуск которого не записан (например, отброшен при переполнении очереди).
        id = commands.UpsertProcess(new ProcessInstance(key, null, null, null), alreadyRunning: false, sessionId);
        Remember(key, id, added);
        return id;
    }

    private void Remember(ProcessKey key, long id, List<ProcessKey> added)
    {
        if (_processIds.TryAdd(key, id))
        {
            added.Add(key);
        }
    }

    private readonly record struct StoredEvent(SystemEvent Event, Guid? SessionId);

    /// <summary>Подготовленные команды пакета.</summary>
    private sealed class BatchCommands : IDisposable
    {
        private readonly SqliteCommand _process;
        private readonly SqliteCommand _file;
        private readonly SqliteCommand _registry;

        public BatchCommands(SqliteConnection connection, SqliteTransaction transaction)
        {
            _process = Create(connection, transaction, """
                INSERT INTO ProcessInstances (pid, created, parent_pid, parent_created, image_path, command_line, exited, exit_code, already_running, session_id)
                VALUES ($pid, $created, $parent_pid, $parent_created, $image_path, $command_line, $exited, $exit_code, $already_running, $session)
                ON CONFLICT (pid, created) DO UPDATE SET
                    parent_pid     = coalesce(excluded.parent_pid, parent_pid),
                    parent_created = coalesce(excluded.parent_created, parent_created),
                    image_path     = coalesce(excluded.image_path, image_path),
                    command_line   = coalesce(excluded.command_line, command_line),
                    exited         = coalesce(excluded.exited, exited),
                    exit_code      = coalesce(excluded.exit_code, exit_code),
                    session_id     = coalesce(session_id, excluded.session_id)
                RETURNING id;
                """,
                "$pid", "$created", "$parent_pid", "$parent_created", "$image_path", "$command_line", "$exited", "$exit_code", "$already_running", "$session");
            _file = Create(connection, transaction, """
                INSERT INTO FileEvents (process_id, time, operation, path, raw_path, new_path, is_directory, session_id)
                VALUES ($process, $time, $operation, $path, $raw_path, $new_path, $is_directory, $session);
                """,
                "$process", "$time", "$operation", "$path", "$raw_path", "$new_path", "$is_directory", "$session");
            _registry = Create(connection, transaction, """
                INSERT INTO RegistryEvents (process_id, time, operation, key_path, raw_key_path, value_name, container, session_id)
                VALUES ($process, $time, $operation, $key_path, $raw_key_path, $value_name, $container, $session);
                """,
                "$process", "$time", "$operation", "$key_path", "$raw_key_path", "$value_name", "$container", "$session");
        }

        public long UpsertProcess(ProcessInstance instance, bool alreadyRunning, Guid? sessionId)
        {
            var p = _process.Parameters;
            p["$pid"].Value = instance.Pid;
            p["$created"].Value = DbTime.ToDb(instance.CreatedUtc);
            p["$parent_pid"].Value = DbTime.Null(instance.ParentKey?.Pid ?? instance.ParentPid);
            p["$parent_created"].Value = instance.ParentKey is { } parent ? DbTime.ToDb(parent.CreatedUtc) : DBNull.Value;
            p["$image_path"].Value = DbTime.Null(instance.ImagePath);
            p["$command_line"].Value = DbTime.Null(instance.CommandLine);
            p["$exited"].Value = DbTime.ToDb(instance.ExitedUtc);
            p["$exit_code"].Value = DbTime.Null(instance.ExitCode);
            p["$already_running"].Value = alreadyRunning ? 1 : 0;
            p["$session"].Value = DbTime.Null(sessionId?.ToString());
            return (long)_process.ExecuteScalar()!;
        }

        public void InsertFile(FileEvent file, long processId, Guid? sessionId)
        {
            var p = _file.Parameters;
            p["$process"].Value = processId;
            p["$time"].Value = DbTime.ToDb(file.TimestampUtc);
            p["$operation"].Value = file.Operation.ToString();
            p["$path"].Value = file.Path;
            p["$raw_path"].Value = file.RawPath;
            p["$new_path"].Value = DbTime.Null(file.NewPath);
            p["$is_directory"].Value = file.IsDirectory ? 1 : 0;
            p["$session"].Value = DbTime.Null(sessionId?.ToString());
            _file.ExecuteNonQuery();
        }

        public void InsertRegistry(RegistryEvent registry, long processId, Guid? sessionId)
        {
            var p = _registry.Parameters;
            p["$process"].Value = processId;
            p["$time"].Value = DbTime.ToDb(registry.TimestampUtc);
            p["$operation"].Value = registry.Operation.ToString();
            p["$key_path"].Value = registry.KeyPath;
            p["$raw_key_path"].Value = registry.RawKeyPath;
            p["$value_name"].Value = DbTime.Null(registry.ValueName);
            p["$container"].Value = DbTime.Null(registry.Container);
            p["$session"].Value = DbTime.Null(sessionId?.ToString());
            _registry.ExecuteNonQuery();
        }

        public void Dispose()
        {
            _process.Dispose();
            _file.Dispose();
            _registry.Dispose();
        }

        private static SqliteCommand Create(SqliteConnection connection, SqliteTransaction transaction, string sql, params string[] parameters)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var name in parameters)
            {
                command.Parameters.Add(new SqliteParameter(name, DBNull.Value));
            }

            command.Prepare();
            return command;
        }
    }
}
