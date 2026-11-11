namespace Sak.HookBridge;

/// <summary>
/// Мост между хуками ИИ-агента и службой Sak.
/// Агент вызывает эту программу и передаёт JSON с описанием действия в stdin.
/// Пока программа только выводит полученный JSON; передача в службу — на неделе 3.
/// </summary>
internal static class Program
{
    private static int Main()
    {
        var payload = Console.In.ReadToEnd();
        Console.Error.WriteLine($"[sak-hook] получено {payload.Length} символов");
        Console.Error.WriteLine(payload);

        // 0 — не вмешиваться в работу агента.
        return 0;
    }
}
