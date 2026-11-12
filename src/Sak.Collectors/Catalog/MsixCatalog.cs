using System.Security;
using System.Xml;
using Sak.Core.Catalog;

namespace Sak.Collectors.Catalog;

/// <summary>
/// Пакеты Microsoft Store (MSIX) текущего пользователя. Читается репозиторий пакетов в HKCU
/// и манифесты пакетов — без прав администратора и без WinRT.
/// </summary>
/// <remarks>
/// В репозитории лежат и пакеты ресурсов, платформы (frameworks), служебные пакеты без
/// приложений в меню «Пуск» и старые версии. В каталог попадает одна, самая новая версия
/// каждого семейства с видимым приложением.
/// </remarks>
internal static class MsixCatalog
{
    private const string RepositoryPath =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    public static void Scan(DateTime scannedUtc, List<InstalledApp> apps, List<string> problems)
    {
        using var repository = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RepositoryPath);
        if (repository is null)
        {
            return;
        }

        var latest = new Dictionary<string, (MsixPackageName Name, string FullName, string Root, string? DisplayName)>(StringComparer.OrdinalIgnoreCase);
        foreach (var fullName in repository.GetSubKeyNames())
        {
            if (!MsixPackageName.TryParse(fullName, out var name) || name.IsResourcePackage)
            {
                continue;
            }

            try
            {
                using var key = repository.OpenSubKey(fullName);
                if (key?.GetValue("PackageRootFolder") is not string root || !Directory.Exists(root))
                {
                    // Старая версия, уже удалённая с диска.
                    continue;
                }

                if (!latest.TryGetValue(name.FamilyName, out var known) || known.Name.Version < name.Version)
                {
                    latest[name.FamilyName] = (name, fullName, root, key.GetValue("DisplayName") as string);
                }
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException)
            {
                problems.Add($"MSIX {fullName}: {e.Message}");
            }
        }

        foreach (var (name, fullName, root, registryDisplayName) in latest.Values)
        {
            try
            {
                if (Read(name, fullName, root, registryDisplayName, scannedUtc) is { } app)
                {
                    apps.Add(app);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException)
            {
                problems.Add($"MSIX {fullName}: {e.Message}");
            }
        }
    }

    private static InstalledApp? Read(MsixPackageName name, string fullName, string root, string? registryDisplayName, DateTime scannedUtc)
    {
        var manifestPath = Path.Combine(root, "AppxManifest.xml");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        var manifest = MsixManifest.Parse(File.ReadAllText(manifestPath));
        if (manifest.IsFramework || !manifest.HasVisibleApps)
        {
            return null;
        }

        var displayName = Resolve(registryDisplayName, fullName, name)
            ?? Resolve(manifest.DisplayName, fullName, name)
            ?? name.Name;
        return new InstalledApp(
            AppIdentity.Create(AppSource.Msix, name.FamilyName, root),
            displayName,
            Resolve(manifest.PublisherDisplayName, fullName, name),
            name.Version.ToString(),
            root,
            manifest.Logo is null ? null : FindLogo(root, manifest.Logo),
            UninstallCommand: null,
            QuietUninstallCommand: null,
            InstallDate: null,
            EstimatedSizeBytes: null,
            scannedUtc)
        {
            PackageFullName = fullName,
        };
    }

    private static string? Resolve(string? value, string fullName, MsixPackageName name) =>
        value is null ? null : IndirectString.Resolve(value, fullName, name.Name);

    /// <summary>
    /// Файл логотипа. В манифесте указано имя без масштаба (<c>Assets\StoreLogo.png</c>), а на диске
    /// лежат варианты <c>StoreLogo.scale-100.png</c>, <c>StoreLogo.targetsize-48.png</c> и т. п.
    /// </summary>
    internal static string? FindLogo(string root, string logo)
    {
        var path = Path.Combine(root, logo);
        if (File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path);
        if (directory is null || !Directory.Exists(directory))
        {
            return null;
        }

        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var candidates = Directory.EnumerateFiles(directory, $"{stem}.*{extension}").ToList();
        return candidates.FirstOrDefault(c => c.Contains(".scale-100", StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(c => c.Contains(".targetsize-48", StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault();
    }
}
