namespace YakUI.Core.Icons;

/// <summary>
/// Ссылки на иконки, указывающие на страницу просмотра файла, а не на сам файл (FR-34c). Переписываются только три случая
/// и только HTTPS: GitHub <c>github.com/&lt;u&gt;/&lt;r&gt;/blob/…</c> → <c>raw.githubusercontent.com/&lt;u&gt;/&lt;r&gt;/…</c>,
/// GitLab <c>/-/blob/</c> → <c>/-/raw/</c>, Dropbox <c>dl=0</c> → <c>raw=1</c> (без <c>dl</c> — добавляется <c>raw=1</c>). Остальные ссылки (в том числе Git LFS) не меняются.
/// </summary>
public static class IconUrls
{
    /// <summary>Итоговая ссылка; совпадает с исходной, если правило не подошло.</summary>
    public static string Rewrite(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return url;

        var host = uri.Host.ToLowerInvariant();
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (host is "github.com" or "www.github.com" && segments.Length > 4 && segments[2] == "blob")
            return $"https://raw.githubusercontent.com/{segments[0]}/{segments[1]}/{string.Join('/', segments.Skip(3))}";

        if (host == "gitlab.com" && uri.AbsolutePath.Contains("/-/blob/", StringComparison.Ordinal))
            return new UriBuilder(uri) { Path = uri.AbsolutePath.Replace("/-/blob/", "/-/raw/", StringComparison.Ordinal), Port = -1 }.Uri.AbsoluteUri;

        if (host is "www.dropbox.com" or "dropbox.com")
        {
            var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
            var i = parts.IndexOf("dl=0");
            if (i >= 0)
                parts[i] = "raw=1";
            else if (!parts.Any(p => p.StartsWith("dl=", StringComparison.Ordinal) || p.StartsWith("raw=", StringComparison.Ordinal)))
                parts.Add("raw=1"); // ссылка без dl — тоже на файл
            else
                return url;
            return new UriBuilder(uri) { Query = string.Join('&', parts), Port = -1 }.Uri.AbsoluteUri;
        }

        return url;
    }
}
