namespace Sak.Core.Catalog;

/// <summary>Результат сканирования каталога.</summary>
/// <param name="Apps">Найденные приложения.</param>
/// <param name="Problems">
/// Записи, которые не удалось прочитать (нет доступа, повреждённый манифест), — показываются явно (UI-06).
/// </param>
public sealed record CatalogScan(IReadOnlyList<InstalledApp> Apps, IReadOnlyList<string> Problems, DateTime ScannedUtc)
{
    public int CountBy(AppSource source) => Apps.Count(a => a.Source == source);
}
