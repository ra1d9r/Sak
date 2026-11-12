using Sak.Core.Catalog;

namespace Sak.Collectors.Catalog;

/// <summary>
/// Каталог установленных приложений (CAT-01, CAT-02): три ветки Uninstall и пакеты MSIX.
/// Прав администратора не требует; WMI-класс <c>Win32_Product</c> не используется — он запускает
/// проверку целостности всех MSI-пакетов.
/// </summary>
public static class AppCatalog
{
    /// <summary>Сканирует каталог. Долгая операция (до секунды и больше) — вызывать вне потока интерфейса.</summary>
    public static CatalogScan Scan(TimeProvider? time = null)
    {
        var scannedUtc = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var apps = new List<InstalledApp>();
        var problems = new List<string>();

        UninstallCatalog.Scan(scannedUtc, apps, problems);
        MsixCatalog.Scan(scannedUtc, apps, problems);

        apps.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        return new CatalogScan(apps, problems, scannedUtc);
    }
}
