namespace Sak.Collectors.Registry;

/// <summary>
/// Имена ключей реестра по адресу блока управления ключом (KCB) в ядре.
/// </summary>
/// <remarks>
/// События изменения реестра ETW несут только адрес KCB, а полное имя приходит в событиях
/// создания KCB и в перечислении KCB (rundown). Ключи, KCB которых созданы до начала
/// наблюдения и не попали в перечисление, остаются без имени.
/// Не потокобезопасен: рассчитан на один поток обработки событий.
/// </remarks>
internal sealed class RegistryKeyNames
{
    private readonly Dictionary<ulong, string> _byKcb = [];

    public int Count => _byKcb.Count;

    public void Set(ulong kcb, string? name)
    {
        if (kcb != 0 && !string.IsNullOrEmpty(name))
        {
            _byKcb[kcb] = name;
        }
    }

    public void Remove(ulong kcb) => _byKcb.Remove(kcb);

    /// <summary>
    /// Имя ключа события: абсолютное имя из самого события, иначе — по адресу KCB.
    /// </summary>
    public string? Resolve(ulong kcb, string? eventKeyName)
    {
        if (!string.IsNullOrEmpty(eventKeyName) && eventKeyName.StartsWith(@"\REGISTRY\", StringComparison.OrdinalIgnoreCase))
        {
            return eventKeyName;
        }

        return _byKcb.TryGetValue(kcb, out var name) ? name : null;
    }
}
