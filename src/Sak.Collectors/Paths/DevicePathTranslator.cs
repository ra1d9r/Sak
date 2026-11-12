namespace Sak.Collectors.Paths;

/// <summary>Том системы: ядерное имя устройства и путь, по которому том подключён.</summary>
/// <param name="DeviceName">Имя устройства без завершающей косой черты: <c>\Device\HarddiskVolume3</c>.</param>
/// <param name="MountPath">Путь подключения с завершающей косой чертой: <c>C:\</c> или <c>C:\mnt\data\</c>.</param>
internal readonly record struct VolumeMount(string DeviceName, string MountPath);

/// <summary>
/// Переводит пути пространства имён ядра в привычные пути Windows (ТЗ, FS-02):
/// <c>\Device\HarddiskVolume3\x</c> → <c>C:\x</c>, <c>\Device\Mup\srv\share</c> → <c>\\srv\share</c>,
/// <c>\??\C:\x</c> → <c>C:\x</c>, <c>\SystemRoot\x</c> → <c>C:\Windows\x</c>.
/// </summary>
internal sealed class DevicePathTranslator
{
    private const string DevicePrefix = @"\Device\";
    private const string Mup = @"\Device\Mup\";
    private const string LanmanRedirector = @"\Device\LanmanRedirector\";
    private const string SystemRoot = @"\SystemRoot";
    private const string NtWin32Prefix = @"\??\";
    private const string Win32FilePrefix = @"\\?\";
    private const string UncInWin32Namespace = @"UNC\";

    private readonly Dictionary<string, string> _mounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _windowsDirectory;

    public DevicePathTranslator(IEnumerable<VolumeMount> mounts, string windowsDirectory)
    {
        ArgumentNullException.ThrowIfNull(mounts);
        ArgumentException.ThrowIfNullOrEmpty(windowsDirectory);

        foreach (var mount in mounts)
        {
            var root = mount.MountPath.EndsWith('\\') ? mount.MountPath : mount.MountPath + '\\';
            _mounts.TryAdd(mount.DeviceName.TrimEnd('\\'), root);
        }

        _windowsDirectory = windowsDirectory.TrimEnd('\\');
    }

    /// <summary>Путь с буквой диска (<c>C:\…</c>) или сетевой (<c>\\server\share\…</c>).</summary>
    public static bool IsWin32Path(string path) =>
        IsDrivePath(path)
        || (path.StartsWith(@"\\", StringComparison.Ordinal)
            && !path.StartsWith(Win32FilePrefix, StringComparison.Ordinal)
            && !path.StartsWith(@"\\.\", StringComparison.Ordinal));

    /// <summary>Имя устройства пути <c>\Device\Имя\…</c> (<c>\Device\Имя</c>); иначе <c>null</c>.</summary>
    public static string? GetDeviceName(string path)
    {
        if (!path.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase) || path.Length == DevicePrefix.Length)
        {
            return null;
        }

        var end = path.IndexOf('\\', DevicePrefix.Length);
        return end < 0 ? path : path[..end];
    }

    public bool KnowsDevice(string deviceName) => _mounts.ContainsKey(deviceName);

    /// <summary>
    /// Переведённый путь; <c>null</c>, если путь не из пространства имён ядра или его том
    /// не подключён ни к букве, ни к папке. Путь Windows возвращается без изменений.
    /// </summary>
    public string? Translate(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (IsWin32Path(path))
        {
            return path;
        }

        if (TryStrip(path, NtWin32Prefix, out var win32) || TryStrip(path, Win32FilePrefix, out win32))
        {
            return FromWin32Namespace(win32);
        }

        if (StartsWithComponent(path, SystemRoot))
        {
            return _windowsDirectory + path[SystemRoot.Length..];
        }

        if (TryStrip(path, Mup, out var unc) && unc.Length > 0)
        {
            return @"\\" + unc;
        }

        if (TryStrip(path, LanmanRedirector, out unc))
        {
            return FromLanmanRedirector(unc);
        }

        if (GetDeviceName(path) is { } device && _mounts.TryGetValue(device, out var root))
        {
            return path.Length <= device.Length + 1 ? root : root + path[(device.Length + 1)..];
        }

        return null;
    }

    private static string? FromWin32Namespace(string path)
    {
        if (IsDrivePath(path) || (path.Length == 2 && char.IsAsciiLetter(path[0]) && path[1] == ':'))
        {
            return path.Length == 2 ? path + '\\' : path;
        }

        return path.StartsWith(UncInWin32Namespace, StringComparison.OrdinalIgnoreCase) && path.Length > UncInWin32Namespace.Length
            ? @"\\" + path[UncInWin32Namespace.Length..]
            : null;
    }

    /// <summary>
    /// <c>;Z:0000000000012345\server\share\x</c> (подключённый сетевой диск) или
    /// <c>server\share\x</c> → <c>\\server\share\x</c>.
    /// </summary>
    private static string? FromLanmanRedirector(string path)
    {
        if (path.StartsWith(';'))
        {
            var end = path.IndexOf('\\');
            path = end < 0 ? string.Empty : path[(end + 1)..];
        }

        return path.Length == 0 ? null : @"\\" + path;
    }

    private static bool IsDrivePath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    private static bool TryStrip(string path, string prefix, out string rest)
    {
        if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            rest = path[prefix.Length..];
            return true;
        }

        rest = string.Empty;
        return false;
    }

    /// <summary>Путь начинается с <paramref name="prefix"/>, за которым идёт конец строки или <c>\</c>.</summary>
    private static bool StartsWithComponent(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && (path.Length == prefix.Length || path[prefix.Length] == '\\');
}
