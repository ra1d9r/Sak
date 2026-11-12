using System.Globalization;
using Sak.Core.Catalog;

namespace Sak.UI.ViewModels;

/// <summary>Подписи для интерфейса: размеры, источники, даты.</summary>
public static class Format
{
    private static readonly string[] Units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];

    public static string Size(long bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? string.Create(CultureInfo.CurrentCulture, $"{bytes} {Units[0]}")
            : string.Create(CultureInfo.CurrentCulture, $"{value:0.#} {Units[unit]}");
    }

    public static string Source(AppSource source) => source switch
    {
        AppSource.UninstallMachine => "Программа для всех пользователей (64 бит)",
        AppSource.UninstallMachine32 => "Программа для всех пользователей (32 бит)",
        AppSource.UninstallUser => "Программа текущего пользователя",
        AppSource.Msix => "Microsoft Store (MSIX)",
        _ => source.ToString(),
    };

    public static string SourceShort(AppSource source) => source == AppSource.Msix ? "Store" : "Программа";

    /// <summary>Где лежит запись: путь в реестре или репозиторий пакетов.</summary>
    public static string SourceLocation(AppIdentity identity) => identity.Source switch
    {
        AppSource.UninstallMachine => $@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{identity.SourceId}",
        AppSource.UninstallMachine32 => $@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{identity.SourceId}",
        AppSource.UninstallUser => $@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{identity.SourceId}",
        _ => $"Семейство пакета {identity.SourceId}",
    };

    public static string Date(DateOnly? date) => date?.ToString("d MMMM yyyy", CultureInfo.CurrentCulture) ?? "не указана";

    public static string Plural(int count, string one, string few, string many)
    {
        var n = Math.Abs(count) % 100;
        var form = n is >= 11 and <= 14 ? many : (n % 10) switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many,
        };
        return string.Create(CultureInfo.CurrentCulture, $"{count} {form}");
    }
}
