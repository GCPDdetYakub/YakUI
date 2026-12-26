using System.Globalization;
using System.IO.Compression;
using System.Text;
using YakUI.Core.Compat;

namespace YakUI.Core.Install;

/// <summary>Тип строки «Поделиться» (FR-106; термины FR-55c).</summary>
public enum ShareKind
{
    /// <summary>В <c>packages</c>, имя есть в каталоге — получатель скачивает с сервера.</summary>
    Package,

    /// <summary>В <c>packages</c>, имени в каталоге нет.</summary>
    LocalPackage,

    /// <summary>В <c>Libraries</c> или своей папке через <c>.ghlink</c>.</summary>
    Manual,
}

/// <summary>Строка списка «Поделиться»: имя, версия, тип, место (только у manual: «Libraries», «своя папка»).</summary>
public sealed record ShareEntry(string Name, string? Version, ShareKind Kind, string? Place = null);

/// <summary>Файл плагина в архиве «Поделиться»: путь на диске и путь внутри архива.</summary>
public sealed record ShareFile(string Path, string EntryName);

/// <summary>Что положить в архив по строке: local package — папка версии (в <c>.yak</c>), manual — файлы плагина и его <c>.ghuser</c>.</summary>
/// <param name="Tag">Тег дистрибутива для имени <c>&lt;Имя&gt;-&lt;версия&gt;-&lt;тег&gt;.yak</c>; null — <c>any-any</c>.</param>
public sealed record ShareItem(ShareEntry Entry, string? VersionDirectory, IReadOnlyList<ShareFile> Files, string? Tag = null);

/// <summary>
/// FR-106 «Поделиться»: (1) «Список» — <c>.txt</c>: заголовок <c># YakUI · Rhino &lt;N&gt; · &lt;дата&gt;</c>, строки
/// <c>&lt;Имя&gt; &lt;версия&gt;</c>, разделы <c># local package</c> и <c># manual</c> (с местом); (2) «Архив» — <c>.zip</c>:
/// <c>plugins.txt</c>, <c>packages\*.yak</c> (только local package: zip папки версии с <c>manifest.yml</c> в корне, без
/// <c>yak build</c> и без запуска кода), <c>manual\&lt;Имя&gt;\…</c>. Пакеты из каталога — только строкой (лицензии).
/// </summary>
public static class ShareList
{
    public const string ListEntryName = "plugins.txt";
    private const string Header = "# YakUI";
    private const string LocalSection = "# local package";
    private const string ManualSection = "# manual";

    public static string Format(int rhinoMajor, DateTime date, IEnumerable<ShareEntry> entries)
    {
        var list = entries.ToList();
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Header} · Rhino {rhinoMajor} · {date:yyyy-MM-dd}").Append('\n');
        foreach (var e in list.Where(e => e.Kind == ShareKind.Package).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            sb.Append(Line(e)).Append('\n');
        if (list.Any(e => e.Kind == ShareKind.LocalPackage))
        {
            sb.Append('\n').Append(LocalSection).Append('\n');
            foreach (var e in list.Where(e => e.Kind == ShareKind.LocalPackage).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                sb.Append(Line(e)).Append('\n');
        }

        if (list.Any(e => e.Kind == ShareKind.Manual))
        {
            sb.Append('\n').Append(ManualSection).Append('\n');
            foreach (var e in list.Where(e => e.Kind == ShareKind.Manual).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                sb.Append(Line(e)).Append(e.Place is { } p ? $" ({p})" : "").Append('\n');
        }

        return sb.ToString();
    }

    private static string Line(ShareEntry e) => e.Version is { Length: > 0 } v ? $"{e.Name} {v}" : e.Name;

    /// <summary>Разбор списка; null — это не список YakUI (нет заголовка <c># YakUI</c>).</summary>
    public static (int? RhinoMajor, IReadOnlyList<ShareEntry> Entries)? Parse(string text)
    {
        var lines = text.TrimStart('﻿').Split('\n').Select(l => l.TrimEnd('\r').Trim()).ToList();
        var first = lines.FirstOrDefault(l => l.Length > 0);
        if (first is null || !first.StartsWith(Header, StringComparison.OrdinalIgnoreCase))
            return null;
        int? major = null;
        var rh = first.IndexOf("Rhino ", StringComparison.OrdinalIgnoreCase);
        if (rh >= 0 && int.TryParse(new string(first[(rh + 6)..].TakeWhile(char.IsDigit).ToArray()), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m))
            major = m;

        var kind = ShareKind.Package;
        var entries = new List<ShareEntry>();
        foreach (var line in lines.SkipWhile(l => l != first).Skip(1))
        {
            if (line.Length == 0)
                continue;
            if (line.StartsWith('#'))
            {
                if (line.Equals(LocalSection, StringComparison.OrdinalIgnoreCase))
                    kind = ShareKind.LocalPackage;
                else if (line.Equals(ManualSection, StringComparison.OrdinalIgnoreCase))
                    kind = ShareKind.Manual;
                continue;
            }

            var body = line;
            string? place = null;
            if (kind == ShareKind.Manual && body.EndsWith(')') && body.LastIndexOf(" (", StringComparison.Ordinal) is var open and > 0)
            {
                place = body[(open + 2)..^1];
                body = body[..open];
            }

            var space = body.LastIndexOf(' ');
            var (name, version) = space > 0 && char.IsDigit(body[space + 1]) ? (body[..space].Trim(), body[(space + 1)..].Trim()) : (body.Trim(), (string?)null);
            entries.Add(new ShareEntry(name, version, kind, place));
        }

        return (major, entries);
    }

    /// <summary>
    /// Архив «Поделиться»: <c>plugins.txt</c>, <c>packages\&lt;Имя&gt;-&lt;версия&gt;.yak</c> (package и local package — zip папки
    /// активной версии с <c>manifest.yml</c>), <c>manual\&lt;Имя&gt;\…</c>.
    /// </summary>
    public static void WriteArchive(string zipPath, int rhinoMajor, DateTime date, IReadOnlyList<ShareItem> items)
    {
        var temp = zipPath + ".tmp";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry(ListEntryName).Open(), new UTF8Encoding(false)))
                w.Write(Format(rhinoMajor, date, items.Select(i => i.Entry)));

            foreach (var item in items)
            {
                if (item.Entry.Kind is ShareKind.LocalPackage or ShareKind.Package && item.VersionDirectory is { } dir && Directory.Exists(dir))
                {
                    var entry = zip.CreateEntry($"packages/{YakFileName(item)}", CompressionLevel.NoCompression);
                    using var yakStream = entry.Open();
                    WriteYak(yakStream, dir, item.Entry);
                }
                else if (item.Entry.Kind == ShareKind.Manual)
                {
                    foreach (var f in item.Files.Where(f => File.Exists(f.Path)))
                        zip.CreateEntryFromFile(f.Path, $"manual/{Safe(item.Entry.Name)}/{f.EntryName.Replace('\\', '/')}");
                }
            }
        }

