using System.Diagnostics;
using System.Text.Json;
using Sak.Core.Correlation;
using Sak.Core.Ipc;

namespace Sak.HookBridge;

/// <summary>
/// Мост между хуками ИИ-агента и службой Sak (AGT-04). Claude Code вызывает программу перед
/// инструментом (PreToolUse), после него (PostToolUse) и при запросе пользователя
/// (UserPromptSubmit) и передаёт JSON в stdin. Мост отправляет службе намерение и цепочку
/// своих предков — по ней служба находит сессию.
/// </summary>
/// <remarks>
/// <para>Перед инструментом мост проверяет действие политикой чувствительных зон (AGT-13,
/// <see cref="HookPolicy"/>) прямо здесь, без службы: защита работает, даже если служба
/// остановлена. Нарушение → код выхода 2 и причина в stderr: Claude Code отменяет инструмент и
/// передаёт причину агенту. С ключом <c>--observe-only</c> нарушение только записывается.</para>
/// <para>Во всём остальном мост не мешает агенту: код выхода 0, ошибки — только в stderr,
/// ожидание службы — 150 мс.</para>
/// </remarks>
internal static class Program
{
    /// <summary>
    /// Ожидание канала. Хук вызывается дважды на каждый инструмент агента: без службы мост не
    /// должен задерживать агента; служба на той же машине отвечает за миллисекунды.
    /// </summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(150);

    /// <summary>Код выхода, по которому Claude Code отменяет инструмент и передаёт stderr агенту.</summary>
    private const int BlockExitCode = 2;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var observeOnly = args.Contains("--observe-only");
        var timer = Stopwatch.StartNew();
        var verdict = HookVerdict.Allow;
        try
        {
            var payload = await Console.In.ReadToEndAsync().ConfigureAwait(false);
            if (HookIntent.Parse(payload, DateTime.UtcNow, Environment.CurrentDirectory) is not { } intent)
            {
                return 0;
            }

            if (intent.Phase == "pre")
            {
                var (tool, text) = HookIntent.PolicyInput(payload);
                verdict = HookPolicy.Evaluate(tool, text, intent.WorkingDirectory ?? Environment.CurrentDirectory);
            }

            var decision = verdict.Block ? $"{(observeOnly ? "observed" : "blocked")}: {verdict.Rule}: {verdict.Reason}" : null;
            var request = intent with { Ancestors = ProcessChain.Ancestors(Environment.ProcessId, depth: 8), Decision = decision };
            try
            {
                await new ServiceClient(ConnectTimeout).SendAsync("intent.add", request).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Служба недоступна — блокировка всё равно действует.
            catch (Exception e)
#pragma warning restore CA1031
            {
                await Console.Error.WriteLineAsync($"[sak-hook] намерение не передано: {e.Message} ({timer.ElapsedMilliseconds} мс)").ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // Мост не должен ломать работу агента ни при какой ошибке.
        catch (Exception e)
#pragma warning restore CA1031
        {
            await Console.Error.WriteLineAsync($"[sak-hook] ошибка: {e.Message}").ConfigureAwait(false);
            return 0;
        }

        if (verdict.Block && !observeOnly)
        {
            await Console.Error.WriteLineAsync(HookPolicy.Message(verdict)).ConfigureAwait(false);
            return BlockExitCode;
        }

        return 0;
    }
}

/// <summary>Разбор JSON хука Claude Code в намерение.</summary>
internal static class HookIntent
{
    private const int MaxSummary = 400;
    private const int MaxField = 300;

    // Длинные поля инструментов (содержимое файлов, заменяемый текст) в базу не пишутся целиком.
    private static readonly string[] BulkFields = ["content", "new_string", "old_string", "edits", "new_source"];

    // Без экранирования кириллицы: подробности читает человек в отчёте.
    private static readonly JsonSerializerOptions DetailsJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IntentArgs? Parse(string json, DateTime nowUtc, string fallbackDirectory)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var hookEvent = Text(root, "hook_event_name") ?? "PreToolUse";
        var cwd = Text(root, "cwd") ?? fallbackDirectory;
        if (hookEvent == "UserPromptSubmit")
        {
            return new IntentArgs(nowUtc, "claude-code", "prompt", "Prompt", Truncate(Text(root, "prompt") ?? string.Empty, MaxSummary), null, cwd, []);
        }

        var phase = hookEvent switch
        {
            "PreToolUse" => "pre",
            "PostToolUse" => "post",
            _ => hookEvent,
        };
        var tool = Text(root, "tool_name") ?? "?";
        var input = root.TryGetProperty("tool_input", out var i) && i.ValueKind == JsonValueKind.Object ? i : default;
        return new IntentArgs(nowUtc, "claude-code", phase, tool, Truncate(Summary(tool, input), MaxSummary), Details(input), cwd, []);
    }

    /// <summary>Инструмент и полный текст для политики: команда оболочки или пути и шаблоны файловых инструментов.</summary>
    internal static (string Tool, string Text) PolicyInput(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var tool = Text(root, "tool_name") ?? "?";
        if (!root.TryGetProperty("tool_input", out var input) || input.ValueKind != JsonValueKind.Object)
        {
            return (tool, string.Empty);
        }

        string[] keys = tool switch
        {
            "Bash" or "PowerShell" => ["command"],
            "Edit" or "Write" or "Read" or "MultiEdit" => ["file_path"],
            "NotebookEdit" => ["notebook_path"],
            "Glob" or "Grep" => ["path", "pattern"],
            _ => [],
        };
        return (tool, string.Join(' ', keys.Select(k => Text(input, k)).OfType<string>()));
    }

    internal static string Summary(string tool, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        string[] keys = tool switch
        {
            "Bash" or "PowerShell" => ["command"],
            "Edit" or "Write" or "Read" or "MultiEdit" => ["file_path"],
            "NotebookEdit" => ["notebook_path"],
            "Glob" or "Grep" => ["pattern", "path"],
            "WebFetch" => ["url"],
            "WebSearch" => ["query"],
            "Task" or "Agent" => ["description"],
            _ => [],
        };
        var parts = keys.Select(k => Text(input, k)).OfType<string>().ToList();
        if (parts.Count > 0)
        {
            return string.Join(" · ", parts);
        }

        return input.EnumerateObject().Select(p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null).OfType<string>().FirstOrDefault() ?? string.Empty;
    }

    internal static string? Details(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var shortened = new Dictionary<string, object?>();
        foreach (var property in input.EnumerateObject())
        {
            shortened[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String when BulkFields.Contains(property.Name) =>
                    $"[{property.Value.GetString()!.Length} символов]",
                JsonValueKind.String => Truncate(property.Value.GetString()!, MaxField),
                JsonValueKind.Array or JsonValueKind.Object when BulkFields.Contains(property.Name) => "[…]",
                JsonValueKind.Array or JsonValueKind.Object => Truncate(property.Value.GetRawText(), MaxField),
                JsonValueKind.Number => property.Value.GetRawText(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            };
        }

        return JsonSerializer.Serialize(shortened, DetailsJson);
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Truncate(string text, int max) => text.Length <= max ? text : string.Concat(text.AsSpan(0, max), "…");
}
