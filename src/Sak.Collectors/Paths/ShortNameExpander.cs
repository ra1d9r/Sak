namespace Sak.Collectors.Paths;

/// <summary>
/// Раскрывает короткие имена 8.3 (<c>C:\PROGRA~1\…</c> → <c>C:\Program Files\…</c>) в путях
/// с буквой диска (ТЗ, FS-02).
/// </summary>
/// <remarks>
/// Короткое имя раскрывается только у существующего объекта. Если файла уже нет (удалён
/// или переименован), раскрывается самая длинная существующая часть пути, а остальное
/// остаётся как есть. Раскрытые папки кэшируются; файлы — нет, их слишком много.
/// Сетевые пути не раскрываются: обращение к сети остановило бы поток обработки событий.
/// Не потокобезопасен: рассчитан на один поток обработки событий.
/// </remarks>
internal sealed class ShortNameExpander(Func<string, string?> getLongPathName, int directoryCacheCapacity = 4_096)
{
    private readonly Dictionary<string, string> _directories = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Сколько раз обращались к файловой системе — для тестов и статистики.</summary>
    public int Lookups { get; private set; }

    /// <summary>
    /// Путь с раскрытыми короткими именами. Путь без <c>~</c> возвращается без изменений
    /// и без обращения к файловой системе.
    /// </summary>
    public string Expand(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!IsDrivePath(path) || !path.Contains('~', StringComparison.Ordinal))
        {
            return path;
        }

        var separator = path.LastIndexOf('\\');
        if (separator <= 2)
        {
            // Объект в корне диска: C:\PROGRA~1.
            return ExpandDirectory(path);
        }

        var directory = ExpandDirectory(path[..separator]);
        var name = path[(separator + 1)..];
        var expanded = directory + '\\' + name;
        if (name.Contains('~', StringComparison.Ordinal) && LongPathName(expanded) is { } longPath)
        {
            return longPath;
        }

        return expanded;
    }

    private string ExpandDirectory(string directory)
    {
        if (directory.Length <= 3 || !directory.Contains('~', StringComparison.Ordinal))
        {
            return directory;
        }

        if (_directories.TryGetValue(directory, out var cached))
        {
            return cached;
        }

        if (LongPathName(directory) is { } longPath)
        {
            if (_directories.Count >= directoryCacheCapacity)
            {
                _directories.Clear();
            }

            _directories[directory] = longPath;
            return longPath;
        }

        // Папки нет: раскрываем её родителя, а последнюю часть оставляем как есть.
        // Отрицательный результат не кэшируется — папка может появиться.
        var separator = directory.LastIndexOf('\\');
        return separator <= 2 ? directory : ExpandDirectory(directory[..separator]) + directory[separator..];
    }

    private string? LongPathName(string path)
    {
        Lookups++;
        var longPath = getLongPathName(path);
        return string.IsNullOrEmpty(longPath) ? null : longPath;
    }

    private static bool IsDrivePath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';
}
