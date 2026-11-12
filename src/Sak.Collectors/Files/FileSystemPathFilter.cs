namespace Sak.Collectors.Files;

/// <summary>
/// Отсекает «файлы», которые не являются файлами файловой системы: каналы, консоль,
/// сокеты и другие устройства ядра. Проверяет исходный путь, до нормализации
/// (<see cref="Paths.FilePathNormalizer"/>).
/// </summary>
internal static class FileSystemPathFilter
{
    private static readonly string[] FileSystemDevicePrefixes =
    [
        @"\Device\HarddiskVolume",
        @"\Device\Mup\",
        @"\Device\LanmanRedirector\",
        @"\Device\CdRom",
        @"\Device\Floppy",
    ];

    public static bool IsFileSystemPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        // C:\…, а также UNC \\server\share\…
        if ((path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
            || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return !path.StartsWith(@"\\.\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\pipe", StringComparison.OrdinalIgnoreCase);
        }

        if (path.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
        {
            return FileSystemDevicePrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }
}
