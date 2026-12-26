using YakUI.Core.Logging;

namespace YakUI.Core.Downloads;

/// <summary>
/// Файлы <c>.yak</c> для установки, обновления, смены версии и «Обновить всё» (FR-37c):
/// <list type="bullet">
/// <item>есть в папке загрузок (скачан пользователем кнопкой «Скачать .yak») — берётся оттуда и никогда не удаляется;</item>
/// <item>иначе скачивается во временную папку <c>&lt;данные&gt;\cache\yak</c>: после успешной операции удаляется сразу,
/// после ошибки остаётся до следующей попытки и удаляется при следующем запуске.</item>
/// </list>
/// </summary>
public sealed class InstallFiles
{
    private readonly Downloader _downloads;
    private readonly Downloader _cache;
    private readonly IAppLog? _log;

    public InstallFiles(Downloader downloads, Downloader cache, IAppLog? log = null)
    {
        _downloads = downloads;
        _cache = cache;
        _log = log;
    }

    /// <summary>Временная папка установки.</summary>
    public string CacheDirectory => _cache.Directory;

    /// <summary>Файл из папки загрузок пользователя или свежая загрузка во временную папку.</summary>
    public async Task<DownloadRecord> GetAsync(DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (_downloads.FindExisting(request.Url) is { } user)
        {
            progress?.Report(new DownloadProgress(user.Size, user.Size));
            return user;
        }

        var cached = Path.Combine(_cache.Directory, Path.GetFileName(request.Filename));
        if (File.Exists(cached) && request.ExpectedSize is { } size && new FileInfo(cached).Length == size)
        {
            // Осталось от неудачной попытки в этом сеансе — используется повторно (FR-37c).
            progress?.Report(new DownloadProgress(size, size));
            string sha;
            using (var stream = File.OpenRead(cached))
                sha = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
            return new DownloadRecord(0, request.Url, Path.GetFileName(cached), cached, size, sha, request.Package, request.Version, request.Tag, DateTimeOffset.Now);
        }

        return await _cache.DownloadAsync(request, progress, ct).ConfigureAwait(false);
    }

    public bool IsTemporary(DownloadRecord file) => IsInside(file.Path, _cache.Directory);

    /// <summary>Операция прошла успешно: временный файл удаляется, файл из папки загрузок — никогда.</summary>
    public void Release(DownloadRecord file)
    {
        if (!IsTemporary(file))
            return;
        try
        {
            File.Delete(file.Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log?.Warning($"Временный файл {file.Path} не удалён ({e.Message}); будет удалён при следующем запуске.");
        }
    }

    /// <summary>При запуске: удалить всё во временной папке установки (остатки неудачных попыток). Возвращает число файлов.</summary>
    public int CleanCache()
    {
        if (!Directory.Exists(_cache.Directory))
            return 0;
        var n = 0;
        foreach (var file in Directory.EnumerateFiles(_cache.Directory, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.Delete(file);
                n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log?.Warning($"Временный файл {file} не удалён ({e.Message}).");
            }
        }

        return n;
    }

    /// <summary>Размер папки целиком (все файлы, рекурсивно); нет папки — 0.</summary>
    public static long FolderSize(string directory) =>
        Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
            : 0;

    /// <summary>
    /// «Очистить загрузки» в «Настройках»: файлы реестра загрузок (скачанные пользователем) и вся временная папка.
    /// Удаляются только файлы из реестра YakUI; возвращает число удалённых файлов.
    /// </summary>
    public int CleanAll(DownloadRegistry registry, OperationJournal? journal = null)
    {
        var removed = new List<string>();
        foreach (var r in registry.All())
        {
            try
            {
                if (File.Exists(r.Path))
                    File.Delete(r.Path);
                registry.Remove(r.Id);
                removed.Add(r.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log?.Warning($"Загрузка {r.Path} не удалена: {e.Message}");
            }
        }

        var cache = CleanCache();
        journal?.Write("downloads", "clean", "ok", details: new { removed, cache });
        return removed.Count + cache;
    }

    private static bool IsInside(string path, string directory)
    {
        var dir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(dir, StringComparison.OrdinalIgnoreCase);
    }
}
