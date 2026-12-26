using System.Xml;
using System.Xml.Linq;

namespace YakUI.Core.Install;

/// <summary>
/// Настройки Grasshopper (<c>%APPDATA%\Grasshopper\grasshopper_kernel.xml</c>), только чтение (FR-57): файл не изменяется.
/// </summary>
public static class GrasshopperSettings
{
    public const string FileName = "grasshopper_kernel.xml";

    /// <summary>
    /// Дополнительные папки сборок — <c>&lt;item name="Assemblies:Folders" type_name="gh_string"&gt;</c>. Формат списка внутри
    /// строки не подтверждён на заполненном файле, поэтому разделителями считаются <c>;</c>, <c>|</c> и перевод строки;
    /// пустые и несуществующие папки отбрасываются. Файла нет или он не читается — пустой список.
    /// </summary>
    public static IReadOnlyList<string> ReadAssemblyFolders(string kernelXml)
    {
        try
        {
            if (!File.Exists(kernelXml))
                return [];
            using var stream = new FileStream(kernelXml, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var doc = XDocument.Load(stream);
            var value = doc.Descendants("item")
                .FirstOrDefault(e => (string?)e.Attribute("name") == "Assemblies:Folders")?.Value;
            return ParseFolders(value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<string> ParseFolders(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([';', '|', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p.Trim('"'))
                .Where(p => p.Length > 0 && Path.IsPathFullyQualified(p) && Directory.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
}
