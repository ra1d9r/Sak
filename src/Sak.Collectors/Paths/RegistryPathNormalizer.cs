using System.Globalization;
using System.Security.Principal;

namespace Sak.Collectors.Paths;

/// <summary>Нормализованный путь ключа реестра.</summary>
/// <param name="Path">Путь в привычном виде: <c>HKLM\…</c>, <c>HKCU\…</c>, <c>HKU\…</c>.</param>
/// <param name="Container">
/// Идентификатор контейнера (silo) приложения MSIX, если ключ лежит в его собственном
/// реестре, а не в настоящем разделе; иначе <c>null</c>.
/// </param>
internal readonly record struct NormalizedRegistryPath(string Path, string? Container);

/// <summary>
/// Переводит пути реестра ядра (<c>\REGISTRY\MACHINE\…</c>) в привычный вид (<c>HKLM\…</c>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>\REGISTRY\MACHINE</c> → <c>HKLM</c>; текущий набор <c>ControlSet00N</c> → <c>CurrentControlSet</c>.</item>
/// <item><c>\REGISTRY\USER\&lt;SID&gt;</c> текущего пользователя → <c>HKCU</c>,
/// <c>\REGISTRY\USER\&lt;SID&gt;_Classes</c> → <c>HKCU\Software\Classes</c>; другие пользователи → <c>HKU\…</c>.</item>
/// <item><c>\REGISTRY\WC\Silo&lt;GUID&gt;user_sid</c> — реестр пользователя внутри контейнера приложения MSIX:
/// путь → <c>HKCU\…</c>, а контейнер указывается отдельно, чтобы не выдавать его за настоящий HKCU.</item>
/// <item>Остальное (кусты приложений <c>\REGISTRY\A\…</c>, другие кусты контейнеров) не меняется.</item>
/// </list>
/// <c>HKLM\SOFTWARE\Classes</c> не сокращается до <c>HKCR</c>: HKCR — объединённое представление
/// двух мест, а путь должен указывать на одно.
/// </remarks>
internal sealed class RegistryPathNormalizer
{
    private const string Machine = @"\REGISTRY\MACHINE";
    private const string Users = @"\REGISTRY\USER";
    private const string Containers = @"\REGISTRY\WC";
    private const string ClassesSuffix = "_Classes";
    private const string SiloPrefix = "Silo";
    private const string SiloUserHive = "user_sid";
    private const int GuidLength = 36;

    private readonly string? _currentUserSid;
    private readonly string? _currentControlSet;

    /// <param name="currentUserSid">SID пользователя, чей раздел показывается как <c>HKCU</c>; <c>null</c> — никого.</param>
    /// <param name="currentControlSet">Номер текущего набора управления (<c>HKLM\SYSTEM\Select\Current</c>).</param>
    public RegistryPathNormalizer(string? currentUserSid, int? currentControlSet)
    {
        _currentUserSid = string.IsNullOrWhiteSpace(currentUserSid) ? null : currentUserSid;
        _currentControlSet = currentControlSet is > 0
            ? string.Create(CultureInfo.InvariantCulture, $@"\SYSTEM\ControlSet{currentControlSet:000}")
            : null;
    }

    /// <summary>
    /// Нормализатор для текущей системы. <paramref name="currentUserSid"/> по умолчанию —
    /// пользователь текущего процесса.
    /// </summary>
    public static RegistryPathNormalizer ForCurrentSystem(string? currentUserSid = null)
    {
        currentUserSid ??= WindowsIdentity.GetCurrent().User?.Value;
        using var select = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\Select");
        return new RegistryPathNormalizer(currentUserSid, select?.GetValue("Current") as int?);
    }

    public NormalizedRegistryPath Normalize(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (TryStripRoot(path, Machine, out var rest))
        {
            return new("HKLM" + MapControlSet(rest), null);
        }

        if (TryStripRoot(path, Users, out rest))
        {
            return new(MapUser(rest), null);
        }

        if (TryStripRoot(path, Containers, out rest) && TryMapContainer(rest, out var mapped, out var container))
        {
            return new(mapped, container);
        }

        return new(path, null);
    }

    private string MapControlSet(string rest)
    {
        if (_currentControlSet is not null && StartsWithComponent(rest, _currentControlSet))
        {
            return @"\SYSTEM\CurrentControlSet" + rest[_currentControlSet.Length..];
        }

        return rest;
    }

    private string MapUser(string rest)
    {
        if (rest.Length == 0)
        {
            return "HKU";
        }

        var (hive, tail) = SplitFirstComponent(rest);
        if (_currentUserSid is not null)
        {
            if (hive.Equals(_currentUserSid, StringComparison.OrdinalIgnoreCase))
            {
                return "HKCU" + tail;
            }

            if (hive.Length == _currentUserSid.Length + ClassesSuffix.Length
                && hive.StartsWith(_currentUserSid, StringComparison.OrdinalIgnoreCase)
                && hive.EndsWith(ClassesSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return @"HKCU\Software\Classes" + tail;
            }
        }

        return @"HKU\" + hive + tail;
    }

    /// <summary><c>\Silo&lt;GUID&gt;user_sid\x</c> → <c>HKCU\x</c> и GUID контейнера.</summary>
    private static bool TryMapContainer(string rest, out string mapped, out string container)
    {
        mapped = container = string.Empty;
        if (rest.Length == 0)
        {
            return false;
        }

        var (hive, tail) = SplitFirstComponent(rest);
        if (hive.Length != SiloPrefix.Length + GuidLength + SiloUserHive.Length
            || !hive.StartsWith(SiloPrefix, StringComparison.OrdinalIgnoreCase)
            || !hive.EndsWith(SiloUserHive, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var guid = hive.Substring(SiloPrefix.Length, GuidLength);
        if (!Guid.TryParseExact(guid, "D", out _))
        {
            return false;
        }

        mapped = "HKCU" + tail;
        container = guid.ToUpperInvariant();
        return true;
    }

    /// <summary><c>\a\b\c</c> → (<c>a</c>, <c>\b\c</c>).</summary>
    private static (string First, string Tail) SplitFirstComponent(string rest)
    {
        var end = rest.IndexOf('\\', 1);
        return end < 0 ? (rest[1..], string.Empty) : (rest[1..end], rest[end..]);
    }

    private static bool TryStripRoot(string path, string root, out string rest)
    {
        if (StartsWithComponent(path, root))
        {
            rest = path[root.Length..];
            return true;
        }

        rest = string.Empty;
        return false;
    }

    private static bool StartsWithComponent(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && (path.Length == prefix.Length || path[prefix.Length] == '\\');
}
