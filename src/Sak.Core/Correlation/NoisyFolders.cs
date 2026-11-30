namespace Sak.Core.Correlation;

/// <summary>
/// Шумные каталоги (FS-04): события внутри них хранятся сводкой по каталогу, а не по одному.
/// </summary>
/// <remarks>
/// Правило — последовательность имён папок, например <c>node_modules</c> или
/// <c>AppData\Local\Temp</c>; совпадение ищется в любом месте пути, корень сводки — путь до
/// конца совпадения включительно. Правила «только в проекте» (<c>bin</c>, <c>obj</c>, …) действуют
/// лишь внутри рабочего каталога сессии: те же имена в Program Files — установленные программы,
/// а не выход сборки, и их изменения важны.
/// </remarks>
public sealed class NoisyFolders
{
    /// <summary>Список по умолчанию; настраивается в <c>service.json</c>.</summary>
    public static readonly IReadOnlyList<NoisyFolderRule> Defaults =
    [
        new("node_modules"),
        new("__pycache__"),
        new(@".git\objects"),
        new(".venv"),
        new(@"Lib\site-packages"),
        new(".gradle"),
        new(@".nuget\packages"),
        new(@"AppData\Local\npm-cache"),
        new(@"AppData\Local\pip\cache"),
        new(@"AppData\Local\Temp"),
        new(".cache"),
        new("bin", ProjectOnly: true),
        new("obj", ProjectOnly: true),
        new("target", ProjectOnly: true),
        new("dist", ProjectOnly: true),
        new("build", ProjectOnly: true),
    ];

    private readonly (string[] Segments, bool ProjectOnly)[] _rules;

    public NoisyFolders(IEnumerable<NoisyFolderRule>? rules = null) =>
        _rules = [.. (rules ?? Defaults).Select(r => (r.Path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries), r.ProjectOnly))];

    /// <summary>Корень шумного каталога, внутри которого лежит <paramref name="path"/>; <c>null</c> — путь не шумный.</summary>
    /// <param name="workingDirectory">Рабочий каталог сессии для правил «только в проекте»; <c>null</c> — вне сессии.</param>
    public string? RootOf(string path, string? workingDirectory = null)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var segments = path.Split('\\');
        string? project = workingDirectory is null ? null : ChangeZones.WithSeparator(workingDirectory);
        var inProject = project is not null && ChangeZones.IsUnder(path, project);
        var projectDepth = inProject ? project!.TrimEnd('\\').Split('\\').Length : int.MaxValue;

        // Самое раннее совпадение: node_modules\a\node_modules\b сворачивается в первый node_modules.
        for (var i = 0; i < segments.Length - 1; i++)
        {
            foreach (var (rule, projectOnly) in _rules)
            {
                // Внутри проекта шумной может быть только папка внутри проекта: если сам проект
                // лежит, например, в AppData\Local\Temp, его файлы не сворачиваются (D-020).
                // Правила «только в проекте» вне проекта не действуют.
                if ((inProject || projectOnly) && i < projectDepth)
                {
                    continue;
                }

                if (i + rule.Length <= segments.Length - 1 && Matches(segments, i, rule))
                {
                    return string.Join('\\', segments, 0, i + rule.Length);
                }
            }
        }

        return null;
    }

    private static bool Matches(string[] segments, int start, string[] rule)
    {
        for (var j = 0; j < rule.Length; j++)
        {
            if (!segments[start + j].Equals(rule[j], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Правило шумного каталога.</summary>
/// <param name="Path">Имя папки или последовательность имён (<c>AppData\Local\Temp</c>).</param>
/// <param name="ProjectOnly">Действует только внутри рабочего каталога сессии.</param>
public sealed record NoisyFolderRule(string Path, bool ProjectOnly = false);