        File.Move(temp, zipPath, overwrite: true);
    }

    /// <summary>Стандартное имя <c>.yak</c> в архиве: <c>&lt;Имя&gt;-&lt;версия&gt;-&lt;тег&gt;.yak</c> (тег по умолчанию — <c>any-any</c>).</summary>
    public static string YakFileName(ShareItem item) =>
        $"{Safe(item.Entry.Name)}-{Safe(item.Entry.Version ?? "0")}-{Safe(item.Tag is { Length: > 0 } t ? t : DistributionTag.AnyAny.Original)}.yak";

    /// <summary>
    /// Тег дистрибутива из имени файла каталога (<c>name-1.2.3-rh8_0-any.yak</c>): для цели — нативный, иначе самый новый
    /// совместимый снизу, иначе первый.
    /// </summary>
    public static string? TagFromCatalog(IReadOnlyList<string> filenames, int rhinoMajor)
    {
        var tags = filenames.Select(f => Path.GetFileNameWithoutExtension(f)).Select(f => f.LastIndexOf("-rh", StringComparison.OrdinalIgnoreCase) is var i and >= 0
                ? f[(i + 1)..]
                : f.EndsWith("-any-any", StringComparison.OrdinalIgnoreCase) ? "any-any" : null)
            .Where(t => t is not null).Select(t => DistributionTag.Parse(t)).Where(t => t.Platform != DistributionPlatform.Mac).ToList();
        return (tags.FirstOrDefault(t => t.RhinoMajor == rhinoMajor)
                ?? tags.Where(t => t.RhinoMajor < rhinoMajor).MaxBy(t => t.RhinoMajor)
                ?? tags.FirstOrDefault())?.Original;
    }

    /// <summary>Папка версии → <c>.yak</c> (zip с <c>manifest.yml</c> в корне; нет — минимальный по имени и версии).</summary>
    private static void WriteYak(Stream output, string versionDirectory, ShareEntry entry)
    {
        using var yak = new ZipArchive(output, ZipArchiveMode.Create);
        var root = Path.GetFullPath(versionDirectory).TrimEnd('\\') + "\\";
        var hasManifest = false;
        foreach (var file in Directory.EnumerateFiles(versionDirectory, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetFullPath(file)[root.Length..].Replace('\\', '/');
            hasManifest |= rel.Equals("manifest.yml", StringComparison.OrdinalIgnoreCase);
            yak.CreateEntryFromFile(file, rel);
        }

        if (!hasManifest)
        {
            using var w = new StreamWriter(yak.CreateEntry("manifest.yml").Open(), new UTF8Encoding(false));
            w.Write(ThirdPartyPlugin.ManifestYaml(new PluginPassport(entry.Name, entry.Version ?? "0.0.1", PluginVersionSource.Draft, null, [], null)));
        }
    }

    /// <summary>Архив «Поделиться» узнаётся по <c>plugins.txt</c> в корне; null — не он.</summary>
    public static string? ReadArchiveList(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.Equals(ListEntryName, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
                return null;
            using var r = new StreamReader(entry.Open());
            return r.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Распаковать архив «Поделиться» с защитой от zip-slip и лимитами (NFR-04), как установщик.</summary>
    public static void ExtractArchive(string zipPath, string destination) =>
        BuiltInInstaller.Extract(zipPath, destination, new ExtractLimits());

    private static string Safe(string s) => ThirdPartyPlugin.SafeName(s);
}
