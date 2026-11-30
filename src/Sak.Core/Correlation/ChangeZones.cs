namespace Sak.Core.Correlation;

/// <summary>Где произошло изменение (AGT-07): группы отчёта по сессии.</summary>
public enum ChangeZone
{
    /// <summary>Внутри рабочего каталога сессии.</summary>
    Project,

    /// <summary>Вне рабочего каталога: профиль пользователя, другие диски, HKCU.</summary>
    Outside,

    /// <summary>Системные места: Windows, Program Files, ProgramData, HKLM.</summary>
    System,
}

/// <summary>
/// Определяет зону файла или ключа реестра. Сравнение путей — без учёта регистра,
/// по границе папки (<c>C:\proj</c> не включает <c>C:\project2</c>).
/// </summary>
public sealed class ChangeZones
{
    private readonly string _project;
    private readonly string[] _system;

    /// <param name="workingDirectory">Рабочий каталог сессии.</param>
    /// <param name="systemRoots">Системные папки; по умолчанию — Windows, Program Files (оба), ProgramData.</param>
    public ChangeZones(string workingDirectory, IEnumerable<string>? systemRoots = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        _project = WithSeparator(workingDirectory);
        _system = [.. (systemRoots ?? DefaultSystemRoots()).Where(r => !string.IsNullOrWhiteSpace(r)).Select(WithSeparator)];
    }

    public ChangeZone OfFile(string path)
    {
        if (IsUnder(path, _project))
        {
            return ChangeZone.Project;
        }

        return _system.Any(root => IsUnder(path, root)) ? ChangeZone.System : ChangeZone.Outside;
    }

    /// <summary>HKLM и прочие кусты машины — система; HKCU (и HKU пользователя) — вне проекта.</summary>
    public static ChangeZone OfRegistry(string keyPath) =>
        keyPath.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase) || keyPath.Equals("HKCU", StringComparison.OrdinalIgnoreCase)
            ? ChangeZone.Outside
            : ChangeZone.System;

    internal static bool IsUnder(string path, string rootWithSeparator) =>
        path.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
        || path.Length == rootWithSeparator.Length - 1 && rootWithSeparator.StartsWith(path, StringComparison.OrdinalIgnoreCase);

    /// <summary>Путь с одним завершающим разделителем.</summary>
    public static string WithSeparator(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        return trimmed + '\\';
    }

    private static IEnumerable<string> DefaultSystemRoots() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    ];
}
