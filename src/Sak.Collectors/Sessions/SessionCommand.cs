namespace Sak.Collectors.Sessions;

/// <summary>
/// Команда сессии: что запускать. Исполняемый файл (<c>.exe</c>, <c>.com</c>), найденный по пути
/// или в PATH, запускается напрямую; остальное (<c>npm</c> — это <c>npm.cmd</c>, встроенные
/// команды) — через <c>cmd /d /s /c</c>.
/// </summary>
/// <param name="Program">Имя программы для списка сессий: <c>claude</c>, <c>npm</c>.</param>
/// <param name="ImagePath">Полный путь запускаемого файла.</param>
/// <param name="CommandLine">Командная строка для CreateProcess.</param>
public sealed record SessionCommand(string Program, string ImagePath, string CommandLine)
{
    private static readonly string[] DirectExtensions = [".exe", ".com"];

    public static SessionCommand Resolve(string command, string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var (file, arguments) = Split(command);
        var program = Path.GetFileNameWithoutExtension(file);
        if (Find(file, workingDirectory) is { } exe)
        {
            var line = arguments.Length == 0 ? Quote(exe) : $"{Quote(exe)} {arguments}";
            return new SessionCommand(program, exe, line);
        }

        var shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        return new SessionCommand(program, shell, $"{Quote(shell)} /d /s /c \"{command.Trim()}\"");
    }

    /// <summary>Делит командную строку на файл и аргументы (первое слово или строка в кавычках).</summary>
    internal static (string File, string Arguments) Split(string command)
    {
        var text = command.Trim();
        if (text[0] == '"')
        {
            var close = text.IndexOf('"', 1);
            return close < 0 ? (text[1..], string.Empty) : (text[1..close], text[(close + 1)..].TrimStart());
        }

        var space = text.IndexOfAny([' ', '\t']);
        return space < 0 ? (text, string.Empty) : (text[..space], text[(space + 1)..].TrimStart());
    }

    private static string? Find(string file, string workingDirectory)
    {
        var extension = Path.GetExtension(file);
        if (extension.Length > 0 && !DirectExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var names = extension.Length > 0 ? [file] : DirectExtensions.Select(e => file + e).ToArray();
        if (file.Contains('\\') || file.Contains('/'))
        {
            return names.Select(n => Path.GetFullPath(n, workingDirectory)).FirstOrDefault(File.Exists);
        }

        var folders = new[] { workingDirectory }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        foreach (var folder in folders)
        {
            foreach (var name in names)
            {
                try
                {
                    var candidate = Path.Combine(Environment.ExpandEnvironmentVariables(folder), name);
                    if (File.Exists(candidate))
                    {
                        return Path.GetFullPath(candidate);
                    }
                }
                catch (ArgumentException)
                {
                    // Битая запись PATH.
                }
            }
        }

        return null;
    }

    private static string Quote(string path) => path.Contains(' ') ? $"\"{path}\"" : path;
}
