using System.Runtime.InteropServices;
using Sak.Core.Processes;

namespace Sak.HookBridge;

/// <summary>
/// Предки процесса с ключами (PID + время создания ядром, PRC-03). Хук запускается оболочкой
/// агента, оболочка — агентом; служба ищет среди предков процесс сессии.
/// </summary>
internal static partial class ProcessChain
{
    private const uint SnapProcess = 0x00000002;
    private const uint QueryLimitedInformation = 0x1000;

    public static List<ProcessKey> Ancestors(int pid, int depth)
    {
        var parents = Parents();
        var chain = new List<ProcessKey>();
        var childCreated = Created(pid);
        var current = pid;
        for (var i = 0; i < depth && parents.TryGetValue(current, out var parent) && parent > 0; i++)
        {
            // Родитель создан позже потомка — PID выдан заново, цепочка прервана (PRC-03).
            if (Created(parent) is not { } created || childCreated is { } child && created > child)
            {
                break;
            }

            chain.Add(new ProcessKey(parent, created));
            childCreated = created;
            current = parent;
        }

        return chain;
    }

    private static unsafe Dictionary<int, int> Parents()
    {
        var result = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == -1)
        {
            return result;
        }

        try
        {
            var entry = new ProcessEntry32 { Size = (uint)sizeof(ProcessEntry32) };
            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    result[(int)entry.ProcessId] = (int)entry.ParentProcessId;
                }
                while (Process32NextW(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return result;
    }

    private static DateTime? Created(int pid)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, (uint)pid);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            return GetProcessTimes(handle, out var creation, out _, out _, out _) ? DateTime.FromFileTimeUtc(creation) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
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
        public fixed char ExeFile[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(nint snapshot, ref ProcessEntry32 entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(nint snapshot, ref ProcessEntry32 entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint process, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
