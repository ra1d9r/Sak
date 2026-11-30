using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sak.Cli.Hooks;

/// <summary>
/// <c>sak hooks install|uninstall|show</c>: хуки Claude Code, передающие намерения агента
/// в Sak через <c>sak-hook.exe</c> (AGT-04).
/// </summary>
/// <remarks>
/// Пишется в пользовательские настройки Claude Code (<c>~/.claude/settings.json</c>) или,
/// с <c>--project</c>, в <c>.claude/settings.local.json</c> текущей папки. Чужие хуки сохраняются;
/// перед изменением делается копия <c>settings.json.sak-backup</c>. Хуки Sak узнаются по
/// <c>sak-hook</c> в команде.
/// </remarks>
internal static class HookCommands
{
    internal static readonly string[] Events = ["PreToolUse", "PostToolUse", "UserPromptSubmit"];
    private const string Marker = "sak-hook";

    public static Command Create()
    {
        var project = new Option<bool>("--project") { Description = "Только для текущей папки (.claude/settings.local.json), а не для всех проектов" };

        var observe = new Option<bool>("--observe-only") { Description = "Только записывать команды агента, ничего не блокировать" };
        var install = new Command("install", "Подключить хуки Sak к Claude Code (блокируют действия, нарушающие правила чувствительных зон)") { project, observe };
        install.SetAction(result => Change(result.GetValue(project), add: true, result.GetValue(observe)));

        var uninstall = new Command("uninstall", "Убрать хуки Sak из настроек Claude Code") { project };
        uninstall.SetAction(result => Change(result.GetValue(project), add: false, observeOnly: false));

        var show = new Command("show", "Показать настройки хуков, которые добавит install");
        show.SetAction(_ =>
        {
            var root = new JsonObject();
            Apply(root, HookCommand(), add: true);
            Console.WriteLine(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 0;
        });

        return new Command("hooks", "Хуки Claude Code: команды агента рядом с событиями (AGT-04)") { install, uninstall, show };
    }

    /// <summary>Команда хука: путь к <c>sak-hook.exe</c> рядом с <c>sak.exe</c>, через «/» — понимают и cmd, и bash.</summary>
    internal static string HookCommand(bool observeOnly = false) =>
        $"\"{Path.Combine(AppContext.BaseDirectory, "sak-hook.exe").Replace('\\', '/')}\"" + (observeOnly ? " --observe-only" : string.Empty);

    /// <summary>Добавляет или убирает хуки Sak в объекте настроек. Возвращает, изменилось ли что-то.</summary>
    internal static bool Apply(JsonObject settings, string command, bool add)
    {
        var changed = false;
        if (settings["hooks"] is not JsonObject hooks)
        {
            if (!add)
            {
                return false;
            }

            settings["hooks"] = hooks = [];
        }

        foreach (var name in Events)
        {
            if (hooks[name] is not JsonArray groups)
            {
                if (!add)
                {
                    continue;
                }

                hooks[name] = groups = [];
            }

            // Убрать прежние хуки Sak (в том числе со старым путём), чужие не трогать.
            foreach (var group in groups.OfType<JsonObject>().ToList())
            {
                if (group["hooks"] is JsonArray entries)
                {
                    foreach (var entry in entries.Where(IsSak).ToList())
                    {
                        entries.Remove(entry);
                        changed = true;
                    }

                    if (entries.Count == 0)
                    {
                        groups.Remove(group);
                    }
                }
            }

            if (add)
            {
                var group = new JsonObject
                {
                    ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = command, ["timeout"] = 5 }),
                };
                if (name != "UserPromptSubmit")
                {
                    group["matcher"] = "*";
                }

                groups.Add(group);
                changed = true;
            }

            if (groups.Count == 0)
            {
                hooks.Remove(name);
            }
        }

        if (hooks.Count == 0)
        {
            settings.Remove("hooks");
        }

        return changed;
    }

    private static bool IsSak(JsonNode? entry) =>
        entry is JsonObject o && o["command"]?.GetValue<string>() is { } c && c.Contains(Marker, StringComparison.OrdinalIgnoreCase);

    private static int Change(bool project, bool add, bool observeOnly)
    {
        var path = project
            ? Path.Combine(Environment.CurrentDirectory, ".claude", "settings.local.json")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");
        if (add && !File.Exists(Path.Combine(AppContext.BaseDirectory, "sak-hook.exe")))
        {
            Console.Error.WriteLine("sak hooks: рядом с sak.exe нет sak-hook.exe.");
            return 1;
        }

        JsonObject settings;
        try
        {
            settings = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? [] : [];
        }
        catch (JsonException e)
        {
            Console.Error.WriteLine($"sak hooks: {path} — не JSON ({e.Message}); файл не изменён.");
            return 1;
        }

        if (!Apply(settings, HookCommand(observeOnly), add))
        {
            Console.WriteLine(add ? "Хуки уже подключены." : "Хуков Sak в настройках нет.");
            return 0;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            File.Copy(path, path + ".sak-backup", overwrite: true);
        }

        File.WriteAllText(path, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Console.WriteLine(add
            ? $"Хуки Sak подключены: {path}. Действуют в новых сессиях Claude Code."
            : $"Хуки Sak убраны: {path}.");
        return 0;
    }
}
