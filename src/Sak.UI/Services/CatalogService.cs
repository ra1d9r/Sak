using Sak.Collectors.Catalog;
using Sak.Core.Catalog;

namespace Sak.UI.Services;

/// <summary>Последний снимок каталога приложений; сканирование — в фоне.</summary>
public sealed class CatalogService
{
    private Task<CatalogScan>? _current;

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
        Updated?.Invoke(this, scan);
        return scan;
    }
}
