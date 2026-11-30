namespace Sak.Collectors.Catalog;

/// <summary>
/// Полное имя пакета MSIX: <c>Имя_Версия_Архитектура_Ресурс_ИздательId</c>.
/// Имя пакета не содержит «_», поэтому деление однозначно.
/// </summary>
internal readonly record struct MsixPackageName(string Name, Version Version, string Architecture, string ResourceId, string PublisherId)
{
    /// <summary>Семейство пакета: <c>Имя_ИздательId</c> — не меняется при обновлении.</summary>
    public string FamilyName => $"{Name}_{PublisherId}";

    /// <summary>Пакет ресурсов (язык, масштаб) — не самостоятельное приложение.</summary>
    public bool IsResourcePackage => ResourceId.Length > 0;

    public static bool TryParse(string fullName, out MsixPackageName name)
    {
        name = default;
        var parts = fullName.Split('_');
        if (parts.Length != 5 || parts[0].Length == 0 || parts[4].Length == 0 || !Version.TryParse(parts[1], out var version))
        {
            return false;
        }

        name = new MsixPackageName(parts[0], version, parts[2], parts[3], parts[4]);
        return true;
    }
}
