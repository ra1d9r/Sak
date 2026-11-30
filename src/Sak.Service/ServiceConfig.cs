using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Sak.Core.Ipc;

namespace Sak.Service;

/// <summary>
/// Настройки службы в <c>%ProgramData%\Sak\service.json</c>: владелец (пользователь, установивший
/// службу, — только ему открыт канал) и режим наблюдения.
/// </summary>
/// <param name="OwnerSid">SID пользователя-владельца.</param>
/// <param name="Mode">Режим наблюдения; по умолчанию только сессии (MOD-01).</param>
/// <param name="NoisyFolders">Шумные каталоги (FS-04); <c>null</c> — список по умолчанию.</param>
internal sealed record ServiceConfig(
    string OwnerSid,
    MonitoringMode Mode = MonitoringMode.Sessions,
    IReadOnlyList<Sak.Core.Correlation.NoisyFolderRule>? NoisyFolders = null)
{
    public static string DataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Sak");

    public static string ConfigPath => Path.Combine(DataDirectory, "service.json");

    public static string DatabasePath => Path.Combine(DataDirectory, "sak.db");

    /// <summary>
    /// Читает настройки. Без файла (запуск из консоли при разработке) владелец — текущий
    /// пользователь, если служба запущена не от SYSTEM.
    /// </summary>
    public static ServiceConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath) && JsonSerializer.Deserialize<ServiceConfig>(File.ReadAllText(ConfigPath), ServiceProtocol.Json) is { } config)
            {
                return config;
            }
        }
        catch (JsonException)
        {
            // Повреждённый файл: настройки по умолчанию, файл перезапишется при сохранении.
        }

        using var identity = WindowsIdentity.GetCurrent();
        var current = identity.User!;
        return new ServiceConfig(current.IsWellKnown(WellKnownSidType.LocalSystemSid) ? string.Empty : current.Value);
    }

    public void Save()
    {
        SecureDirectory.Ensure(DataDirectory);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, ServiceProtocol.Json));
    }
}

/// <summary>
/// Папка данных службы: доступ только SYSTEM и администраторам (п. 4.6).
/// </summary>
/// <remarks>
/// Пользователь читает данные через канал службы, а не из файла: база — журнал аудита
/// программ, работающих от имени этого пользователя (в том числе ИИ-агентов), и они
/// не должны иметь возможности её изменить.
/// </remarks>
internal static class SecureDirectory
{
    public static void Ensure(string path)
    {
        var directory = Directory.CreateDirectory(path);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        directory.SetAccessControl(security);
    }
}
