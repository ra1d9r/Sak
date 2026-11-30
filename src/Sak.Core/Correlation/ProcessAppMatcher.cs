namespace Sak.Core.Correlation;

/// <summary>Приложение каталога для привязки процессов (PRC-06).</summary>
/// <param name="InstallLocation">Папка установки по данным установщика или папка пакета MSIX.</param>
public sealed record AppRef(string Name, string? InstallLocation, bool IsStorePackage = false);

/// <summary>Привязка процесса к приложению с классом и основанием (PRC-06, COR-01).</summary>
public sealed record AppLink(string AppName, Confidence Confidence, string Basis);

/// <summary>
/// Привязка экземпляра процесса к приложению каталога по пути исполняемого файла (PRC-06).
/// </summary>
/// <remarks>
/// <para>Формальные правила (COR-07):</para>
/// <list type="number">
/// <item>Файл лежит в папке установки приложения из данных установщика (Uninstall
/// <c>InstallLocation</c>) или в папке пакета MSIX → <b>подтверждено</b> (COR-02). Если подходят
/// несколько приложений (вложенные папки), выбирается самая длинная папка.</item>
/// <item>Иначе, если имя файла без расширения совпадает с названием приложения или с его первым
/// словом (не короче 4 символов), а файл лежит вне папки Windows → <b>предполагается</b>
/// (сходство имён, COR-04).</item>
/// <item>Иначе привязки нет. Процессы из папки Windows (svchost, explorer, dllhost, …) по имени
/// не привязываются: это компоненты системы, а не приложения каталога (COR-05).</item>
/// </list>
/// </remarks>
public sealed class ProcessAppMatcher
{
    private readonly (string Root, AppRef App)[] _byFolder;
    private readonly Dictionary<string, AppRef> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _windows;

    public ProcessAppMatcher(IEnumerable<AppRef> apps, string? windowsDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(apps);
        var list = apps.ToList();
        _byFolder = [.. list
            .Where(a => !string.IsNullOrWhiteSpace(a.InstallLocation) && a.InstallLocation!.Trim('"').TrimEnd('\\').Length > 3)
            .Select(a => (ChangeZones.WithSeparator(a.InstallLocation!.Trim('"')), a))
            .OrderByDescending(x => x.Item1.Length)];
        foreach (var app in list)
        {
            foreach (var key in NameKeys(app.Name))
            {
                _byName.TryAdd(key, app);
            }
        }

        _windows = ChangeZones.WithSeparator(windowsDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows));
    }

    public AppLink? Match(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        foreach (var (root, app) in _byFolder)
        {
            if (ChangeZones.IsUnder(imagePath, root))
            {
                return new AppLink(
                    app.Name,
                    Confidence.Confirmed,
                    app.IsStorePackage ? "исполняемый файл в папке пакета Microsoft Store" : "исполняемый файл в папке установки по данным установщика");
            }
        }

        if (ChangeZones.IsUnder(imagePath, _windows))
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(imagePath);
        return _byName.TryGetValue(name, out var byName)
            ? new AppLink(byName.Name, Confidence.Assumed, "имя исполняемого файла совпадает с названием приложения")
            : null;
    }

    private static IEnumerable<string> NameKeys(string name)
    {
        var compact = new string([.. name.Where(char.IsLetterOrDigit)]);
        if (compact.Length >= 4)
        {
            yield return compact;
        }

        var first = name.Split([' ', '-', '_', '.', '('], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (first is { Length: >= 4 })
        {
            yield return first;
        }
    }
}
