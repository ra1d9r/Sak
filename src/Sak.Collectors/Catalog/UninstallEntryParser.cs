using System.Globalization;
using Sak.Core.Catalog;

namespace Sak.Collectors.Catalog;

/// <summary>
/// Превращает значения ключа Uninstall в запись каталога по тем же правилам, что и
/// «Программы и компоненты»: записи без названия, системные компоненты и обновления других
/// программ в каталог не попадают.
/// </summary>
internal static class UninstallEntryParser
{
    private static readonly HashSet<string> UpdateReleaseTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Update",
        "Hotfix",
        "Security Update",
        "Service Pack",
    };

    /// <param name="getValue">Значение по имени; <c>null</c>, если значения нет.</param>
    public static InstalledApp? Parse(AppSource source, string keyName, Func<string, object?> getValue, DateTime scannedUtc)
    {
        var name = Text(getValue("DisplayName"));
        if (name is null
            || Number(getValue("SystemComponent")) == 1
            || Text(getValue("ParentKeyName")) is not null
            || (Text(getValue("ReleaseType")) is { } releaseType && UpdateReleaseTypes.Contains(releaseType)))
        {
            return null;
        }

        var location = CleanPath(Text(getValue("InstallLocation")));
        return new InstalledApp(
            AppIdentity.Create(source, keyName, location),
            name,
            Text(getValue("Publisher")),
            Text(getValue("DisplayVersion")),
            location,
            IconPath(Text(getValue("DisplayIcon"))),
            Text(getValue("UninstallString")),
            Text(getValue("QuietUninstallString")),
            InstallDate(Text(getValue("InstallDate"))),
            Number(getValue("EstimatedSize")) is { } kb and > 0 ? kb * 1024 : null,
            scannedUtc)
        {
            IsWindowsInstaller = Number(getValue("WindowsInstaller")) == 1,
        };
    }

    /// <summary>
    /// Путь к значку из <c>DisplayIcon</c>: <c>"C:\App\app.exe",0</c> → <c>C:\App\app.exe</c>.
    /// </summary>
    internal static string? IconPath(string? displayIcon)
    {
        if (displayIcon is null)
        {
            return null;
        }

        var text = displayIcon.Trim();
        if (text.StartsWith('"'))
        {
            var close = text.IndexOf('"', 1);
            text = close > 0 ? text[1..close] : text.Trim('"');
        }
        else
        {
            var comma = text.LastIndexOf(',');
            if (comma > 0 && int.TryParse(text[(comma + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                text = text[..comma];
            }
        }

        return CleanPath(text);
    }

    /// <summary><c>InstallDate</c> в виде <c>yyyyMMdd</c>; другие форматы не угадываются.</summary>
    internal static DateOnly? InstallDate(string? value) =>
        value is not null && DateOnly.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private static string? CleanPath(string? path)
    {
        if (path is null)
        {
            return null;
        }

        var text = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).Trim();
        return text.Length == 0 ? null : text;
    }

    private static string? Text(object? value) => value switch
    {
        string s when !string.IsNullOrWhiteSpace(s) => s.Trim(),
        _ => null,
    };

    private static long? Number(object? value) => value switch
    {
        int i => (uint)i,
        long l => l,
        string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
        _ => null,
    };
}
