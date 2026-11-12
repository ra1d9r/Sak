using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sak.UI.Services;

/// <summary>Тема оформления: как в системе, светлая или тёмная.</summary>
public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

/// <summary>Настройки интерфейса, хранятся в <c>%LOCALAPPDATA%\Sak\ui-settings.json</c>.</summary>
public sealed record UiSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter<ThemeChoice>))]
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;
}

/// <summary>Чтение и запись настроек интерфейса. Повреждённый файл не мешает запуску.</summary>
public sealed class UiSettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static UiSettingsStore Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sak", "ui-settings.json"));

    public string FilePath { get; } = path;

    public UiSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(FilePath), Options) ?? new UiSettings()
                : new UiSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new UiSettings();
        }
    }

    public void Save(UiSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Настройки не сохранились — тема применится до перезапуска.
        }
    }
}
