namespace Sak.Collectors.Catalog;

/// <summary>Размер папки на диске (STO-01).</summary>
/// <param name="Bytes">Сумма размеров прочитанных файлов.</param>
/// <param name="Files">Число файлов.</param>
/// <param name="Incomplete">Часть папок недоступна: размер — нижняя оценка.</param>
public readonly record struct FolderSizeResult(long Bytes, int Files, bool Incomplete);

/// <summary>Подсчёт размера папки без перехода по ссылкам (junction, symlink), чтобы не считать чужое и не зациклиться.</summary>
public static class FolderSize
{
    public static FolderSizeResult Compute(string path, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        long bytes = 0;
        var files = 0;
        var incomplete = false;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(path));
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
        };

        while (pending.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            try
            {
                foreach (var entry in directory.EnumerateFileSystemInfos("*", options))
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    if (entry is DirectoryInfo child)
                    {
                        pending.Push(child);
                    }
                    else if (entry is FileInfo file)
                    {
                        bytes += file.Length;
                        files++;
                    }
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                incomplete = true;
            }
        }

        return new FolderSizeResult(bytes, files, incomplete);
    }
}
