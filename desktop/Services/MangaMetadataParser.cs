using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using WnacgMangaApp.Models;

namespace WnacgMangaApp.Services;

public static class MangaMetadataParser
{
    private const uint LCMAP_SIMPLIFIED_CHINESE = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int LCMapStringEx(
        string lpLocaleName,
        uint dwMapFlags,
        string lpSrcStr,
        int cchSrc,
        [Out] char[]? lpDestStr,
        int cchDest,
        IntPtr lpVersionInformation,
        IntPtr lpReserved,
        IntPtr sortHandle);

    private static readonly Regex ExplicitCollectionWordRegex = new(
        @"(合集|合輯|全集|总集|總集|打包|全套|全\s*\d+\s*[话話回章卷])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CollectionCateClassRegex = new(
        @"\bcate-38\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex InfoCollectionRegex = new(
        @"(?:^\s*\d+\s*[话話章回]\s*[，,]|(?:更新於|更新于).*[话話])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex InfoSingleImagesRegex = new(
        @"(?:張圖片|张图片|張照片|张照片|創建於|创建于)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ChapterNumRegex = new(
        @"(?:第\s*(\d+(?:\.\d+)?)\s*[话話回章卷]|(?:Ch|EP|Episode|Vol)\.?\s*0*(\d+(?:\.\d+)?)|[\[\(【\s\-_](\d{1,4}(?:\.\d+)?)\s*(?:话|話|回|章|卷)|[\[\(【\s\-_](\d{1,4}(?:\.\d+)?)\s*(?:话|話|回|完|end|最终话|最終話)?[\]\)】\s]*$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ExplicitEpRegex = new(
        @"(?:第\s*(\d+(?:\.\d+)?)\s*[话話回章卷]|(?:Ch|EP|Episode)\.?\s*0*(\d+(?:\.\d+)?))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TrailingRangeRegex = new(
        @"(?<!\d)(\d+)\s*(?:[-~～]|\+)\s*(\d+)(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex BracketTagRegex = new(
        @"[\[【\(（][^\]】\)）]{1,40}[\]】\)）]",
        RegexOptions.Compiled);

    private static readonly Regex SquareBracketTagRegex = new(
        @"[\[【][^\]】]{1,40}[\]】]",
        RegexOptions.Compiled);

