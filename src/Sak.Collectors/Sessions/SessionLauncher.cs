using Sak.Core.Ipc;
using Sak.Core.Sessions;

namespace Sak.Collectors.Sessions;

/// <summary>
/// Запуск сессии из CLI или окна (AGT-01): процесс создаётся приостановленным, служба
/// регистрирует сессию и включает сбор, после ответа службы процесс продолжает работу.
/// </summary>
public static class SessionLauncher
{
    /// <exception cref="ServiceUnavailableException">Служба не запущена.</exception>
    /// <exception cref="InvalidOperationException">Служба отказала (например, пауза).</exception>
    public static async Task<(Session Session, SuspendedProcess Process)> StartAsync(
        ServiceClient client,
        string command,
        string workingDirectory,
        LaunchMethod method,
        bool newConsole,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        workingDirectory = Path.GetFullPath(workingDirectory);
        var resolved = SessionCommand.Resolve(command, workingDirectory);
        var process = SuspendedProcess.Start(resolved, workingDirectory, newConsole);
        try
        {
            var response = await client.SendAsync(
                "session.start",
                new SessionStartArgs(resolved.Program, command.Trim(), method, workingDirectory, process.Key, resolved.ImagePath),
                cancellationToken).ConfigureAwait(false);
            if (!response.Ok)
            {
                throw new InvalidOperationException(response.Error);
            }

            var session = response.Read<Session>();
            process.Resume();
            return (session, process);
        }
        catch
        {
            process.Kill();
            process.Dispose();
            throw;
        }
    }
}
