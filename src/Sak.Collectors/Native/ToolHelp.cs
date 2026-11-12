using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sak.Collectors.Native;

/// <summary>Список процессов через Toolhelp32: PID, PID родителя и имя файла. Прав администратора не требует.</summary>
internal static partial class ToolHelp
{
    private const uint SnapProcess = 0x00000002;
    private const int MaxPath = 260;

    /// <summary>Процессы на момент вызова. Пустой список, если снимок не удалось сделать.</summary>
    public static unsafe List<(int Pid, int ParentPid, string ExeName)> Processes()
    {
        var result = new List<(int, int, string)>();
        using var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot.IsInvalid)
        {
            return result;
        }

        var entry = new ProcessEntry32 { Size = (uint)sizeof(ProcessEntry32) };
        if (!Process32First(snapshot, ref entry))
        {
            return result;
        }

        do
        {
            result.Add(((int)entry.ProcessId, (int)entry.ParentProcessId, entry.ExeName));
            entry.Size = (uint)sizeof(ProcessEntry32);
        }
        while (Process32Next(snapshot, ref entry));

        return result;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32First(SafeFileHandle snapshot, ref ProcessEntry32 entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry32 entry);

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public fixed char ExeFile[MaxPath];

        public readonly string ExeName
        {
            get
            {
                fixed (char* p = ExeFile)
                {
                    return new string(p);
                }
            }
        }
    }
}
