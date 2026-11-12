using System.Runtime.InteropServices;

namespace Sak.Collectors.Catalog;

/// <summary>Строки пакетов MSIX вида <c>ms-resource:…</c> и <c>@{…}</c>, переведённые на язык системы.</summary>
internal static partial class IndirectString
{
    private const string ResourcePrefix = "ms-resource:";

    /// <summary>
    /// Ссылка на ресурс пакета для <c>SHLoadIndirectString</c>; <c>null</c>, если значение — обычный текст.
    /// </summary>
    internal static string? ToSource(string value, string packageFullName, string packageName)
    {
        if (value.StartsWith("@{", StringComparison.Ordinal))
        {
            return value;
        }

        if (!value.StartsWith(ResourcePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var key = value[ResourcePrefix.Length..];
        string uri;
        if (key.StartsWith("//", StringComparison.Ordinal))
        {
            uri = ResourcePrefix + key;
        }
        else
        {
            if (!key.StartsWith('/'))
            {
                key = "/" + key;
            }

            // Короткая форма «ms-resource:AppName» означает ресурс в Resources.
            if (!key.Contains("resources", StringComparison.OrdinalIgnoreCase))
            {
                key = "/Resources" + key;
            }

            uri = $"{ResourcePrefix}//{packageName}{key}";
        }

        return $"@{{{packageFullName}? {uri}}}";
    }

    /// <summary>Текст строки; для ссылки на ресурс — перевод или <c>null</c>, если ресурс не найден.</summary>
    public static string? Resolve(string value, string packageFullName, string packageName)
    {
        if (ToSource(value, packageFullName, packageName) is not { } source)
        {
            return value;
        }

        var buffer = new char[1024];
        if (SHLoadIndirectString(source, buffer, buffer.Length, 0) != 0)
        {
            return null;
        }

        var end = Array.IndexOf(buffer, '\0');
        var text = new string(buffer, 0, end >= 0 ? end : buffer.Length).Trim();
        return text.Length == 0 || text.StartsWith(ResourcePrefix, StringComparison.OrdinalIgnoreCase) ? null : text;
    }

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHLoadIndirectString(string source, [Out] char[] output, int outputLength, nint reserved);
}
