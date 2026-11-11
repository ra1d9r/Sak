namespace Sak.Collectors.Processes;

/// <summary>
/// Выбор времени создания процесса для ключа экземпляра (решение D-004).
/// </summary>
/// <remarks>
/// Предпочтительно время создания из ядра (FILETIME через GetProcessTimes): оно совпадает
/// со снимком процессов. Но к моменту обработки события PID мог освободиться и достаться
/// другому процессу, поэтому время ядра принимается только если оно согласуется с событием.
/// </remarks>
internal static class CreationTimeResolver
{
    /// <summary>Допустимое расхождение между меткой события запуска и временем создания из ядра.</summary>
    public static readonly TimeSpan StartTolerance = TimeSpan.FromMilliseconds(500);

    /// <param name="eventUtc">Метка события ETW.</param>
    /// <param name="kernelCreatedUtc">Время создания из ядра; <c>null</c>, если процесс уже недоступен.</param>
    /// <param name="isRundown">
    /// Событие перечисления уже работающих процессов (DCStart): его метка — время перечисления,
    /// а не запуска, поэтому время ядра обязано быть раньше метки.
    /// </param>
    public static CreationTime Resolve(DateTime eventUtc, DateTime? kernelCreatedUtc, bool isRundown)
    {
        if (kernelCreatedUtc is { } kernel)
        {
            var consistent = isRundown
                ? kernel <= eventUtc
                : (kernel - eventUtc).Duration() <= StartTolerance;

            if (consistent)
            {
                return new CreationTime(kernel, CreationTimeSource.Kernel);
            }
        }

        return new CreationTime(eventUtc, CreationTimeSource.Event);
    }
}

internal readonly record struct CreationTime(DateTime Utc, CreationTimeSource Source);

internal enum CreationTimeSource
{
    /// <summary>Время создания из ядра (GetProcessTimes).</summary>
    Kernel,

    /// <summary>Метка события ETW: процесс недоступен или PID уже принадлежит другому процессу.</summary>
    Event,
}
