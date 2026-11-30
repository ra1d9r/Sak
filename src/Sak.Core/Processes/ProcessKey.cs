using System.Globalization;
using System.Text.Json.Serialization;

namespace Sak.Core.Processes;

/// <summary>
/// Уникальный ключ экземпляра процесса: PID + время создания (UTC).
/// </summary>
/// <remarks>
/// Windows повторно использует PID после завершения процесса, поэтому PID сам по себе
/// не может быть ключом (ТЗ, PRC-03). Время создания берётся из одного источника —
/// времени создания процесса ядром (FILETIME), — чтобы ключи из ETW и из снимка
/// процессов совпадали.
/// </remarks>
public readonly record struct ProcessKey
{
    // Структура: без явного конструктора JSON создал бы пустой ключ через конструктор по умолчанию.
    [JsonConstructor]
    public ProcessKey(int pid, DateTime createdUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pid);
        if (createdUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Время создания процесса должно быть в UTC.", nameof(createdUtc));
        }

        Pid = pid;
        CreatedUtc = createdUtc;
    }

    public int Pid { get; }

    public DateTime CreatedUtc { get; }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Pid}@{CreatedUtc:yyyy-MM-ddTHH:mm:ss.fffffffZ}");
}
