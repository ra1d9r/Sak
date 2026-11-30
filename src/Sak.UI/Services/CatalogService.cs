using System.IO;
using Sak.Collectors.Catalog;
using Sak.Core.Catalog;
using Sak.Core.Ipc;

namespace Sak.UI.Services;

/// <summary>
/// Последний снимок каталога приложений; сканирование — в фоне. Если служба запущена,
/// снимок сохраняется в базе по ключу идентичности (CAT-04, COR-06).
/// </summary>
public sealed class CatalogService(ServiceClient? service = null)
{
    private Task<CatalogScan>? _current;

    /// <summary>Итог сохранения последнего снимка в базе; <c>null</c>, если службы нет.</summary>
    public CatalogUpdate? LastUpdate { get; private set; }

    /// <summary>Каталог обновлён. Вызывается в потоке, завершившем сканирование.</summary>
    public event EventHandler<CatalogScan>? Updated;

    public CatalogScan? Last { get; private set; }

    /// <summary>Текущий снимок; при первом вызове или <paramref name="refresh"/> — новое сканирование.</summary>
    public Task<CatalogScan> GetAsync(bool refresh = false)
    {
        if (_current is null || refresh && _current.IsCompleted)
        {
            _current = ScanAsync();
        }

        return _current;
    }

    private async Task<CatalogScan> ScanAsync()
    {
        var scan = await Task.Run(() => AppCatalog.Scan()).ConfigureAwait(true);
        Last = scan;
        LastUpdate = service is null ? null : await StoreAsync(service, scan).ConfigureAwait(true);
        Updated?.Invoke(this, scan);
        return scan;
    }

    internal static CatalogEntry Entry(InstalledApp app) => new(
        app.Source.ToString(),
        app.Identity.SourceId,
        app.Identity.InstallPath ?? string.Empty,
        app.Name,
        app.Publisher,
        app.Version,
        app.InstallLocation,
        app.UninstallCommand,
        app.InstallLocation is { } location ? Directory.Exists(location) : null);

    private static async Task<CatalogUpdate?> StoreAsync(ServiceClient service, CatalogScan scan)
    {
        try
        {
            var entries = await Task.Run(() => scan.Apps.Select(Entry).ToList()).ConfigureAwait(true);
            var response = await service.SendAsync("catalog.store", new CatalogStoreArgs(entries)).ConfigureAwait(true);
            return response.Ok ? response.Read<CatalogUpdate>() : null;
        }
        catch (Exception e) when (e is ServiceUnavailableException or InvalidDataException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
