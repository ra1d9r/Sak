using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Sak.Core.Processes;

namespace Sak.Collectors.Sessions;

/// <summary>
/// Корневой процесс сессии, созданный приостановленным (AGT-01).
/// </summary>
/// <remarks>
/// Процесс создаётся от имени пользователя (CLI или окно, не служба) с <c>CREATE_SUSPENDED</c>:
/// его ключ (PID + время создания ядром, PRC-03) известен до первой инструкции, служба
/// регистрирует сессию и включает сбор, и только потом процесс продолжает работу.
/// Ни одно действие программы не проходит мимо наблюдения.
/// </remarks>
public sealed partial class SuspendedProcess : IDisposable
{
    private const uint CreateSuspended = 0x00000004;
    private const uint CreateNewConsole = 0x00000010;
    private const uint CreateUnicodeEnvironment = 0x00000400;

    private readonly nint _process;
    private nint _thread;
    private readonly Process _handle;

    private SuspendedProcess(ProcessInformation info)
    {
        _process = info.Process;
        _thread = info.Thread;
        Pid = (int)info.ProcessId;
        if (!GetProcessTimes(_process, out var creation, out _, out _, out _))
        {
            throw new Win32Exception();
        }

        Key = new ProcessKey(Pid, DateTime.FromFileTimeUtc(creation));
        _handle = Process.GetProcessById(Pid);
    }

    public int Pid { get; }

    /// <summary>Ключ экземпляра — тот же, что у сборщика ETW (D-004).</summary>
    public ProcessKey Key { get; }

    public bool HasExited => _handle.HasExited;

    /// <summary>Создаёт процесс приостановленным в папке <paramref name="workingDirectory"/>.</summary>
    /// <param name="newConsole">Своё окно консоли (запуск из окна Sak); иначе — консоль вызывающего (CLI).</param>
    public static unsafe SuspendedProcess Start(SessionCommand command, string workingDirectory, bool newConsole)
    {
        ArgumentNullException.ThrowIfNull(command);
        var startup = new StartupInfo { Size = (uint)sizeof(StartupInfo) };
        var line = (command.CommandLine + '\0').ToCharArray();
        var flags = CreateSuspended | CreateUnicodeEnvironment | (newConsole ? CreateNewConsole : 0);
        ProcessInformation info;
        fixed (char* buffer = line)
        {
            if (!CreateProcessW(command.ImagePath, buffer, 0, 0, false, flags, 0, workingDirectory, ref startup, out info))
            {
                throw new Win32Exception();
            }
        }

        try
        {
            return new SuspendedProcess(info);
        }
        catch
        {
            TerminateProcess(info.Process, 1);
            CloseHandle(info.Thread);
            CloseHandle(info.Process);
            throw;
        }
    }

    /// <summary>Продолжает выполнение после регистрации сессии.</summary>
    public void Resume()
    {
        if (_thread == 0)
        {
            return;
        }

        if (ResumeThread(_thread) == uint.MaxValue)
        {
            throw new Win32Exception();
        }

        CloseHandle(_thread);
        _thread = 0;
    }

    /// <summary>Завершает процесс, если сессию не удалось начать.</summary>
    public void Kill() => TerminateProcess(_process, 1);

    public async Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
    {
        await _handle.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return _handle.ExitCode;
    }

    public void Dispose()
    {
        if (_thread != 0)
        {
            CloseHandle(_thread);
            _thread = 0;
        }

        CloseHandle(_process);
        _handle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public uint Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public uint X;
        public uint Y;
        public uint XSize;
        public uint YSize;
        public uint XCountChars;
        public uint YCountChars;
        public uint FillAttribute;
        public uint Flags;
        public ushort ShowWindow;
        public ushort Reserved2Size;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreateProcessW(
        string applicationName,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        string currentDirectory,
        ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint process, out long creation, out long exit, out long kernel, out long user);
}
