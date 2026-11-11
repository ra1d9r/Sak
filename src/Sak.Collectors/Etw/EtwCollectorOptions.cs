namespace Sak.Collectors.Etw;

/// <summary>Какие категории событий собирать. Процессы собираются всегда.</summary>
public sealed record EtwCollectorOptions
{
    public static EtwCollectorOptions Default { get; } = new();

    /// <summary>Создание, изменение, переименование и удаление файлов (ТЗ, FS-01).</summary>
    public bool Files { get; init; } = true;

    /// <summary>Изменение и удаление значений и ключей реестра (ТЗ, SYS-01).</summary>
    public bool Registry { get; init; } = true;

    /// <summary>Окно схлопывания повторов одной операции одного процесса над одним объектом.</summary>
    public TimeSpan CoalesceWindow { get; init; } = TimeSpan.FromSeconds(2);
}
