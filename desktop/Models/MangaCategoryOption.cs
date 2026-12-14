using System;

namespace WnacgMangaApp.Models;

public sealed class MangaCategoryOption
{
    public string Id { get; set; } = "19";
    public string Name { get; set; } = "韩漫";
    public string UrlTemplate { get; set; } = "albums-index-page-{0}-cate-19.html";

    public string BuildPagePath(int page)
    {
        var safePage = Math.Max(1, page);
        if (!string.IsNullOrWhiteSpace(UrlTemplate) && UrlTemplate.Contains("{0}", StringComparison.Ordinal))
        {
            return string.Format(UrlTemplate, safePage);
        }
        return $"albums-index-page-{safePage}-cate-{Id}.html";
    }

    public MangaCategoryOption Clone() => new()
    {
        Id = Id,
        Name = Name,
        UrlTemplate = UrlTemplate
    };

    public static MangaCategoryOption[] DefaultKoreanCategories() => new[]
    {
        new MangaCategoryOption { Id = "19", Name = "韩漫", UrlTemplate = "albums-index-page-{0}-cate-19.html" },
        new MangaCategoryOption { Id = "20", Name = "韩漫 · 汉化", UrlTemplate = "albums-index-page-{0}-cate-20.html" },
        new MangaCategoryOption { Id = "21", Name = "韩漫 · 生肉", UrlTemplate = "albums-index-page-{0}-cate-21.html" }
    };
}
