using System.Net.Http.Headers;
using System.Text.Json;
using YakUI.Core.Versioning;

namespace YakUI.Core.Tools;

/// <summary>Выпуск YakUI на GitHub (NFR-01a).</summary>
public sealed record YakUiRelease(string Tag, string Version, string Page, DateTimeOffset? PublishedAt, bool Prerelease);

/// <summary>
/// Проверка новой версии YakUI (NFR-01a) через GitHub Releases репозитория <c>GCPDdetYakub/YakUI</c>, без авторизации.
/// Черновики не учитываются; пре-релизы учитываются, пока сама YakUI ниже 1.0. Скачивание и запуск установщика —
/// NFR-01b (1.1), здесь только поиск.
/// </summary>
public sealed class YakUiUpdateChecker : IDisposable
{
    public static readonly Uri ReleasesApi = new("https://api.github.com/repos/GCPDdetYakub/YakUI/releases");

    private readonly HttpClient _http;

    public YakUiUpdateChecker(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient(new SocketsHttpHandler()) : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(20);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("YakUI", AppInfo.Version));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    /// <summary>Самый новый выпуск новее <paramref name="currentVersion"/>; null — новее нет. Ошибки сети — исключение.</summary>
    public async Task<YakUiRelease?> FindNewerAsync(string currentVersion, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(ReleasesApi, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return Newest(doc.RootElement, currentVersion);
    }

    /// <summary>Выбор из ответа <c>/releases</c>: без черновиков; пре-релизы — только пока текущая версия ниже 1.0.</summary>
    public static YakUiRelease? Newest(JsonElement releases, string currentVersion)
    {
        if (releases.ValueKind != JsonValueKind.Array || !PackageVersion.TryParse(currentVersion, out var current))
            return null;
        var allowPrerelease = PackageVersion.TryParse("1.0.0", out var one) && current.CompareTo(one) < 0;

        YakUiRelease? best = null;
        PackageVersion? bestVersion = null;
        foreach (var r in releases.EnumerateArray())
        {
            if (Bool(r, "draft"))
                continue;
            var prerelease = Bool(r, "prerelease");
            if (prerelease && !allowPrerelease)
                continue;
            var tag = Str(r, "tag_name");
            if (tag is null || !PackageVersion.TryParse(tag.TrimStart('v', 'V'), out var v))
                continue;
            if (v.CompareTo(current) <= 0 || (bestVersion is not null && v.CompareTo(bestVersion) <= 0))
                continue;
            var page = Str(r, "html_url") ?? $"https://github.com/GCPDdetYakub/YakUI/releases/tag/{Uri.EscapeDataString(tag)}";
            DateTimeOffset? published = Str(r, "published_at") is { } p && DateTimeOffset.TryParse(p, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
            best = new YakUiRelease(tag, tag.TrimStart('v', 'V'), page, published, prerelease);
            bestVersion = v;
        }

        return best;
    }

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    public void Dispose() => _http.Dispose();
}
