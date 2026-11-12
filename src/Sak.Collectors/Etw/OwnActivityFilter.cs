using System.Collections.Concurrent;
using Sak.Core.Processes;

namespace Sak.Collectors.Etw;

/// <summary>
/// Распознаёт активность самого Sak, которую нельзя показывать как наблюдение (ТЗ, FS-03):
/// иначе запись событий порождала бы новые события.
/// </summary>
/// <remarks>
/// <para>Процессы Sak: текущий процесс и процессы, запущенные из исполняемых файлов Sak
/// (полный путь, а не имя: программа, назвавшаяся <c>sak.exe</c>, не должна спрятаться от наблюдения).
/// Узел консоли (<c>conhost.exe</c>), запущенный для процесса Sak, — тоже часть Sak.
/// Остальные потомки Sak не исключаются: <c>sak run</c> запускает наблюдаемую программу
/// своим потомком.</para>
/// <para>Файлы Sak (вывод, база): записи в них самого Sak отсекаются по процессу, а
/// отложенную запись кэша, которую выполняет процесс System, — по пути. Запись другого
/// процесса в файл Sak остаётся видна.</para>
/// <para>Процессы регистрируются только из потока обработки событий; файлы можно
/// добавлять из любого потока.</para>
/// </remarks>
internal sealed class OwnActivityFilter
{
    /// <summary>PID процесса System: от его имени идёт отложенная запись кэша на диск.</summary>
    public const int SystemProcessId = 4;

    private readonly int _selfPid;
    private readonly HashSet<string> _ownImages;
    private readonly string _consoleHostPath;

    // Ключи уникальны (PID + время создания), поэтому завершившиеся процессы не удаляются:
    // их запоздавшие события тоже должны отсекаться, а самих процессов Sak единицы.
    private readonly HashSet<ProcessKey> _ownProcesses = [];
    private readonly ConcurrentDictionary<string, byte> _ownFiles = new(StringComparer.OrdinalIgnoreCase);

    public OwnActivityFilter(int selfPid, IEnumerable<string> ownImagePaths, string consoleHostPath)
    {
        ArgumentNullException.ThrowIfNull(ownImagePaths);
        ArgumentException.ThrowIfNullOrEmpty(consoleHostPath);

        _selfPid = selfPid;
        _ownImages = new HashSet<string>(ownImagePaths, StringComparer.OrdinalIgnoreCase);
        _consoleHostPath = consoleHostPath;
    }

    public int OwnProcessCount => _ownProcesses.Count;

    /// <summary>
    /// Учитывает запущенный процесс. Возвращает <c>true</c>, если это процесс Sak.
    /// </summary>
    public bool RegisterProcess(ProcessInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);

        var own = instance.Pid == _selfPid
            || (instance.ImagePath is { } image
                && (_ownImages.Contains(image)
                    || (instance.ParentKey is { } parent
                        && _ownProcesses.Contains(parent)
                        && image.Equals(_consoleHostPath, StringComparison.OrdinalIgnoreCase))));

        if (own)
        {
            _ownProcesses.Add(instance.Key);
        }

        return own;
    }

    public bool IsOwnProcess(ProcessKey process) => _ownProcesses.Count > 0 && _ownProcesses.Contains(process);

    /// <summary>Добавляет файл Sak; путь — нормализованный (<c>C:\…</c>).</summary>
    public void AddOwnFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _ownFiles[path] = 0;
    }

    /// <summary>Событие — отложенная запись процессом System в файл Sak.</summary>
    public bool IsOwnFileFlush(ProcessKey process, string path) =>
        process.Pid == SystemProcessId && !_ownFiles.IsEmpty && _ownFiles.ContainsKey(path);
}
