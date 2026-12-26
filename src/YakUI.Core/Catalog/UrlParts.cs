namespace YakUI.Core.Catalog;

/// <summary>Часть поля <c>url</c> (FR-30): ссылка http(s) открывается, остальное (e-mail и т. п.) — только текст.</summary>
public sealed record UrlPart(string Text, bool IsLink);

/// <summary>Поле <c>url</c> с несколькими адресами через пробел (MeshEdit: сайты и e-mail) — по одной части на адрес.</summary>
public static class UrlParts
{
    public static IReadOnlyList<UrlPart> Split(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return [];
        return url.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => new UrlPart(p, IsHttp(p)))
            .ToList();
    }

    /// <summary>Первая ссылка http(s) или null.</summary>
    public static string? FirstLink(string? url) => Split(url).FirstOrDefault(p => p.IsLink)?.Text;

    private static bool IsHttp(string s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
}
