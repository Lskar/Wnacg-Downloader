using System;
using System.Collections.Generic;
using System.Linq;

namespace WnacgMangaApp.Models;

public sealed class SavedChapterEntry
{
    public string Aid { get; set; } = "";
    public string Title { get; set; } = "";
    public string UploadDate { get; set; } = "";
    public string DownloadPageUrl { get; set; } = "";

    public SavedChapterEntry Clone() => new()
    {
        Aid = Aid,
        Title = Title,
        UploadDate = UploadDate,
        DownloadPageUrl = DownloadPageUrl
    };
}

public sealed class FavoriteManga
{
    public string Aid { get; set; } = "";
    public string Title { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string PageUrl { get; set; } = "";
    public string CategoryName { get; set; } = "韩漫";
    public string Author { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public bool IsCollection { get; set; }
    public bool IsKoreanManga { get; set; } = true;
    public string SeriesKey { get; set; } = "";
    public List<SavedChapterEntry> SavedChapters { get; set; } = new();
    public string UpdateText { get; set; } = "";
    public string ReadStatus { get; set; } = "reading";
    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;

    public FavoriteManga Clone() => new()
    {
        Aid = Aid,
        Title = Title,
        CoverUrl = CoverUrl,
        PageUrl = PageUrl,
        CategoryName = CategoryName,
        Author = Author,
        Tags = new List<string>(Tags),
        IsCollection = IsCollection,
        IsKoreanManga = IsKoreanManga,
        SeriesKey = SeriesKey,
        SavedChapters = SavedChapters.Select(c => c.Clone()).ToList(),
        UpdateText = UpdateText,
        ReadStatus = ReadStatus,
        AddedAtUtc = AddedAtUtc
    };
}
