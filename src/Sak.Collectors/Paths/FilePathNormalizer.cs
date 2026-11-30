using Sak.Collectors.Native;

namespace Sak.Collectors.Paths;

/// <summary>
/// Нормализация путей файлов из ETW (ТЗ, FS-02): пути ядра → пути с буквой диска,
/// короткие имена 8.3 → длинные. Исходный путь сохраняет вызывающий код.
/// </summary>
/// <remarks>
/// Карта томов строится при первом пути ядра и перестраивается, когда встречается
/// неизвестный том (например, подключили флешку). Том, которого нет и после перестройки,
/// повторно проверяется не чаще <see cref="UnknownVolumeRetryInterval"/>.
/// Не потокобезопасен: рассчитан на один поток обработки событий.
/// </remarks>
internal sealed class FilePathNormalizer
{
    public static readonly TimeSpan UnknownVolumeRetryInterval = TimeSpan.FromSeconds(30);

    private const int UnknownDevicesCapacity = 1_000;

    private readonly Func<IReadOnlyList<VolumeMount>> _loadVolumes;
    private readonly ShortNameExpander _shortNames;
    private readonly string _windowsDirectory;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, DateTimeOffset> _unknownDevices = new(StringComparer.OrdinalIgnoreCase);
    private DevicePathTranslator? _translator;

    public FilePathNormalizer(
        Func<IReadOnlyList<VolumeMount>> loadVolumes,
        Func<string, string?> getLongPathName,
        string windowsDirectory,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(loadVolumes);
        ArgumentNullException.ThrowIfNull(getLongPathName);
        ArgumentException.ThrowIfNullOrEmpty(windowsDirectory);

        _loadVolumes = loadVolumes;
        _shortNames = new ShortNameExpander(getLongPathName);
        _windowsDirectory = windowsDirectory;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Сколько раз строилась карта томов.</summary>
    public int VolumeMapLoads { get; private set; }

    /// <summary>Нормализатор для текущей системы.</summary>
    public static FilePathNormalizer ForCurrentSystem() => new(
        PathApi.GetVolumeMounts,
        PathApi.GetLongPathName,
        Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    /// <summary>
    /// Нормализует путь. Возвращает <c>false</c>, если путь остался в виде ядра
    /// (том не подключён ни к букве, ни к папке) или это не путь файловой системы;
    /// тогда <paramref name="normalized"/> — исходный путь.
    /// </summary>
    public bool TryNormalize(string path, out string normalized)
    {
        ArgumentNullException.ThrowIfNull(path);

        var win32 = DevicePathTranslator.IsWin32Path(path) ? path : Translate(path);
        if (win32 is null)
        {
            normalized = path;
            return false;
        }

        normalized = _shortNames.Expand(UpperDriveLetter(win32));
        return true;
    }

    private string? Translate(string path)
    {
        var justLoaded = _translator is null;
        _translator ??= LoadTranslator();
        var translated = _translator.Translate(path);
        if (translated is not null || DevicePathTranslator.GetDeviceName(path) is not { } device)
        {
            return translated;
        }

        if (!justLoaded)
        {
            if (!ShouldReload(device))
            {
                return null;
            }

            _translator = LoadTranslator();
            translated = _translator.Translate(path);
        }

        if (translated is null)
        {
            if (_unknownDevices.Count >= UnknownDevicesCapacity)
            {
                _unknownDevices.Clear();
            }

            _unknownDevices[device] = _time.GetUtcNow();
        }
        else
        {
            _unknownDevices.Remove(device);
        }

        return translated;
    }

    private bool ShouldReload(string device) =>
        !_unknownDevices.TryGetValue(device, out var checkedAt)
        || _time.GetUtcNow() - checkedAt >= UnknownVolumeRetryInterval;

    private DevicePathTranslator LoadTranslator()
    {
        VolumeMapLoads++;
        return new DevicePathTranslator(_loadVolumes(), _windowsDirectory);
    }

    private static string UpperDriveLetter(string path) =>
        path.Length >= 2 && path[1] == ':' && char.IsAsciiLetterLower(path[0])
            ? char.ToUpperInvariant(path[0]) + path[1..]
            : path;
}
