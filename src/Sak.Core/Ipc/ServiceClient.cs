using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Sak.Core.Ipc;

/// <summary>
/// Клиент канала службы для окна и CLI. Одно подключение — один запрос.
/// </summary>
/// <param name="pipeName">Имя канала; по умолчанию — канал службы (другое — для тестов).</param>
public sealed class ServiceClient(TimeSpan? connectTimeout = null, string pipeName = ServiceProtocol.PipeName)
{
    private readonly TimeSpan _timeout = connectTimeout ?? TimeSpan.FromSeconds(2);

    /// <summary>Отправляет запрос. <see cref="ServiceUnavailableException"/> — служба не запущена или канал недоступен.</summary>
    public async Task<ServiceResponse> SendAsync(string command, object? args = null, CancellationToken cancellationToken = default)
    {
        var request = new ServiceRequest(command, args is null ? null : JsonSerializer.SerializeToElement(args, ServiceProtocol.Json));
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(_timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            throw new ServiceUnavailableException(e is UnauthorizedAccessException
                ? "Нет доступа к каналу службы Sak: служба установлена другим пользователем."
                : "Служба Sak не запущена.", e);
        }

        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, ServiceProtocol.Json).AsMemory(), cancellationToken).ConfigureAwait(false);
        var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new ServiceUnavailableException("Служба Sak закрыла канал без ответа.");
        return JsonSerializer.Deserialize<ServiceResponse>(line, ServiceProtocol.Json)
            ?? throw new InvalidDataException("Пустой ответ службы.");
    }

    public async Task<ServiceStatus> StatusAsync(CancellationToken cancellationToken = default) =>
        (await SendAsync("status", null, cancellationToken).ConfigureAwait(false)).Read<ServiceStatus>();
}

/// <summary>Служба не запущена или канал недоступен.</summary>
public sealed class ServiceUnavailableException : Exception
{
    public ServiceUnavailableException()
    {
    }

    public ServiceUnavailableException(string message)
        : base(message)
    {
    }

    public ServiceUnavailableException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
