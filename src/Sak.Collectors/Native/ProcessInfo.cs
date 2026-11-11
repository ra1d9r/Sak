using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sak.Collectors.Native;

/// <summary>
/// Сведения о процессе через WinAPI с минимальными правами (PROCESS_QUERY_LIMITED_INFORMATION).
/// </summary>
internal static partial class ProcessInfo
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int MaxPath = 32_767;

    /// <summary>
    /// Получает время создания (UTC) и полный путь к исполняемому файлу.
    /// Возвращает <c>false</c>, если процесс уже завершён или доступ запрещён.
    /// </summary>
    public static bool TryQuery(int pid, out DateTime createdUtc, out string? imagePath)
    {
        createdUtc = default;
        imagePath = null;

        using var handle = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, pid);
        if (handle.IsInvalid)
        {
            return false;
        }

        if (!GetProcessTimes(handle, out var creation, out _, out _, out _))
        {
            return false;
        }

        createdUtc = DateTime.FromFileTimeUtc(creation);
        imagePath = TryGetImagePath(handle);
        return true;
    }

    private static unsafe string? TryGetImagePath(SafeProcessHandle handle)
    {
        var buffer = new char[MaxPath];
        var size = buffer.Length;
        fixed (char* ptr = buffer)
        {
            return QueryFullProcessImageName(handle, 0, ptr, ref size) ? new string(buffer, 0, size) : null;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        SafeProcessHandle process,
        out long creationTime,
        out long exitTime,
        out long kernelTime,
        out long userTime);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(
        SafeProcessHandle process,
        uint flags,
        char* exeName,
        ref int size);
}
