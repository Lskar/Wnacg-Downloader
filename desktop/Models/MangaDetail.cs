using System.Collections.Generic;

namespace WnacgMangaApp.Models;

public sealed class MangaDetail
{
    public string Aid { get; set; } = "";
    public string Title { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string Author { get; set; } = "";
    public string Category { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public string Description { get; set; } = "";
    public string StatusText { get; set; } = "";
    public bool IsCollection { get; set; }
    public bool IsSearchEpisodeMode { get; set; }
    public string SearchQuery { get; set; } = "";
    public string TargetSeriesKey { get; set; } = "";
    public bool HasNextSearchPage { get; set; }
    public string ChapterPageUrlTemplate { get; set; } = "";
    public int TotalChapterPages { get; set; } = 1;
    public int LoadedChapterPages { get; set; } = 1;
    public List<MangaDownloadItem> Items { get; set; } = new();
    public List<MangaCard> RelatedMangas { get; set; } = new();
}
