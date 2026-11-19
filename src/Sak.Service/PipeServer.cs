using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Sak.Core.Ipc;

namespace Sak.Service;

/// <summary>
/// Сервер канала службы (п. 4.6): строка JSON — запрос, строка — ответ. Доступ к каналу —
/// только у владельца, SYSTEM и администраторов (ACL канала).
/// </summary>
internal sealed partial class PipeServer(
    Func<ServiceRequest, CancellationToken, Task<ServiceResponse>> handler,
    string ownerSid,
    ILogger<PipeServer> logger,
    string pipeName = ServiceProtocol.PipeName)
{
    // Каталог приложений (catalog.store) — сотни записей; 8 МБ с запасом.
    private const int MaxRequestLength = 8 * 1024 * 1024;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = CreateSecurity(ownerSid, identity.User!.Value);
        var first = true;
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                // Первый экземпляр — с FirstPipeInstance: если канал с таким именем уже
                // создал другой процесс (подмена службы), служба об этом узнает.
                server = NamedPipeServerStreamAcl.Create(
                    pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None),
                    inBufferSize: 0,
                    outBufferSize: 0,
                    security);
                first = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LogCreateFailed(logger, e);
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                break;
            }

            _ = ServeAsync(server, cancellationToken);
        }
    }

    /// <param name="ownerSid">Пользователь-владелец: чтение и запись.</param>
    /// <param name="serverSid">
    /// Учётная запись самого сервера: ей нужно право создавать новые экземпляры канала.
    /// У службы это SYSTEM, при запуске из консоли — администратор, в тестах — пользователь.
    /// </param>
    internal static PipeSecurity CreateSecurity(string ownerSid, string serverSid)
    {
        var security = new PipeSecurity();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(administrators, PipeAccessRights.FullControl, AccessControlType.Allow));
        var server = new SecurityIdentifier(serverSid);
        if (server != system && server != administrators)
        {
            security.AddAccessRule(new PipeAccessRule(server, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        if (!string.IsNullOrEmpty(ownerSid))
        {
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(ownerSid), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }

        return security;
    }

    private async Task ServeAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        await using (server.ConfigureAwait(false))
        {
            try
            {
                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                ServiceResponse response;
                if (line is null || line.Length > MaxRequestLength)
                {
                    response = ServiceResponse.Failure("Пустой или слишком длинный запрос.");
                }
                else
                {
                    ServiceRequest? request = null;
                    try
                    {
                        request = JsonSerializer.Deserialize<ServiceRequest>(line, ServiceProtocol.Json);
                    }
                    catch (JsonException)
                    {
                        // Ответ ниже.
                    }

                    response = request is null
                        ? ServiceResponse.Failure("Запрос не разобран.")
                        : await SafeHandleAsync(request, cancellationToken).ConfigureAwait(false);
                }

                await writer.WriteLineAsync(JsonSerializer.Serialize(response, ServiceProtocol.Json).AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // Клиент отключился или служба останавливается.
            }
        }
    }

    private async Task<ServiceResponse> SafeHandleAsync(ServiceRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await handler(request, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Ошибка одной команды не должна ронять канал (п. 4.4): она возвращается клиенту.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogRequestFailed(logger, request.Command, e);
            return ServiceResponse.Failure(e.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Не удалось создать канал службы")]
    private static partial void LogCreateFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Ошибка команды {Command}")]
    private static partial void LogRequestFailed(ILogger logger, string command, Exception exception);
}
