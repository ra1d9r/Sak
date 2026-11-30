using System.Runtime.InteropServices;
using Sak.Collectors.Paths;

namespace Sak.Collectors.Native;

/// <summary>
/// Пути файловой системы через WinAPI: тома и точки их подключения, длинные имена,
/// файлы, в которые перенаправлены стандартные потоки процесса.
/// </summary>
internal static partial class PathApi
{
    private const int MaxPath = 32_767;
    private const int VolumeNameLength = 64;
    private const int DeviceNameLength = 512;
    private const int ErrorMoreData = 234;
    private const uint FileTypeDisk = 1;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const nint InvalidHandle = -1;

    /// <summary>
    /// Тома системы с их ядерными именами (<c>\Device\HarddiskVolume3</c>) и путями подключения
    /// (<c>C:\</c> или папка, в которую подключён том). Тома без пути подключения пропускаются.
    /// </summary>
    public static unsafe List<VolumeMount> GetVolumeMounts()
    {
        var mounts = new List<VolumeMount>();
        var volume = stackalloc char[VolumeNameLength];
        var find = FindFirstVolume(volume, VolumeNameLength);
        if (find == InvalidHandle)
        {
            return mounts;
        }

        try
        {
            do
            {
                var volumeName = new string(volume);
                if (TryGetVolumeMount(volumeName, out var mount))
                {
                    mounts.Add(mount);
                }
            }
            while (FindNextVolume(find, volume, VolumeNameLength));
        }
        finally
        {
            _ = FindVolumeClose(find);
        }

        return mounts;
    }

    /// <summary>Длинное имя существующего файла или папки; <c>null</c>, если путь не найден.</summary>
    public static unsafe string? GetLongPathName(string path)
    {
        var buffer = new char[260];
        while (true)
        {
            uint length;
            fixed (char* ptr = buffer)
            {
                length = GetLongPathNameW(path, ptr, (uint)buffer.Length);
            }

            if (length == 0)
            {
                return null;
            }

            if (length < buffer.Length)
            {
                return new string(buffer, 0, (int)length);
            }

            // Буфер мал: length — нужный размер с завершающим нулём.
            if (length > MaxPath)
            {
                return null;
            }

            buffer = new char[length];
        }
    }

    /// <summary>
    /// Файлы на диске, в которые перенаправлены stdout и stderr текущего процесса.
    /// Пути в виде <c>\\?\C:\…</c>, как их отдаёт система.
    /// </summary>
    public static List<string> GetRedirectedStandardStreamFiles()
    {
        var files = new List<string>();
        foreach (var stream in (ReadOnlySpan<int>)[StdOutputHandle, StdErrorHandle])
        {
            var handle = GetStdHandle(stream);
            if (handle != 0 && handle != InvalidHandle && GetFileType(handle) == FileTypeDisk
                && TryGetFinalPath(handle) is { } path && !files.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                files.Add(path);
            }
        }

        return files;
    }

    private static unsafe bool TryGetVolumeMount(string volumeName, out VolumeMount mount)
    {
        mount = default;

        // QueryDosDevice ждёт имя без префикса \\?\ и без завершающей косой черты: Volume{GUID}.
        if (!volumeName.StartsWith(@"\\?\", StringComparison.Ordinal) || !volumeName.EndsWith('\\'))
        {
            return false;
        }

        var device = stackalloc char[DeviceNameLength];
        var deviceLength = QueryDosDevice(volumeName[4..^1], device, DeviceNameLength);
        if (deviceLength == 0)
        {
            return false;
        }

        var deviceName = new string(device);
        var mountPath = ChooseMountPath(GetVolumePathNames(volumeName));
        if (mountPath is null)
        {
            return false;
        }

        mount = new VolumeMount(deviceName, mountPath);
        return true;
    }

    /// <summary>Буква диска важнее папки подключения; из папок — самая короткая.</summary>
    private static string? ChooseMountPath(List<string> paths) =>
        paths.Find(p => p.Length == 3)
        ?? paths.OrderBy(p => p.Length).FirstOrDefault();

    private static unsafe List<string> GetVolumePathNames(string volumeName)
    {
        var buffer = new char[DeviceNameLength];
        while (true)
        {
            uint returned;
            bool ok;
            fixed (char* ptr = buffer)
            {
                ok = GetVolumePathNamesForVolumeName(volumeName, ptr, (uint)buffer.Length, out returned);
            }

            if (ok)
            {
                // Список строк, разделённых нулями, с двумя нулями в конце.
                return [.. new string(buffer, 0, (int)returned).Split('\0', StringSplitOptions.RemoveEmptyEntries)];
            }

            if (Marshal.GetLastPInvokeError() != ErrorMoreData || returned <= buffer.Length || returned > MaxPath)
            {
                return [];
            }

            buffer = new char[returned];
        }
    }

    private static unsafe string? TryGetFinalPath(nint handle)
    {
        var buffer = new char[MaxPath];
        uint length;
        fixed (char* ptr = buffer)
        {
            // 0 = FILE_NAME_NORMALIZED | VOLUME_NAME_DOS.
            length = GetFinalPathNameByHandle(handle, ptr, (uint)buffer.Length, 0);
        }

        return length == 0 || length >= buffer.Length ? null : new string(buffer, 0, (int)length);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstVolumeW", SetLastError = true)]
    private static unsafe partial nint FindFirstVolume(char* volumeName, uint length);

    [LibraryImport("kernel32.dll", EntryPoint = "FindNextVolumeW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool FindNextVolume(nint find, char* volumeName, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindVolumeClose(nint find);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static unsafe partial uint QueryDosDevice(string deviceName, char* targetPath, uint max);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNamesForVolumeNameW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetVolumePathNamesForVolumeName(string volumeName, char* pathNames, uint length, out uint returnLength);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static unsafe partial uint GetLongPathNameW(string shortPath, char* longPath, uint length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandle(nint file, char* path, uint length, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int stdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetFileType(nint file);
}