    private static readonly Regex ParenEditionTagRegex = new(
        @"[\(（]\s*(?:完結|完结|完|無修|无修|無修正|无修正|全彩|漢化|汉化|完整版|更新中|連載中|连载中|高清|去碼|去码|修正|單行本|单行本)[^\)）]{0,20}[\)）]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TrailingBracketEditionRegex = new(
        @"[\[【\(（]\s*(?:完結|完结|完|end|最終話|最终话|漢化|汉化|無修|无修|無修正|无修正)[^\]】\)）]{0,15}[\]】\)）]\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SeriesTrailingChapterRegex = new(
        @"[\s\-_]*?(?:第?\s*\d+(?:\.\d+)?(?:\s*(?:[-~～至到]|\+)\s*\d+(?:\.\d+)?)?\s*[话話回章卷]|(?:Ch|EP|Episode|Vol)\.?\s*\d+(?:\.\d+)?(?:\s*(?:[-~～]|\+)\s*\d+(?:\.\d+)?)?|\b\d+\s*(?:[-~～]|\+)\s*\d+\b)\s*(?:完|end|完結|完结)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SeriesTrailingEditionRegex = new(
        @"[\s\-_]*?(?:更新中|連載中|连载中|完結|完结|合集|合輯|全集|总集|總集|無修|无修|無修正|无修正|全彩|漢化|汉化|完整版|完)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DateRegex = new(@"\d{4}-\d{2}-\d{2}", RegexOptions.Compiled);

    private static readonly string[] ExtraChapterMarkers =
    {
        "番外", "特别篇", "外传", "后记", "序章", "序幕", "试阅", "特典", "附录", "加笔", "前传", "前篇", "后篇", "上篇", "下篇", "最终话", "大结局", "sp", "extra", "special"
    };

    /// <summary>
    /// Normalizes Traditional Chinese characters to Simplified Chinese via Windows LCMapStringEx
    /// so mixed uploads of the same series match reliably.
    /// </summary>
    public static string ToSimplifiedChinese(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? "";
        try
        {
            var len = LCMapStringEx("zh-CN", LCMAP_SIMPLIFIED_CHINESE, input, input.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (len <= 0) return input;
            var buffer = new char[len];
            var written = LCMapStringEx("zh-CN", LCMAP_SIMPLIFIED_CHINESE, input, input.Length, buffer, buffer.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (written <= 0) return input;
            return new string(buffer, 0, written);
        }
        catch
        {
            return input;
        }
    }

    public static string ClassifyItemType(string? title, bool isSingleGalleryCollectionHint = false)
    {
        if (isSingleGalleryCollectionHint) return "合集";
        if (string.IsNullOrWhiteSpace(title)) return "单话";
        if (ExplicitCollectionWordRegex.IsMatch(title)) return "合集";
        return "单话";
    }

    /// <summary>
    /// Determines whether a list card on WNACG is a real series collection (合集)
    /// based strictly on the site's native badge/class/infoText (never guessing from episode ranges).
    /// </summary>
    public static bool IsCardCollection(string? title, string? infoText, string? picBoxHtml = null)
    {
        if (!string.IsNullOrWhiteSpace(picBoxHtml) &&
            (picBoxHtml.Contains("合集", StringComparison.Ordinal) ||
             CollectionCateClassRegex.IsMatch(picBoxHtml)))
        {
            return true;
        }

        var info = (infoText ?? "").Trim();
        if (!string.IsNullOrEmpty(info))
        {
            if (InfoSingleImagesRegex.IsMatch(info)) return false;
            if (InfoCollectionRegex.IsMatch(info)) return true;
        }

        return false;
    }

    /// <summary>
    /// Produces a clean, human-readable manga name by stripping trailing chapter numbers
    /// (e.g. "戀愛版本更新中 35-36話" -> "戀愛版本更新中").
    /// </summary>
    public static string ExtractSeriesDisplayTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var work = title.Trim();
        for (var i = 0; i < 4; i++)
        {
            var prev = work;
            work = TrailingBracketEditionRegex.Replace(work, " ").Trim();
            work = SeriesTrailingChapterRegex.Replace(work, " ").Trim();
            if (string.Equals(work, prev, StringComparison.Ordinal)) break;
        }
        work = Regex.Replace(work, @"\s+", " ").Trim(' ', '-', '_', '·');
        return string.IsNullOrWhiteSpace(work) ? title.Trim() : work;
    }

    /// <summary>
    /// Builds a clean search term from a manga card title, stripping [...] / 【...】 tags,
    /// edition parenthetical tags, and trailing chapter numbers while preserving subtitles like (耳語).
    /// </summary>
    public static string ExtractSearchQueryTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var work = SquareBracketTagRegex.Replace(title.Trim(), " ");
        work = ParenEditionTagRegex.Replace(work, " ");
        for (var i = 0; i < 3; i++)
        {
            var prev = work;
            work = SeriesTrailingChapterRegex.Replace(work, " ").Trim();
            work = SquareBracketTagRegex.Replace(work, " ").Trim();
            work = ParenEditionTagRegex.Replace(work, " ").Trim();
            if (string.Equals(work, prev, StringComparison.Ordinal)) break;
        }
        work = Regex.Replace(work, @"\s+", " ").Trim(' ', '-', '_', '·');
        return string.IsNullOrWhiteSpace(work) ? ExtractSeriesDisplayTitle(title) : work;
    }

    public static string ExtractSeriesKey(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var simplified = ToSimplifiedChinese(title.Trim())
            .Replace("第一季", "第1季", StringComparison.Ordinal)
            .Replace("第二季", "第2季", StringComparison.Ordinal)
            .Replace("第三季", "第3季", StringComparison.Ordinal)
            .Replace("第四季", "第4季", StringComparison.Ordinal)
            .Replace("第五季", "第5季", StringComparison.Ordinal);
        var work = BracketTagRegex.Replace(simplified, " ");

        for (var i = 0; i < 4; i++)
        {
            var prev = work;
            work = SeriesTrailingChapterRegex.Replace(work, " ").Trim();
            work = SeriesTrailingEditionRegex.Replace(work, " ").Trim();
            if (string.Equals(work, prev, StringComparison.Ordinal)) break;
        }

        work = Regex.Replace(work, @"[\s:：\-－_·/／!！?？~～,，.。'’""“”、]+", "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(work))
        {
            work = Regex.Replace(simplified, @"[\s:：\-－_·/／!！?？~～,，.。'’""“”、]+", "").ToLowerInvariant();
        }
        return work;
    }

    public static bool IsSameKoreanSeries(string? candidateTitle, string? targetSeriesKey)
    {
        if (string.IsNullOrWhiteSpace(candidateTitle) || string.IsNullOrWhiteSpace(targetSeriesKey))
        {
            return false;
        }

        var candKey = ExtractSeriesKey(candidateTitle);
        if (string.IsNullOrEmpty(candKey)) return false;
        if (string.Equals(candKey, targetSeriesKey, StringComparison.Ordinal)) return true;

        if (candKey.StartsWith(targetSeriesKey, StringComparison.Ordinal))
        {
            var remainder = candKey[targetSeriesKey.Length..];
            var strippedEditionPrefix = true;
            while (strippedEditionPrefix && remainder.Length > 0)
            {
                strippedEditionPrefix = false;
                foreach (var ed in new[] { "更新中", "连载中", "完结", "无修正", "无修", "全彩", "汉化", "完整版" })
                {
                    if (remainder.StartsWith(ed, StringComparison.Ordinal))
                    {
                        remainder = remainder[ed.Length..];
                        strippedEditionPrefix = true;
                        break;
                    }
                }
            }

            foreach (var marker in ExtraChapterMarkers)
            {
                if (remainder.StartsWith(marker, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static string ExtractUploadDate(string? infoText)
    {
        if (string.IsNullOrWhiteSpace(infoText)) return "";
        var m = DateRegex.Match(infoText);
        return m.Success ? m.Value : infoText.Trim();
    }

    public static List<MangaDownloadItem> FilterMatchingKoreanSingleEpisodes(
        IEnumerable<MangaCard> searchCards,
        string targetSeriesKey,
        string seriesDisplayTitle,
        string parentAid,
        string baseUrl)
    {
        var result = new List<MangaDownloadItem>();
        if (searchCards == null || string.IsNullOrWhiteSpace(targetSeriesKey)) return result;

        var cleanBase = (baseUrl ?? "").TrimEnd('/');
        var seenAids = new HashSet<string>(StringComparer.Ordinal);
        var order = 0;

        foreach (var c in searchCards)
        {
            if (c == null || c.IsCollection || !c.IsKoreanManga) continue;
            var rawTitle = string.IsNullOrWhiteSpace(c.RawTitle) ? c.Title : c.RawTitle;
            if (!IsSameKoreanSeries(rawTitle, targetSeriesKey)) continue;
            if (string.IsNullOrWhiteSpace(c.Aid) || !seenAids.Add(c.Aid)) continue;

            result.Add(new MangaDownloadItem
            {
                Aid = c.Aid,
                ParentAid = parentAid,
                MangaTitle = seriesDisplayTitle,
                Title = rawTitle,
                ItemType = ClassifyItemType(rawTitle),
                ChapterNumber = ExtractChapterNumber(rawTitle),
                UploadDate = ExtractUploadDate(c.InfoText),
                DownloadPageUrl = $"{cleanBase}/download-index-aid-{c.Aid}.html",
                DetailPageUrl = $"{cleanBase}/photos-index-aid-{c.Aid}.html",
                OriginalOrder = order++
            });
        }

        return result;
    }

    /// <summary>
    /// Search-only deduplication scoped strictly to Korean manhwa (IsKoreanManga == true):
    /// - Non-Korean manga cards are never grouped or modified.
    /// - Korean single episodes of the same series merge into 1 card (with clean series title &amp; MergedSiblings).
    /// - Real Korean collections remain separate (at most 1 collection + 1 merged single card per series).
    /// </summary>
    public static List<MangaCard> DeduplicateSearchKoreanCards(IEnumerable<MangaCard> rawCards)
    {
        var result = new List<MangaCard>();
        var buckets = new Dictionary<string, MangaCard>(StringComparer.Ordinal);

        foreach (var card in rawCards)
        {
            if (card == null) continue;

            if (!card.IsKoreanManga)
            {
                card.MergedSiblings = new List<MangaCard> { card };
                card.MergedCount = 1;
                result.Add(card);
                continue;
            }

            var seriesKey = !string.IsNullOrWhiteSpace(card.SeriesKey)
                ? card.SeriesKey
                : ExtractSeriesKey(card.Title);
            if (string.IsNullOrEmpty(seriesKey)) seriesKey = card.Aid;
            card.SeriesKey = seriesKey;

            var bucketKey = $"{seriesKey}|{(card.IsCollection ? "C" : "S")}";
            if (!buckets.TryGetValue(bucketKey, out var representative))
            {
                if (string.IsNullOrWhiteSpace(card.RawTitle)) card.RawTitle = card.Title;
                card.MergedSiblings = new List<MangaCard> { card };
                card.MergedCount = 1;
                buckets[bucketKey] = card;
                result.Add(card);
            }
            else
            {
                if (!representative.MergedSiblings.Any(s => string.Equals(s.Aid, card.Aid, StringComparison.Ordinal)))
                {
                    representative.MergedSiblings.Add(card);
                    representative.MergedCount = representative.MergedSiblings.Count;
                    if (!representative.IsCollection && representative.MergedSiblings.Count > 1)
                    {
                        var latestTitle = string.IsNullOrWhiteSpace(representative.RawTitle)
                            ? representative.Title
                            : representative.RawTitle;
                        representative.Title = ExtractSeriesDisplayTitle(latestTitle);
                        representative.InfoText = $"已整合 {representative.MergedCount} 个单集 · 最新: {latestTitle}";
                    }
                }
            }
        }

        return result;
    }

    public static double? ExtractChapterNumber(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;

        var explicitMatch = ExplicitEpRegex.Match(title);
        if (explicitMatch.Success)
        {
            for (var i = 1; i < explicitMatch.Groups.Count; i++)
            {
                if (explicitMatch.Groups[i].Success &&
                    double.TryParse(explicitMatch.Groups[i].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                {
                    return val;
                }
            }
        }

        var rangeMatch = TrailingRangeRegex.Match(title);
        if (rangeMatch.Success &&
            double.TryParse(rangeMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var startVal))
        {
            return startVal;
        }

        var match = ChapterNumRegex.Match(title.Trim());
        if (match.Success)
        {
            for (var i = 1; i < match.Groups.Count; i++)
            {
                if (match.Groups[i].Success &&
                    double.TryParse(match.Groups[i].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                {
                    return val;
                }
            }
        }

        return null;
    }

    public static string SanitizeFileSystemName(string? raw, string fallback = "Manga")
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(cleaned)) return fallback;
        if (cleaned.Length > 80) cleaned = cleaned[..80].TrimEnd('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }
}
