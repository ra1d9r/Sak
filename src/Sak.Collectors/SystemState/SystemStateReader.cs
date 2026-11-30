using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
using Win32Registry = Microsoft.Win32.Registry;
using Sak.Core.SystemState;

namespace Sak.Collectors.SystemState;

/// <summary>
/// Снимок системных мест (SYS-02, SYS-04, SYS-05): автозапуск, службы, задачи планировщика,
/// переменные окружения, глобальные пакеты npm.
/// </summary>
/// <remarks>
/// Служба работает от SYSTEM, и её HKCU — раздел SYSTEM. Поэтому пользовательские места читаются
/// из раздела владельца <c>HKEY_USERS\&lt;SID&gt;</c> и его профиля; без SID — текущий пользователь.
/// То, что не удалось прочитать, попадает в <see cref="SystemSnapshot.Problems"/>, а не роняет снимок.
/// </remarks>
public static class SystemStateReader
{
    private static readonly string[] RunKeys =
    [
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
    ];

    private static readonly string[] MachineRunKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
    ];

    private static readonly string[] ExecParts = ["Command", "Arguments"];

    private const string MachineEnvironment = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";

    /// <param name="userSid">SID пользователя, чьи HKCU и профиль читать; <c>null</c> — текущий.</param>
    public static SystemSnapshot Read(string? userSid = null, string? tasksFolder = null)
    {
        var objects = new List<SystemObject>();
        var problems = new List<string>();
        void Try(string what, Action read)
        {
            try
            {
                read();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidOperationException)
            {
                problems.Add($"{what}: {e.Message}");
            }
        }

        using var userRoot = userSid is null ? Win32Registry.CurrentUser : Win32Registry.Users.OpenSubKey(userSid);
        var profile = userSid is null ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : ProfileOf(userSid);
        if (userRoot is null)
        {
            problems.Add($"раздел реестра пользователя {userSid} не загружен");
        }

        // Автозапуск: Run / RunOnce.
        if (userRoot is not null)
        {
            foreach (var key in RunKeys)
            {
                Try($@"HKCU\{key}", () => Values(userRoot, key, $@"HKCU\{key}", SystemObjectKind.Autorun, objects));
            }

            Try(@"HKCU\Environment", () => Values(userRoot, "Environment", @"HKCU\Environment", SystemObjectKind.Environment, objects));
        }

        foreach (var key in MachineRunKeys)
        {
            Try($@"HKLM\{key}", () => Values(Win32Registry.LocalMachine, key, $@"HKLM\{key}", SystemObjectKind.Autorun, objects));
        }

        Try(@"HKLM\…\Session Manager\Environment", () => Values(Win32Registry.LocalMachine, MachineEnvironment, $@"HKLM\{MachineEnvironment}", SystemObjectKind.Environment, objects));

        // Автозапуск: папки «Автозагрузка».
        if (profile is not null)
        {
            Try("папка «Автозагрузка» пользователя", () => Startup(Path.Combine(profile, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup"), objects));
            Try("глобальные пакеты npm", () => NpmPackages(Path.Combine(profile, @"AppData\Roaming\npm\node_modules"), objects));
        }

        Try("общая папка «Автозагрузка»", () => Startup(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs\StartUp"), objects));
        Try("службы", () => Services(objects));
        Try("задачи планировщика", () => Tasks(tasksFolder ?? Path.Combine(Environment.SystemDirectory, "Tasks"), objects, problems));

        return new SystemSnapshot(DateTime.UtcNow, objects, problems);
    }

    /// <summary>Папка профиля пользователя по SID (ProfileList).</summary>
    public static string? ProfileOf(string sid)
    {
        using var key = Win32Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
        return key?.GetValue("ProfileImagePath") as string is { } path ? Environment.ExpandEnvironmentVariables(path) : null;
    }

    private static void Values(RegistryKey root, string path, string displayKey, SystemObjectKind kind, List<SystemObject> objects)
    {
        using var key = root.OpenSubKey(path);
        if (key is null)
        {
            return;
        }

        foreach (var name in key.GetValueNames())
        {
            var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            var text = value switch
            {
                string s => s,
                string[] lines => string.Join(';', lines),
                byte[] bytes => Convert.ToHexString(bytes),
                null => string.Empty,
                _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
            };
            var label = name.Length == 0 ? "(по умолчанию)" : name;
            objects.Add(new SystemObject(kind, $@"{displayKey}\{label}", text, displayKey, name));
        }
    }

    private static void Startup(string folder, List<SystemObject> objects)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(folder))
        {
            if (Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var info = new FileInfo(file);
            objects.Add(new SystemObject(
                SystemObjectKind.Autorun,
                file,
                string.Create(CultureInfo.InvariantCulture, $"{info.Length} байт, изменён {info.LastWriteTimeUtc:O}"),
                FilePath: file));
        }
    }

    private static void Services(List<SystemObject> objects)
    {
        using var services = Win32Registry.LocalMachine.OpenSubKey(ServicesKey);
        if (services is null)
        {
            return;
        }

        foreach (var name in services.GetSubKeyNames())
        {
            using var service = services.OpenSubKey(name);
            if (service?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string image)
            {
                continue;
            }

            // Только службы Win32 (не драйверы): 0x10 — свой процесс, 0x20 — общий; 0x50/0x60 — пользовательские.
            var type = service.GetValue("Type") is int t ? t : 0;
            if ((type & 0x30) == 0)
            {
                continue;
            }

            var start = service.GetValue("Start") is int s ? s : -1;
            var startText = start switch
            {
                2 => "автоматически",
                3 => "вручную",
                4 => "отключена",
                _ => start.ToString(CultureInfo.InvariantCulture),
            };
            objects.Add(new SystemObject(
                SystemObjectKind.Service,
                $"Служба {name}",
                $"{image} · запуск: {startText}",
                $@"HKLM\{ServicesKey}\{name}"));
        }
    }

    private static void Tasks(string folder, List<SystemObject> objects, List<string> problems)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var unreadable = 0;
        var found = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
        {
            var name = Path.GetRelativePath(folder, file);
            string value;
            try
            {
                value = TaskAction(XDocument.Load(file));
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Xml.XmlException)
            {
                unreadable++;
                value = string.Create(CultureInfo.InvariantCulture, $"изменена {File.GetLastWriteTimeUtc(file):O}");
            }

            objects.Add(new SystemObject(SystemObjectKind.ScheduledTask, $@"Задача \{name}", value, FilePath: file));
            found++;
        }

        if (found == 0)
        {
            problems.Add("задачи планировщика не прочитаны: нет доступа к папке задач (нужны права администратора)");
        }

        if (unreadable > 0)
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture, $"задач планировщика без доступа к содержимому: {unreadable} (сравниваются по времени изменения)"));
        }
    }

    /// <summary>Действия задачи: команды Exec с аргументами, иначе — обработчики COM.</summary>
    internal static string TaskAction(XDocument document)
    {
        var actions = document.Descendants().Where(e => e.Name.LocalName == "Exec")
            .Select(e => string.Join(' ', ExecParts
                .Select(n => e.Elements().FirstOrDefault(x => x.Name.LocalName == n)?.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))))
            .Concat(document.Descendants().Where(e => e.Name.LocalName == "ClassId").Select(e => $"COM {e.Value}"))
            .ToList();
        var enabled = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "Enabled")?.Value;
        var state = enabled == "false" ? " · отключена" : string.Empty;
        return string.Join(" ; ", actions) + state;
    }

    private static void NpmPackages(string folder, List<SystemObject> objects)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(folder))
        {
            var name = Path.GetFileName(directory);
            var packages = name.StartsWith('@') ? Directory.EnumerateDirectories(directory) : [directory];
            foreach (var package in packages)
            {
                var id = name.StartsWith('@') ? $"{name}/{Path.GetFileName(package)}" : name;
                objects.Add(new SystemObject(SystemObjectKind.GlobalPackage, $"npm -g {id}", Version(package) ?? "?", FilePath: package));
            }
        }
    }

    private static string? Version(string package)
    {
        var manifest = Path.Combine(package, "package.json");
        if (!File.Exists(manifest))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifest));
            return document.RootElement.TryGetProperty("version", out var version) ? version.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
