namespace Sak.Core.Catalog;

/// <summary>Где обнаружено приложение (CAT-01).</summary>
public enum AppSource
{
    /// <summary><c>HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall</c> (64-разрядные программы).</summary>
    UninstallMachine,

    /// <summary><c>HKLM\SOFTWARE\WOW6432Node\…\Uninstall</c> (32-разрядные программы).</summary>
    UninstallMachine32,

    /// <summary><c>HKCU\…\Uninstall</c> (установлено только для текущего пользователя).</summary>
    UninstallUser,

    /// <summary>Пакет Microsoft Store (MSIX) текущего пользователя.</summary>
    Msix,
}

/// <summary>
/// Ключ идентичности приложения (COR-06): источник + идентификатор в источнике + путь установки.
/// Не меняется при повторном сканировании и обновлении версии.
/// </summary>
/// <param name="SourceId">Имя ключа Uninstall или семейство пакета MSIX (без версии).</param>
/// <param name="InstallPath">
/// Путь установки в верхнем регистре без завершающего разделителя; <c>null</c>, если неизвестен.
/// Для MSIX не используется: путь пакета меняется с каждой версией.
/// </param>
public readonly record struct AppIdentity(AppSource Source, string SourceId, string? InstallPath)
{
    public static AppIdentity Create(AppSource source, string sourceId, string? installPath) =>
        new(source, sourceId, source == AppSource.Msix ? null : NormalizePath(installPath));

    public override string ToString() => InstallPath is null ? $"{Source}:{SourceId}" : $"{Source}:{SourceId}:{InstallPath}";

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 ? null : trimmed.ToUpperInvariant();
    }
}

/// <summary>Приложение каталога (CAT-02).</summary>
/// <param name="Name">Отображаемое название.</param>
/// <param name="InstallLocation">Папка установки; <c>null</c>, если источник её не сообщает.</param>
/// <param name="IconPath">Файл значка (<c>.ico</c>, <c>.exe</c>, <c>.png</c>); индекс значка в файле отброшен.</param>
/// <param name="UninstallCommand">Штатная команда деинсталляции (UNI-01); у пакетов MSIX — <c>null</c>.</param>
/// <param name="QuietUninstallCommand">Команда тихой деинсталляции, если программа её сообщает.</param>
/// <param name="EstimatedSizeBytes">Размер по данным установщика; часто отсутствует или устарел.</param>
/// <param name="ScannedUtc">Время сканирования, при котором запись получена.</param>
public sealed record InstalledApp(
    AppIdentity Identity,
    string Name,
    string? Publisher,
    string? Version,
    string? InstallLocation,
    string? IconPath,
    string? UninstallCommand,
    string? QuietUninstallCommand,
    DateOnly? InstallDate,
    long? EstimatedSizeBytes,
    DateTime ScannedUtc)
{
    public AppSource Source => Identity.Source;

    /// <summary>Установлено через Windows Installer (MSI).</summary>
    public bool IsWindowsInstaller { get; init; }

    /// <summary>Полное имя пакета MSIX (с версией и архитектурой); для остальных — <c>null</c>.</summary>
    public string? PackageFullName { get; init; }
}
