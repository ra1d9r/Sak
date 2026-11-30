using System.ComponentModel;
using System.Diagnostics;

namespace Sak.Cli.Probe;

/// <summary>Запуск наблюдаемой программы для <c>sak probe --run</c>.</summary>
internal static class TargetLauncher
{
    private const int ErrorFileNotFound = 2;

    /// <summary>
    /// Запускает команду потомком Sak в текущей папке и консоли. Если исполняемый файл не найден
    /// напрямую (например, <c>npm</c> — это <c>npm.cmd</c>), команда выполняется через <c>cmd /c</c>.
    /// </summary>
    public static Process Start(string command)
    {
        var (file, arguments) = Split(command);
        try
        {
            return Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false })
                ?? throw new InvalidOperationException($"Не удалось запустить «{command}».");
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorFileNotFound)
        {
            var shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            return Process.Start(new ProcessStartInfo(shell, $"/d /s /c \"{command}\"") { UseShellExecute = false })
                ?? throw new InvalidOperationException($"Не удалось запустить «{command}».");
        }
    }

    /// <summary>Делит командную строку на исполняемый файл и аргументы (первое слово или строка в кавычках).</summary>
    internal static (string File, string Arguments) Split(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        var text = command.Trim();
        if (text[0] == '"')
        {
            var close = text.IndexOf('"', 1);
            return close < 0
                ? (text[1..], string.Empty)
                : (text[1..close], text[(close + 1)..].TrimStart());
        }

        var space = text.IndexOfAny([' ', '\t']);
        return space < 0 ? (text, string.Empty) : (text[..space], text[(space + 1)..].TrimStart());
    }
}
