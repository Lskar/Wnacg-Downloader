using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using WnacgMangaApp.Models;

namespace WnacgMangaApp.Services;

public sealed class PosterCacheService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _cacheRootDir;
    private readonly string _pagesDir;
    private readonly string _coversDir;

    public sealed record CacheStats(int PageCount, int CoverCount, long TotalBytes);

    private sealed class CachedPageFile
    {
        public string CategoryId { get; set; } = "";
        public int Page { get; set; }
        public bool HasNextPage { get; set; }
        public int TotalPages { get; set; }
        public DateTime CachedAtUtc { get; set; }
        public List<CachedMangaCard> Cards { get; set; } = new();
    }

    private sealed class CachedMangaCard
    {
        public string Aid { get; set; } = "";
        public string Title { get; set; } = "";
        public string CoverUrl { get; set; } = "";
        public string PageUrl { get; set; } = "";
        public string InfoText { get; set; } = "";
        public string CategoryName { get; set; } = "";
        public bool? IsCollection { get; set; }
        public bool? IsKoreanManga { get; set; }
    }

    public PosterCacheService(string? cacheRootDirectory = null)
    {
        _cacheRootDir = string.IsNullOrWhiteSpace(cacheRootDirectory)
            ? Path.Combine(ConfigService.ResolveDataDirectory(), "cache")
            : cacheRootDirectory;
        _pagesDir = Path.Combine(_cacheRootDir, "pages");
        _coversDir = Path.Combine(_cacheRootDir, "covers");
    }

    public string CacheRootDirectory => _cacheRootDir;

    public static string BuildCoverCacheKey(string? coverUrl)
    {
        if (string.IsNullOrWhiteSpace(coverUrl)) return "";
        var trimmed = coverUrl.Trim();
        string normalized;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            normalized = uri.PathAndQuery.Trim().ToLowerInvariant();
        }
        else
        {
            normalized = trimmed.TrimStart('/').ToLowerInvariant();
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash).ToLowerInvariant()[..32];
    }

    private string GetPageFilePath(string categoryId, int page)
    {
        var safeId = MangaMetadataParser.SanitizeFileSystemName(categoryId, "cate");
        return Path.Combine(_pagesDir, $"{safeId}-p{Math.Max(1, page)}.json");
    }

    private string GetCoverFilePath(string coverUrl)
    {
        var key = BuildCoverCacheKey(coverUrl);
        return string.IsNullOrEmpty(key) ? "" : Path.Combine(_coversDir, $"{key}.img");
    }

    public bool TryLoadPage(string categoryId, int page, string baseUrl, out List<MangaCard> cards, out bool hasNextPage, out int totalPages, out DateTime cachedAtUtc)
    {
        cards = new List<MangaCard>();
        hasNextPage = false;
        totalPages = 1;
        cachedAtUtc = default;

        try
        {
            var path = GetPageFilePath(categoryId, page);
            if (!File.Exists(path)) return false;

            var json = File.ReadAllText(path, Encoding.UTF8);
            var dto = JsonSerializer.Deserialize<CachedPageFile>(json, JsonOptions);
            if (dto?.Cards == null || dto.Cards.Count == 0) return false;

            var cleanBase = (baseUrl ?? "").TrimEnd('/');
            hasNextPage = dto.HasNextPage;
            totalPages = Math.Max(1, dto.TotalPages);
            cachedAtUtc = dto.CachedAtUtc;

            foreach (var c in dto.Cards)
            {
                if (string.IsNullOrWhiteSpace(c.Aid) || string.IsNullOrWhiteSpace(c.Title)) continue;
                var isKorean = c.IsKoreanManga ?? true;
                var infoStr = c.InfoText ?? "";
                var isCollection = MangaMetadataParser.IsCardCollection(c.Title, infoStr) ||
                                   (c.IsCollection == true && !infoStr.Contains("張圖片", StringComparison.Ordinal) && !infoStr.Contains("张图片", StringComparison.Ordinal));
                cards.Add(new MangaCard
                {
                    Aid = c.Aid,
                    Title = c.Title,
                    RawTitle = c.Title,
                    CoverUrl = WnacgHtmlParser.NormalizeImageUrl(c.CoverUrl),
                    PageUrl = string.IsNullOrWhiteSpace(cleanBase)
                        ? (c.PageUrl ?? "")
                        : $"{cleanBase}/photos-index-aid-{c.Aid}.html",
                    InfoText = c.InfoText ?? "",
                    CategoryName = string.IsNullOrWhiteSpace(c.CategoryName) ? "韩漫" : c.CategoryName,
                    IsKoreanManga = isKorean,
                    SeriesKey = isKorean ? MangaMetadataParser.ExtractSeriesKey(c.Title) : "",
                    IsCollection = isCollection,
                    IsCoverLoading = !string.IsNullOrWhiteSpace(c.CoverUrl)
                });
            }

            return cards.Count > 0;
        }
        catch
        {
            cards = new List<MangaCard>();
            return false;
        }
    }

    public void SavePage(string categoryId, int page, bool hasNextPage, int totalPages, IEnumerable<MangaCard> cards)
    {
        var list = cards?.ToList();
        if (list == null || list.Count == 0) return;

        var path = GetPageFilePath(categoryId, page);
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(_pagesDir);
            var dto = new CachedPageFile
            {
                CategoryId = categoryId,
                Page = page,
                HasNextPage = hasNextPage,
                TotalPages = Math.Max(1, totalPages),
                CachedAtUtc = DateTime.UtcNow,
                Cards = list.Select(c => new CachedMangaCard
                {
                    Aid = c.Aid,
                    Title = c.Title,
                    CoverUrl = c.CoverUrl,
                    PageUrl = c.PageUrl,
                    InfoText = c.InfoText,
                    CategoryName = c.CategoryName,
                    IsCollection = c.IsCollection,
                    IsKoreanManga = c.IsKoreanManga
                }).ToList()
            };

            var json = JsonSerializer.Serialize(dto, JsonOptions);
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    public bool TryReadCoverBytes(string? coverUrl, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        try
        {
            var path = GetCoverFilePath(coverUrl ?? "");
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            var info = new FileInfo(path);
            if (info.Length < 16) return false;
            bytes = File.ReadAllBytes(path);
            return bytes.Length >= 16;
        }
        catch
        {
            bytes = Array.Empty<byte>();
            return false;
        }
    }

    public void SaveCoverBytes(string? coverUrl, byte[] bytes)
    {
        if (bytes == null || bytes.Length < 16) return;
        var path = GetCoverFilePath(coverUrl ?? "");
        if (string.IsNullOrEmpty(path)) return;

        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(_coversDir);
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    public CacheStats GetStats()
    {
        var pageCount = 0;
        var coverCount = 0;
        long totalBytes = 0;
        try
        {
            if (Directory.Exists(_pagesDir))
            {
                foreach (var fi in new DirectoryInfo(_pagesDir).EnumerateFiles("*.json"))
                {
                    pageCount++;
                    totalBytes += fi.Length;
                }
            }
            if (Directory.Exists(_coversDir))
            {
                foreach (var fi in new DirectoryInfo(_coversDir).EnumerateFiles("*.img"))
                {
                    coverCount++;
                    totalBytes += fi.Length;
                }
            }
        }
        catch
        {
            // Ignore transient IO stats errors
        }

        return new CacheStats(pageCount, coverCount, totalBytes);
    }

    public void ClearAll()
    {
        foreach (var dir in new[] { _pagesDir, _coversDir })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir))
                {
                    try { File.Delete(f); } catch { /* ignore */ }
                }
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{Math.Max(0, bytes)} B";
        double val = bytes / 1024.0;
        if (val < 1024) return $"{val:F1} KB";
        val /= 1024.0;
        if (val < 1024) return $"{val:F1} MB";
        val /= 1024.0;
        return $"{val:F2} GB";
    }
}
