using System.Xml;
using System.Xml.Linq;

namespace Sak.Collectors.Catalog;

/// <summary>Сведения из <c>AppxManifest.xml</c>, нужные каталогу.</summary>
/// <param name="HasVisibleApps">
/// В пакете есть приложение, видимое в меню «Пуск». Пакеты без таких приложений (расширения
/// проводника, служебные компоненты) не показываются — как и в «Параметрах».
/// </param>
internal sealed record MsixManifest(string? DisplayName, string? PublisherDisplayName, string? Logo, bool IsFramework, bool HasVisibleApps)
{
    public static MsixManifest Parse(string xml)
    {
        var document = XDocument.Parse(xml, LoadOptions.None);
        var package = document.Root ?? throw new XmlException("Пустой манифест.");
        var properties = Child(package, "Properties");

        var applications = Child(package, "Applications")?.Elements().Where(e => e.Name.LocalName == "Application").ToList() ?? [];
        var visible = applications.Any(app =>
        {
            var visual = app.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
            var entry = visual?.Attribute("AppListEntry")?.Value;
            return !string.Equals(entry, "none", StringComparison.OrdinalIgnoreCase);
        });

        return new MsixManifest(
            Value(properties, "DisplayName"),
            Value(properties, "PublisherDisplayName"),
            Value(properties, "Logo"),
            string.Equals(Value(properties, "Framework"), "true", StringComparison.OrdinalIgnoreCase),
            visible);
    }

    private static XElement? Child(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    private static string? Value(XElement? parent, string localName) =>
        parent is not null && Child(parent, localName)?.Value.Trim() is { Length: > 0 } value ? value : null;
}
