using Sak.Core.Processes;

namespace Sak.Core.Events;

/// <summary>
/// Базовый тип события, полученного от системы.
/// </summary>
/// <param name="TimestampUtc">Время события (UTC).</param>
/// <param name="Process">Экземпляр процесса, который выполнил действие.</param>
public abstract record SystemEvent(DateTime TimestampUtc, ProcessKey Process);

/// <summary>Запуск процесса.</summary>
/// <param name="AlreadyRunning">
/// Процесс работал до начала наблюдения и обнаружен при перечислении (rundown), а не в момент запуска.
/// </param>
public sealed record ProcessStartedEvent(DateTime TimestampUtc, ProcessInstance Instance, bool AlreadyRunning = false)
    : SystemEvent(TimestampUtc, Instance.Key);

/// <summary>Завершение процесса.</summary>
/// <param name="Instance">Завершённый экземпляр с заполненными временем и кодом завершения.</param>
public sealed record ProcessStoppedEvent(DateTime TimestampUtc, ProcessInstance Instance)
    : SystemEvent(TimestampUtc, Instance.Key);

/// <summary>Операция с файлом (ТЗ, FS-01).</summary>
/// <param name="Path">Нормализованный путь (<c>C:\…</c>).</param>
/// <param name="RawPath">Путь в исходном виде, как его отдал источник (<c>\Device\HarddiskVolume3\…</c>).</param>
/// <param name="NewPath">Новый нормализованный путь для переименования; <c>null</c>, если источник его не сообщает.</param>
/// <param name="IsDirectory">Операция с папкой, а не с файлом.</param>
public sealed record FileEvent(
    DateTime TimestampUtc,
    ProcessKey Process,
    FileOperation Operation,
    string Path,
    string RawPath,
    string? NewPath = null,
    bool IsDirectory = false)
    : SystemEvent(TimestampUtc, Process);

/// <summary>Операция с реестром (ТЗ, SYS-01).</summary>
/// <param name="KeyPath">Нормализованный путь ключа (<c>HKLM\…</c>, <c>HKCU\…</c>).</param>
/// <param name="RawKeyPath">Путь в исходном виде (<c>\REGISTRY\MACHINE\…</c>).</param>
/// <param name="ValueName">Имя значения для операций со значениями; иначе <c>null</c>.</param>
/// <param name="Container">
/// Идентификатор контейнера приложения MSIX, если ключ лежит в собственном реестре контейнера,
/// а не в настоящем разделе (<see cref="KeyPath"/> тогда — путь так, как его видит приложение); иначе <c>null</c>.
/// </param>
public sealed record RegistryEvent(
    DateTime TimestampUtc,
    ProcessKey Process,
    RegistryOperation Operation,
    string KeyPath,
    string RawKeyPath,
    string? ValueName = null,
    string? Container = null)
    : SystemEvent(TimestampUtc, Process);

public enum FileOperation
{
    Create,
    Write,
    Rename,
    Delete,
}

public enum RegistryOperation
{
    CreateKey,
    DeleteKey,
    SetValue,
    DeleteValue,
}
