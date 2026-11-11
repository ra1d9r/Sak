namespace Sak.Core.Processes;

/// <summary>
/// Экземпляр процесса, наблюдавшийся Sak (ТЗ, PRC-04).
/// </summary>
/// <param name="Key">Уникальный ключ экземпляра.</param>
/// <param name="ParentKey">Ключ родителя; <c>null</c>, если родитель неизвестен (запущен до начала наблюдения или уже завершён).</param>
/// <param name="ImagePath">Нормализованный путь к исполняемому файлу; <c>null</c>, если недоступен.</param>
/// <param name="CommandLine">Командная строка; <c>null</c>, если недоступна.</param>
/// <param name="ExitedUtc">Время завершения; <c>null</c>, пока процесс работает.</param>
/// <param name="ExitCode">Код завершения; <c>null</c>, пока процесс работает или код недоступен.</param>
public sealed record ProcessInstance(
    ProcessKey Key,
    ProcessKey? ParentKey,
    string? ImagePath,
    string? CommandLine,
    DateTime? ExitedUtc = null,
    int? ExitCode = null)
{
    public int Pid => Key.Pid;

    public DateTime CreatedUtc => Key.CreatedUtc;

    public bool HasExited => ExitedUtc is not null;

    /// <summary>Имя исполняемого файла без пути, например <c>notepad.exe</c>.</summary>
    public string? ImageName => ImagePath is null ? null : Path.GetFileName(ImagePath);
}
