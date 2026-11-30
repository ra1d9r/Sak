using System.Security;
using Microsoft.Win32;
using Sak.Core.Catalog;

namespace Sak.Collectors.Catalog;

/// <summary>Программы из трёх веток Uninstall: HKLM (64 и 32 бита) и HKCU. Прав администратора не требует.</summary>
internal static class UninstallCatalog
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static void Scan(DateTime scannedUtc, List<InstalledApp> apps, List<string> problems)
    {
        Scan(RegistryHive.LocalMachine, RegistryView.Registry64, AppSource.UninstallMachine, scannedUtc, apps, problems);
        Scan(RegistryHive.LocalMachine, RegistryView.Registry32, AppSource.UninstallMachine32, scannedUtc, apps, problems);
        Scan(RegistryHive.CurrentUser, RegistryView.Default, AppSource.UninstallUser, scannedUtc, apps, problems);
    }

    private static void Scan(RegistryHive hive, RegistryView view, AppSource source, DateTime scannedUtc, List<InstalledApp> apps, List<string> problems)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var uninstall = root.OpenSubKey(UninstallPath);
        if (uninstall is null)
        {
            return;
        }

        foreach (var name in uninstall.GetSubKeyNames())
        {
            try
            {
                using var key = uninstall.OpenSubKey(name);
                if (key is not null && UninstallEntryParser.Parse(source, name, v => key.GetValue(v), scannedUtc) is { } app)
                {
                    apps.Add(app);
                }
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException)
            {
                problems.Add($"{source}\\{name}: {e.Message}");
            }
        }
    }
}
