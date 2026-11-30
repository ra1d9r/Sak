using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sak.Core.Ipc;

/// <summary>
/// Протокол канала службы (п. 4.6 ТЗ): одна строка JSON — запрос, одна строка — ответ.
/// Канал доступен только пользователю-владельцу, SYSTEM и администраторам.
/// </summary>
public static class ServiceProtocol
{
    /// <summary>Имя named pipe службы.</summary>
    public const string PipeName = "Sak.Service";

    /// <summary>Имя службы Windows.</summary>
    public const string ServiceName = "Sak";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>Запрос к службе.</summary>
/// <param name="Command">Команда: <c>status</c>, <c>monitor</c>, …</param>
/// <param name="Args">Аргументы команды.</param>
public sealed record ServiceRequest(string Command, JsonElement? Args = null);

/// <summary>Ответ службы.</summary>
public sealed record ServiceResponse(bool Ok, string? Error = null, JsonElement? Data = null)
{
    public static ServiceResponse Success<T>(T data) =>
        new(true, Data: JsonSerializer.SerializeToElement(data, ServiceProtocol.Json));

    public static ServiceResponse Success() => new(true);

    public static ServiceResponse Failure(string error) => new(false, error);

    public T Read<T>() => Data is { } data
        ? data.Deserialize<T>(ServiceProtocol.Json) ?? throw new InvalidDataException("Пустой ответ службы.")
        : throw new InvalidDataException(Error ?? "Служба не вернула данных.");
}

/// <summary>
/// Режим наблюдения (MOD-01, MOD-02). Без сессий в режиме <see cref="Sessions"/> сбор не идёт —
/// это «ручная проверка»: каталог и снимки работают, события не собираются. Пауза — отдельный флаг.
/// </summary>
public enum MonitoringMode
{
    /// <summary>События собираются только пока идёт сессия наблюдения. По умолчанию (MOD-01).</summary>
    Sessions,

    /// <summary>Постоянное наблюдение — только по явному включению (MOD-01).</summary>
    Continuous,
}

/// <summary>Состояние службы (UI-01, команда <c>status</c>).</summary>
/// <param name="Mode">Что включено: постоянное наблюдение или только сессии.</param>
/// <param name="Paused">Пауза: сбор остановлен, данные доступны (MOD-03).</param>
/// <param name="Collecting">ETW-сессия сейчас собирает события.</param>
public sealed record ServiceStatus(
    string Version,
    DateTime StartedUtc,
    MonitoringMode Mode,
    bool Paused,
    bool Collecting,
    int ActiveSessions,
    DateTime? CollectingSinceUtc,
    long EventsWritten,
    long EventsDropped,
    long EventsLost,
    string DatabasePath,
    long DatabaseBytes = 0);

/// <summary>Аргументы команды <c>monitor</c>: <c>continuous</c>, <c>sessions</c>, <c>pause</c>, <c>resume</c>.</summary>
public sealed record MonitorArgs(string Action);

/// <summary>
/// Аргументы <c>session.start</c>: корневой процесс уже создан приостановленным (AGT-01),
/// служба начинает сессию и включает сбор до того, как процесс продолжит работу.
/// </summary>
public sealed record SessionStartArgs(
    string Program,
    string Command,
    Sessions.LaunchMethod LaunchMethod,
    string WorkingDirectory,
    Processes.ProcessKey Root,
    string? RootImagePath);

/// <summary>Аргументы <c>session.get</c>.</summary>
public sealed record SessionIdArgs(Guid Id);

/// <summary>Сессия и сколько по ней записано.</summary>
public sealed record SessionInfo(Sessions.Session Session, long Processes, long FileEvents, long RegistryEvents);

/// <summary>
/// Ответ <c>processes</c>: работающие процессы из таблицы сборщика (UI-03). Пока сбор не идёт,
/// <see cref="Collecting"/> = <c>false</c> и список пуст — окно делает свой снимок.
/// </summary>
public sealed record ProcessList(bool Collecting, IReadOnlyList<LiveProcess> Processes);

/// <summary>Работающий процесс глазами службы: время, путь и командная строка известны и без прав у окна.</summary>
public sealed record LiveProcess(Processes.ProcessKey Key, int? ParentPid, string? ImagePath, string? CommandLine, Guid? SessionId);

/// <summary>
/// Приложение каталога для <c>catalog.store</c>. Каталог сканирует окно (HKCU и пакеты MSIX
/// принадлежат пользователю, а не службе), служба хранит его по ключу идентичности (COR-06).
/// </summary>
/// <param name="InstallKey">Путь установки из ключа идентичности; пустая строка, если его нет.</param>
/// <param name="PathExists">Папка установки существует; <c>null</c>, если папка не указана.</param>
public sealed record CatalogEntry(
    string Source,
    string SourceId,
    string InstallKey,
    string Name,
    string? Publisher,
    string? Version,
    string? InstallLocation,
    string? UninstallCommand,
    bool? PathExists);

/// <summary>Аргументы <c>catalog.store</c>.</summary>
public sealed record CatalogStoreArgs(IReadOnlyList<CatalogEntry> Apps);

/// <summary>
/// Итог повторного сканирования (CAT-04): что появилось, обновилось, исчезло, у кого пропала папка.
/// </summary>
public sealed record CatalogUpdate(
    int Total,
    int Added,
    int VersionChanged,
    int Returned,
    int Disappeared,
    int PathMissing,
    bool FirstScan,
    IReadOnlyList<string> AddedNames,
    IReadOnlyList<string> DisappearedNames);

/// <summary>Аргументы <c>periods.list</c>.</summary>
public sealed record PeriodsArgs(DateTime FromUtc);

/// <summary>Период наблюдения для окна (FS-05).</summary>
public sealed record PeriodInfo(string Mode, DateTime StartedUtc, DateTime? EndedUtc, string? EndReason, long EventsLost);

/// <summary>
/// Аргументы <c>intent.add</c> (AGT-04): намерение агента из хука. Сессия определяется по
/// цепочке предков процесса хука (первый предок из сессии), иначе — по рабочему каталогу.
/// </summary>
/// <param name="Phase">pre — перед инструментом, post — после, prompt — запрос пользователя.</param>
/// <param name="Ancestors">Предки процесса хука от ближайшего: оболочка, агент, …</param>
public sealed record IntentArgs(
    DateTime TimeUtc,
    string Agent,
    string Phase,
    string Tool,
    string Summary,
    string? Details,
    string? WorkingDirectory,
    IReadOnlyList<Processes.ProcessKey> Ancestors,
    string? Decision = null);

/// <summary>Ответ <c>intent.add</c>: к какой сессии отнесено намерение; <c>null</c> — ни к какой.</summary>
public sealed record IntentResult(Guid? SessionId);

/// <summary>Ответ <c>alerts.active</c>: срабатывания правил чувствительных зон в идущих сессиях (AGT-06).</summary>
public sealed record SessionAlerts(Guid SessionId, string Command, IReadOnlyList<Correlation.SensitiveAlert> Alerts);
