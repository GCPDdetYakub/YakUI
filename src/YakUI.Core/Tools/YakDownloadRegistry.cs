using System.Globalization;
using System.Text.Json;
using YakUI.Core.Storage;

namespace YakUI.Core.Tools;

/// <summary>Сборка yak.exe, скачанная YakUI с files.mcneel.com по HTTPS (FR-10, FR-17: основание доверия неподписанному).</summary>
public sealed record YakDownloadRecord(string Path, string Version, string Rid, string Url, string Sha256, DateTimeOffset DownloadedAt);

/// <summary>Реестр скачанных YakUI сборок yak в SQLite.</summary>
public sealed class YakDownloadRegistry
{
    private readonly YakUiDatabase _db;

    public YakDownloadRegistry(YakUiDatabase db) => _db = db;

    /// <summary>Файл происхождения рядом с yak.exe: переживает карантин базы (21.7, FR-17).</summary>
    public static string SourceFileOf(string yakPath) => Path.Combine(Path.GetDirectoryName(yakPath)!, "source.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Происхождение из <c>source.json</c>; null — файла нет или он испорчен.</summary>
    public static YakDownloadRecord? ReadSource(string yakPath)
    {
        try
        {
            var file = SourceFileOf(yakPath);
            return File.Exists(file) ? JsonSerializer.Deserialize<YakDownloadRecord>(File.ReadAllText(file)) : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Add(YakDownloadRecord r)
    {
        var file = SourceFileOf(r.Path);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(r, Json));
        File.Move(file + ".tmp", file, overwrite: true);
        AddToDatabase(r);
    }

    private void AddToDatabase(YakDownloadRecord r) => _db.WithConnection(c =>
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO yak_downloads (path, version, rid, url, sha256, downloaded_at)
            VALUES ($p, $v, $r, $u, $h, $at);
            """;
        cmd.Parameters.AddWithValue("$p", r.Path);
        cmd.Parameters.AddWithValue("$v", r.Version);
        cmd.Parameters.AddWithValue("$r", r.Rid);
        cmd.Parameters.AddWithValue("$u", r.Url);
        cmd.Parameters.AddWithValue("$h", r.Sha256);
        cmd.Parameters.AddWithValue("$at", r.DownloadedAt.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        _db.Changed("yak_downloads"); // копия вне базы (DurableState)
    });

    public void Remove(string path)
    {
        var file = SourceFileOf(path);
        if (File.Exists(file))
            File.Delete(file);
        RemoveFromDatabase(path);
    }

    private void RemoveFromDatabase(string path) => _db.WithConnection(c =>
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM yak_downloads WHERE path = $p;";
        cmd.Parameters.AddWithValue("$p", path);
        cmd.ExecuteNonQuery();
        _db.Changed("yak_downloads"); // копия вне базы (DurableState)
    });

    public IReadOnlyList<YakDownloadRecord> All() => _db.WithConnection(c =>
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path, version, rid, url, sha256, downloaded_at FROM yak_downloads;";
        using var r = cmd.ExecuteReader();
        var list = new List<YakDownloadRecord>();
        while (r.Read())
            list.Add(new YakDownloadRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), DateTimeOffset.Parse(r.GetString(5), CultureInfo.InvariantCulture)));
        return (IReadOnlyList<YakDownloadRecord>)list;
    });

    /// <summary>
    /// Неподписанный yak принимается, только если его скачал YakUI с files.mcneel.com по HTTPS и SHA-256 совпадает (FR-17).
    /// Основной источник — <c>source.json</c> рядом с файлом, база — запасной.
    /// </summary>
    public bool IsTrusted(string path, string sha256) =>
        (ReadSource(path) is { } source
         && string.Equals(source.Sha256, sha256, StringComparison.OrdinalIgnoreCase)
         && YakDownloader.IsOfficialUrl(source.Url))
        || All().Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)
                       && string.Equals(r.Sha256, sha256, StringComparison.OrdinalIgnoreCase)
                       && YakDownloader.IsOfficialUrl(r.Url));

    /// <summary>
    /// Удалить скачанную YakUI сборку yak (FR-13): папку <c>&lt;yak&gt;\&lt;версия&gt;</c> целиком и её запись.
    /// Только внутри папки скачанных сборок <paramref name="root"/>; встроенный и указанный вручную yak так не удаляются.
    /// </summary>
    public void DeleteDownloaded(string root, string yakPath, Logging.OperationJournal? journal = null)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var dir = Path.GetDirectoryName(Path.GetFullPath(yakPath))!;
        if (!dir.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(dir)!.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar != rootFull)
            throw new InvalidOperationException(Localization.L.T("YakDownloadRegistry.NotDownloaded", $"{yakPath} — не скачанная YakUI сборка yak."));

        Remove(yakPath);
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
        journal?.Write("yak-delete", yakPath, "ok");
    }
}
