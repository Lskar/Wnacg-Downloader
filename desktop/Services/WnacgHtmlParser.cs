using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using WnacgMangaApp.Models;

namespace WnacgMangaApp.Services;

public sealed record WnacgListPageResult(
    List<MangaCard> Cards,
    bool HasNextPage,
    int CurrentPage,
    int TotalPages);

public sealed record WnacgChallengeInfo(
    bool IsBlocked,
    string Kind, // "none" | "login" | "captcha" | "ratelimit" | "forbidden" | "cloudflare"
    string Message);

public static class WnacgHtmlParser
{
    private static readonly Regex TagStripRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex AidRegex = new(@"(?:photos-(?:index|slide|list|gallery)(?:-page-\d+)?-aid-|download-index-aid-)(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CateIdRegex = new(@"-cate-(\d+)\.html", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex KoreanCateClassRegex = new(@"\bcate[-_](?:19|20|21|38)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex GalleryItemRegex = new(@"<li\b([^>]*class=[""'][^""']*gallary_item[^""']*[""'][^>]*)>([\s\S]*?)</li>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AnchorTagRegex = new(@"<a\b([^>]*)>([\s\S]*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ImgTagRegex = new(@"<img\b([^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AttrRegex = new(@"([a-zA-Z0-9_\-:]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.Compiled);
    private static readonly Regex PageNumLinkRegex = new(@"(?:[-&?]p(?:age)?=|-page-)(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SearchPageLinkRegex = new(@"(?:[?&](?:p|page)=|albums-index-page-)(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlOpenTagRegex = new(@"<html\b([^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ChapterPageNumRegex = new(@"photos-index-aid-(\d+)-page-(\d+)\.html", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ChapterPageAltNumRegex = new(@"photos-index-page-(\d+)-aid-(\d+)\.html", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DateRegex = new(@"\d{4}-\d{2}-\d{2}", RegexOptions.Compiled);
    private static readonly Regex AlbumTabsRegex = new(@"<ul[^>]*id=""album_tabs""[^>]*>([\s\S]*?)</ul>\s*(?:</div>|</nav>)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TopLiRegex = new(@"<li\b[^>]*>([\s\S]*?)</li>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InfoColRegex = new(@"<div[^>]*class=""[^""]*info_col[^""]*""[^>]*>([\s\S]*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TitleLinkRegex = new(@"<div[^>]*class=""[^""]*title[^""]*""[^>]*>\s*<a\b([^>]*)>([\s\S]*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex H2Regex = new(@"<h2[^>]*>([\s\S]*?)</h2>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UwThumbRegex = new(@"<div[^>]*class=""[^""]*uwthumb[^""]*""[^>]*>[\s\S]*?<img\b([^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UwUinfoPRegex = new(@"<div[^>]*class=""[^""]*uwuinfo[^""]*""[^>]*>[\s\S]*?<p[^>]*>([\s\S]*?)</p>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UwConnBlockRegex = new(@"<div[^>]*class=""[^""]*uwconn[^""]*""[^>]*>([\s\S]*?)</div>\s*<div", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LabelRegex = new(@"<label[^>]*>([\s\S]*?)</label>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DescPRegex = new(@"<p[^>]*>([\s\S]*?)</p>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AddTagsBlockRegex = new(@"<div[^>]*class=""[^""]*addtags[^""]*""[^>]*>([\s\S]*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ChapterAnchorRegex = new(@"<a\b([^>]*data-chid=""(\d+)""[^>]*)>([\s\S]*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PaginatorBlockRegex = new(@"<div[^>]*class=[""'][^""']*(?:paginator|pagination|pages|fanye|bot_toolbar)[^""']*[""'][^>]*>([\s\S]*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RelatedAnchorRegex = new(@"<a\b([^>]*class=""[^""]*ar_item[^""]*""[^>]*)>([\s\S]*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ThisPageOnlyRegex = new(@"<(?:span|a|li|strong)\b[^>]*class=[""'][^""']*(?:thispage|current|active)[^""']*[""'][^>]*>\s*(\d+)\s*</(?:span|a|li|strong)>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NextPageTextRegex = new(@"^(?:後頁|后页|下頁|下一页|next|>|»)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LoggedUserRegex = new(@"(?:歡迎|欢迎|帳號|账号)[：:\s]*([A-Za-z0-9_\-\u4e00-\u9fa5]{2,32})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string NormalizeImageUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return "";
        var trimmed = rawUrl.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        return "https://" + trimmed.TrimStart('/');
    }

    public static string ExtractAidFromUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return "";
        var match = AidRegex.Match(rawUrl);
        if (match.Success) return match.Groups[1].Value;
        var digits = Regex.Match(rawUrl.Trim(), @"^\d+$");
        return digits.Success ? digits.Value : "";
    }

    public static string CleanText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var decoded = WebUtility.HtmlDecode(TagStripRegex.Replace(html, " "));
        return WhitespaceRegex.Replace(decoded, " ").Trim();
    }

    private static Dictionary<string, string> ParseAttributes(string attrsRaw)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in AttrRegex.Matches(attrsRaw ?? ""))
        {
            var name = m.Groups[1].Value;
            var val = m.Groups[2].Success ? m.Groups[2].Value
                : m.Groups[3].Success ? m.Groups[3].Value
                : m.Groups[4].Value;
            dict[name] = WebUtility.HtmlDecode(val);
        }
        return dict;
    }

    public static List<MangaCategoryOption> ParseKoreanCategories(string? html)
    {
        var result = new List<MangaCategoryOption>();
        if (string.IsNullOrWhiteSpace(html)) return result;

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var tabRegion = AlbumTabsRegex.Match(html).Success ? AlbumTabsRegex.Match(html).Value : html;

        // Parse navigation links looking for 韩漫 / 韓漫 categories
        foreach (Match li in TopLiRegex.Matches(tabRegion))
        {
            var liHtml = li.Value;
            var isKoreanGroup = liHtml.Contains("韓漫", StringComparison.Ordinal) ||
                                liHtml.Contains("韩漫", StringComparison.Ordinal);

            var firstAnchor = AnchorTagRegex.Match(liHtml);
            var parentName = firstAnchor.Success ? CleanText(firstAnchor.Groups[2].Value) : "";

            foreach (Match a in AnchorTagRegex.Matches(liHtml))
            {
                var attrs = ParseAttributes(a.Groups[1].Value);
                if (!attrs.TryGetValue("href", out var href)) continue;
                var cateMatch = CateIdRegex.Match(href);
                if (!cateMatch.Success) continue;

                var cateId = cateMatch.Groups[1].Value;
                var label = CleanText(a.Groups[2].Value);
                if (!isKoreanGroup &&
                    !label.Contains("韓漫", StringComparison.Ordinal) &&
                    !label.Contains("韩漫", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!seenIds.Add(cateId)) continue;

                var displayName = label;
                if (!string.IsNullOrEmpty(parentName) &&
                    !string.Equals(parentName, label, StringComparison.Ordinal) &&
                    !label.Contains("韓漫", StringComparison.Ordinal) &&
                    !label.Contains("韩漫", StringComparison.Ordinal))
                {
                    displayName = $"{parentName} · {label}";
                }

                result.Add(new MangaCategoryOption
                {
                    Id = cateId,
                    Name = NormalizeCategoryLabel(displayName),
                    UrlTemplate = $"albums-index-page-{{0}}-cate-{cateId}.html"
                });
            }
        }

        if (result.Count == 0)
        {
            // Fallback scan across all anchors mentioning 韓漫/韩漫
            foreach (Match a in AnchorTagRegex.Matches(html))
            {
                var attrs = ParseAttributes(a.Groups[1].Value);
                if (!attrs.TryGetValue("href", out var href)) continue;
                var label = CleanText(a.Groups[2].Value);
                if (!label.Contains("韓漫", StringComparison.Ordinal) &&
                    !label.Contains("韩漫", StringComparison.Ordinal))
                {
                    continue;
                }
                var cateMatch = CateIdRegex.Match(href);
                if (!cateMatch.Success) continue;
                var cateId = cateMatch.Groups[1].Value;
                if (!seenIds.Add(cateId)) continue;
                result.Add(new MangaCategoryOption
                {
                    Id = cateId,
                    Name = NormalizeCategoryLabel(label),
                    UrlTemplate = $"albums-index-page-{{0}}-cate-{cateId}.html"
                });
            }
        }

        return result;
    }

    private static string NormalizeCategoryLabel(string label) =>
        label.Replace("韓漫", "韩漫", StringComparison.Ordinal)
             .Replace("漢化", "汉化", StringComparison.Ordinal);

    public static WnacgListPageResult ParseMangaListPage(
        string? html,
        string baseUrl,
        string categoryName = "韩漫",
        bool assumeKoreanCategory = false)
    {
        var cards = new List<MangaCard>();
        if (string.IsNullOrWhiteSpace(html)) return new WnacgListPageResult(cards, false, 1, 1);

        var cleanBase = (baseUrl ?? "").TrimEnd('/');
        var seenAids = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match itemMatch in GalleryItemRegex.Matches(html))
        {
            var liAttrs = ParseAttributes(itemMatch.Groups[1].Value);
            var wnBadge = liAttrs.TryGetValue("data-wn-badge", out var wb) ? wb : "";
            var itemHtml = itemMatch.Groups[2].Value;
            var infoIdx = itemHtml.IndexOf("class=\"info\"", StringComparison.OrdinalIgnoreCase);
            if (infoIdx < 0) infoIdx = itemHtml.IndexOf("class='info'", StringComparison.OrdinalIgnoreCase);
            var picBoxHtml = infoIdx > 0 ? itemHtml[..infoIdx] : itemHtml;
            var badgeContext = string.IsNullOrWhiteSpace(wnBadge) ? picBoxHtml : $"{wnBadge}\n{picBoxHtml}";
            string aid = "";
            string title = "";
            string href = "";

            var titleMatch = TitleLinkRegex.Match(itemHtml);
            if (titleMatch.Success)
            {
                var attrs = ParseAttributes(titleMatch.Groups[1].Value);
                href = attrs.TryGetValue("href", out var hVal) ? hVal : "";
                aid = ExtractAidFromUrl(href);
                title = CleanText(titleMatch.Groups[2].Value);
                if (string.IsNullOrWhiteSpace(title) && attrs.TryGetValue("title", out var t))
                {
                    title = t.Trim();
                }
            }

            if (string.IsNullOrEmpty(aid))
            {
                foreach (Match a in AnchorTagRegex.Matches(itemHtml))
                {
                    var attrs = ParseAttributes(a.Groups[1].Value);
                    if (!attrs.TryGetValue("href", out var aHref)) continue;
                    var candidateAid = ExtractAidFromUrl(aHref);
                    if (string.IsNullOrEmpty(candidateAid)) continue;
                    aid = candidateAid;
                    href = aHref;
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        title = attrs.TryGetValue("title", out var t) && !string.IsNullOrWhiteSpace(t)
                            ? t.Trim()
                            : CleanText(a.Groups[2].Value);
                    }
                    break;
                }
            }

            if (string.IsNullOrEmpty(aid) || !seenAids.Add(aid)) continue;

            var coverUrl = "";
            var imgMatch = ImgTagRegex.Match(itemHtml);
            if (imgMatch.Success)
            {
                var imgAttrs = ParseAttributes(imgMatch.Groups[1].Value);
                if (imgAttrs.TryGetValue("src", out var src) && !string.IsNullOrWhiteSpace(src))
                {
                    coverUrl = NormalizeImageUrl(src);
                }
                else if (imgAttrs.TryGetValue("data-original", out var dSrc) && !string.IsNullOrWhiteSpace(dSrc))
                {
                    coverUrl = NormalizeImageUrl(dSrc);
                }
            }

            var infoMatch = InfoColRegex.Match(itemHtml);
            var infoText = infoMatch.Success ? CleanText(infoMatch.Groups[1].Value) : "";

            var pageUrl = string.IsNullOrWhiteSpace(href)
                ? $"{cleanBase}/photos-index-aid-{aid}.html"
                : (href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? href
                    : $"{cleanBase}/{href.TrimStart('/')}");

            var finalTitle = string.IsNullOrWhiteSpace(title) ? $"漫画 #{aid}" : title;
            var isKorean = assumeKoreanCategory ||
                           badgeContext.Contains("韓漫", StringComparison.Ordinal) ||
                           badgeContext.Contains("韩漫", StringComparison.Ordinal) ||
                           KoreanCateClassRegex.IsMatch(badgeContext);
            var isCollection = MangaMetadataParser.IsCardCollection(finalTitle, infoText, badgeContext);
            cards.Add(new MangaCard
            {
                Aid = aid,
                Title = finalTitle,
                RawTitle = finalTitle,
                CoverUrl = coverUrl,
                PageUrl = pageUrl,
                InfoText = infoText,
                CategoryName = categoryName,
                IsKoreanManga = isKorean,
                SeriesKey = isKorean ? MangaMetadataParser.ExtractSeriesKey(finalTitle) : "",
                IsCollection = isCollection,
                IsCoverLoading = !string.IsNullOrWhiteSpace(coverUrl)
            });
        }

        var currentPage = 1;
        var hasNextPage = false;
        var totalPages = 1;

        var domTotalPages = 1;
        var domHasNext = false;
        var htmlTagMatch = HtmlOpenTagRegex.Match(html);
        if (htmlTagMatch.Success)
        {
            var htmlAttrs = ParseAttributes(htmlTagMatch.Groups[1].Value);
            if (htmlAttrs.TryGetValue("data-wn-cur-page", out var dCur) && int.TryParse(dCur, out var dc) && dc >= 1)
            {
                currentPage = dc;
            }
            if (htmlAttrs.TryGetValue("data-wn-total-pages", out var dTot) && int.TryParse(dTot, out var dt) && dt >= 1)
            {
                domTotalPages = dt;
            }
            if (htmlAttrs.TryGetValue("data-wn-has-next", out var dNext) && dNext == "1")
            {
                domHasNext = true;
            }
        }

        var paginatorMatch = PaginatorBlockRegex.Match(html);
        var paginatorRegion = paginatorMatch.Success ? paginatorMatch.Value : html;
        var curMatch = ThisPageOnlyRegex.Match(paginatorRegion);
        if (curMatch.Success && int.TryParse(curMatch.Groups[1].Value, out var parsedCur))
        {
            currentPage = Math.Max(currentPage, parsedCur);
        }

        // Unconditionally scan all <a> tags across the page so search paginators with non-standard wrappers or nested </div> are never missed
        var maxLinkPage = 1;
        var hasExplicitNext = false;
        foreach (Match a in AnchorTagRegex.Matches(html))
        {
            var attrs = ParseAttributes(a.Groups[1].Value);
            if (!attrs.TryGetValue("href", out var aHref) ||
                string.IsNullOrWhiteSpace(aHref) ||
                aHref.StartsWith("#", StringComparison.Ordinal) ||
                aHref.StartsWith("javascript", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (Match pm in SearchPageLinkRegex.Matches(aHref))
            {
                if (int.TryParse(pm.Groups[1].Value, out var p) && p > maxLinkPage)
                {
                    maxLinkPage = p;
                }
            }

            var linkText = CleanText(a.Groups[2].Value);
            if (NextPageTextRegex.IsMatch(linkText) && SearchPageLinkRegex.IsMatch(aHref))
            {
                hasExplicitNext = true;
            }
        }

        if (paginatorMatch.Success)
        {
            foreach (Match pm in PageNumLinkRegex.Matches(paginatorMatch.Value))
            {
                if (int.TryParse(pm.Groups[1].Value, out var p) && p > maxLinkPage)
                {
                    maxLinkPage = p;
                }
            }
        }

        totalPages = Math.Max(currentPage, Math.Max(domTotalPages, maxLinkPage));
        hasNextPage = domHasNext || hasExplicitNext || totalPages > currentPage;

        return new WnacgListPageResult(cards, hasNextPage, Math.Max(1, currentPage), Math.Max(1, totalPages));
    }

    public static MangaDetail ParseMangaDetail(string? html, string aid, string baseUrl)
    {
        var cleanBase = (baseUrl ?? "").TrimEnd('/');
        var detail = new MangaDetail
        {
            Aid = aid,
            TotalChapterPages = 1,
            LoadedChapterPages = 1
        };

        if (string.IsNullOrWhiteSpace(html)) return detail;

        var h2 = H2Regex.Match(html);
        if (h2.Success) detail.Title = CleanText(h2.Groups[1].Value);

        var thumb = UwThumbRegex.Match(html);
        if (thumb.Success)
        {
            var imgAttrs = ParseAttributes(thumb.Groups[1].Value);
            if (imgAttrs.TryGetValue("src", out var src)) detail.CoverUrl = NormalizeImageUrl(src);
        }

        var uinfo = UwUinfoPRegex.Match(html);
        if (uinfo.Success) detail.Author = CleanText(uinfo.Groups[1].Value);

        var uwconnMatch = UwConnBlockRegex.Match(html);
        var uwconnHtml = uwconnMatch.Success ? uwconnMatch.Groups[1].Value : html;
        var hasChapterLabel = false;
        foreach (Match lm in LabelRegex.Matches(uwconnHtml))
        {
            var txt = CleanText(lm.Groups[1].Value);
            if (txt.StartsWith("分類：", StringComparison.Ordinal) || txt.StartsWith("分类：", StringComparison.Ordinal))
            {
                detail.Category = txt.Substring(3).Trim();
            }
            else if (txt.StartsWith("章節：", StringComparison.Ordinal) || txt.StartsWith("章节：", StringComparison.Ordinal))
            {
                hasChapterLabel = true;
            }
            else if (txt.StartsWith("狀態：", StringComparison.Ordinal) || txt.StartsWith("状态：", StringComparison.Ordinal))
            {
                detail.StatusText = txt.Substring(3).Trim();
            }
            else if (txt.StartsWith("頁數：", StringComparison.Ordinal) || txt.StartsWith("页数：", StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(detail.StatusText)) detail.StatusText = txt;
            }
        }

        foreach (Match pm in DescPRegex.Matches(uwconnHtml))
        {
            var txt = CleanText(pm.Groups[1].Value);
            if (txt.StartsWith("簡介：", StringComparison.Ordinal) || txt.StartsWith("简介：", StringComparison.Ordinal))
            {
                detail.Description = txt.Substring(3).Trim();
                break;
            }
        }

        var addTagsMatch = AddTagsBlockRegex.Match(html);
        if (addTagsMatch.Success)
        {
            foreach (Match a in AnchorTagRegex.Matches(addTagsMatch.Groups[1].Value))
            {
                var tag = CleanText(a.Groups[2].Value);
                if (!string.IsNullOrWhiteSpace(tag) && !detail.Tags.Contains(tag))
                {
                    detail.Tags.Add(tag);
                }
            }
        }

        var items = ParseChapterItemsFromHtml(html, aid, detail.Title, cleanBase);
        if (items.Count > 0)
        {
            detail.IsCollection = true;
            detail.Items = items;
        }
        else
        {
            detail.IsCollection = hasChapterLabel;
            var fallbackDate = "";
            var infoMatch = InfoColRegex.Match(html);
            if (infoMatch.Success)
            {
                var dm = DateRegex.Match(CleanText(infoMatch.Groups[1].Value));
                if (dm.Success) fallbackDate = dm.Value;
            }
            detail.Items.Add(new MangaDownloadItem
            {
                Aid = aid,
                ParentAid = aid,
                MangaTitle = detail.Title,
                Title = string.IsNullOrWhiteSpace(detail.Title) ? $"漫画 #{aid}" : detail.Title,
                ItemType = MangaMetadataParser.ClassifyItemType(detail.Title, isSingleGalleryCollectionHint: hasChapterLabel),
                ChapterNumber = MangaMetadataParser.ExtractChapterNumber(detail.Title),
                UploadDate = fallbackDate,
                DownloadPageUrl = $"{cleanBase}/download-index-aid-{aid}.html",
                DetailPageUrl = $"{cleanBase}/photos-index-aid-{aid}.html",
                OriginalOrder = 0
            });
        }

        if (detail.IsCollection)
        {
            var domTotalPages = 1;
            var htmlTagMatch = HtmlOpenTagRegex.Match(html);
            if (htmlTagMatch.Success)
            {
                var htmlAttrs = ParseAttributes(htmlTagMatch.Groups[1].Value);
                if (htmlAttrs.TryGetValue("data-wn-total-pages", out var dTot) && int.TryParse(dTot, out var dt) && dt >= 1)
                {
                    domTotalPages = dt;
                }
            }

            var maxChapterPage = 1;
            foreach (Match a in AnchorTagRegex.Matches(html))
            {
                var attrs = ParseAttributes(a.Groups[1].Value);
                if (!attrs.TryGetValue("href", out var aHref) ||
                    string.IsNullOrWhiteSpace(aHref) ||
                    aHref.StartsWith("#", StringComparison.Ordinal) ||
                    aHref.StartsWith("javascript", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var m1 = ChapterPageNumRegex.Match(aHref);
                if (m1.Success && (string.IsNullOrEmpty(aid) || string.Equals(m1.Groups[1].Value, aid, StringComparison.Ordinal)))
                {
                    if (int.TryParse(m1.Groups[2].Value, out var p) && p > maxChapterPage) maxChapterPage = p;
                    if (string.IsNullOrEmpty(detail.ChapterPageUrlTemplate))
                    {
                        detail.ChapterPageUrlTemplate = $"/photos-index-aid-{m1.Groups[1].Value}-page-{{0}}.html";
                    }
                }

                var m2 = ChapterPageAltNumRegex.Match(aHref);
                if (m2.Success && (string.IsNullOrEmpty(aid) || string.Equals(m2.Groups[2].Value, aid, StringComparison.Ordinal)))
                {
                    if (int.TryParse(m2.Groups[1].Value, out var p) && p > maxChapterPage) maxChapterPage = p;
                    if (string.IsNullOrEmpty(detail.ChapterPageUrlTemplate))
                    {
                        detail.ChapterPageUrlTemplate = $"/photos-index-page-{{0}}-aid-{m2.Groups[2].Value}.html";
                    }
                }
            }

            foreach (Match pmBlock in PaginatorBlockRegex.Matches(html))
            {
                foreach (Match a in AnchorTagRegex.Matches(pmBlock.Value))
                {
                    var attrs = ParseAttributes(a.Groups[1].Value);
                    if (!attrs.TryGetValue("href", out var aHref) ||
                        string.IsNullOrWhiteSpace(aHref) ||
                        aHref.StartsWith("#", StringComparison.Ordinal) ||
                        aHref.StartsWith("javascript", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    foreach (Match pm in PageNumLinkRegex.Matches(aHref))
                    {
                        if (int.TryParse(pm.Groups[1].Value, out var p) && p > maxChapterPage) maxChapterPage = p;
                    }
                    if (string.IsNullOrEmpty(detail.ChapterPageUrlTemplate) && PageNumLinkRegex.IsMatch(aHref))
                    {
                        detail.ChapterPageUrlTemplate = Regex.Replace(aHref.Trim(), @"([?&](?:p|page)=)\d+", "$1{0}", RegexOptions.IgnoreCase);
                    }
                }
            }
            detail.TotalChapterPages = Math.Max(1, Math.Max(domTotalPages, maxChapterPage));
        }
        else
        {
            // Single episodes only paginate preview images (photos-index-page-N-aid-*.html), not downloadable sub-chapters.
            detail.TotalChapterPages = 1;
        }

        foreach (Match rel in RelatedAnchorRegex.Matches(html))
        {
            var attrs = ParseAttributes(rel.Groups[1].Value);
            if (!attrs.TryGetValue("href", out var href)) continue;
            var relAid = ExtractAidFromUrl(href);
            if (string.IsNullOrEmpty(relAid)) continue;
            var relTitle = attrs.TryGetValue("title", out var rt) && !string.IsNullOrWhiteSpace(rt)
                ? rt.Trim()
                : CleanText(rel.Groups[2].Value);
            var imgMatch = ImgTagRegex.Match(rel.Groups[2].Value);
            var relCover = "";
            if (imgMatch.Success)
            {
                var imgAttrs = ParseAttributes(imgMatch.Groups[1].Value);
                if (imgAttrs.TryGetValue("src", out var src)) relCover = NormalizeImageUrl(src);
            }
            detail.RelatedMangas.Add(new MangaCard
            {
                Aid = relAid,
                Title = relTitle,
                CoverUrl = relCover,
                PageUrl = $"{cleanBase}/photos-index-aid-{relAid}.html",
                IsCoverLoading = !string.IsNullOrWhiteSpace(relCover)
            });
        }

        return detail;
    }

    public static List<MangaDownloadItem> ParseChapterItemsFromHtml(string? html, string parentAid, string mangaTitle, string baseUrl)
    {
        var items = new List<MangaDownloadItem>();
        if (string.IsNullOrWhiteSpace(html)) return items;

        var cleanBase = (baseUrl ?? "").TrimEnd('/');
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var order = 0;

        foreach (Match cm in ChapterAnchorRegex.Matches(html))
        {
            var attrs = ParseAttributes(cm.Groups[1].Value);
            var chid = cm.Groups[2].Value.Trim();
            if (string.IsNullOrEmpty(chid) || !seen.Add(chid)) continue;

            var chTitle = CleanText(cm.Groups[3].Value);
            if (string.IsNullOrWhiteSpace(chTitle) && attrs.TryGetValue("title", out var attrTitle))
            {
                chTitle = attrTitle.Trim();
            }

            var uploadDate = "";
            if (attrs.TryGetValue("title", out var titleTooltip))
            {
                var dm = DateRegex.Match(titleTooltip);
                if (dm.Success) uploadDate = dm.Value;
            }

            items.Add(new MangaDownloadItem
            {
                Aid = chid,
                ParentAid = parentAid,
                MangaTitle = mangaTitle,
                Title = string.IsNullOrWhiteSpace(chTitle) ? $"章节 #{chid}" : chTitle,
                ItemType = MangaMetadataParser.ClassifyItemType(chTitle),
                ChapterNumber = MangaMetadataParser.ExtractChapterNumber(chTitle),
                UploadDate = uploadDate,
                DownloadPageUrl = $"{cleanBase}/download-index-aid-{chid}.html",
                DetailPageUrl = $"{cleanBase}/photos-index-aid-{chid}.html",
                OriginalOrder = order++
            });
        }

        return items;
    }

    public static (bool IsLoggedIn, string UsernameHint) DetectLoginState(string? html, string? currentUrl = null)
    {
        if (string.IsNullOrWhiteSpace(html)) return (false, "");

        var isLoginPage = (currentUrl ?? "").Contains("users-login", StringComparison.OrdinalIgnoreCase);

        var hasLogout = html.Contains("users-logout", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("users-users_fav", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("我的書架", StringComparison.Ordinal) ||
                        html.Contains("我的书架", StringComparison.Ordinal) ||
                        html.Contains("登出", StringComparison.Ordinal);

        var hasKoreanMenu = (html.Contains("韓漫", StringComparison.Ordinal) || html.Contains("韩漫", StringComparison.Ordinal)) &&
                            html.Contains("album_tabs", StringComparison.OrdinalIgnoreCase);

        if (!isLoginPage && (hasLogout || hasKoreanMenu))
        {
            var um = LoggedUserRegex.Match(CleanText(html));
            return (true, um.Success ? um.Groups[1].Value : "");
        }

        var hasLoginForm = html.Contains("users-check_login", StringComparison.OrdinalIgnoreCase) ||
                           html.Contains("login_name", StringComparison.OrdinalIgnoreCase);

        if (isLoginPage || hasLoginForm || !hasLogout)
        {
            return (false, "");
        }

        var um2 = LoggedUserRegex.Match(CleanText(html));
        return (true, um2.Success ? um2.Groups[1].Value : "");
    }

    public static WnacgChallengeInfo DetectBlockOrChallenge(int httpStatus, string? url, string? html)
    {
        if (httpStatus == 429)
        {
            return new WnacgChallengeInfo(true, "ratelimit", "收到 HTTP 429 请求过于频繁限制，已立即熔断暂停");
        }
        if (httpStatus == 403 || httpStatus == 503)
        {
            return new WnacgChallengeInfo(true, "cloudflare", $"收到 HTTP {httpStatus} 防护拦截，请在内置浏览器中完成验证");
        }
        if (httpStatus == 404)
        {
            var path = url ?? "";
            if (path.Contains("/photos-", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("-cate-", StringComparison.OrdinalIgnoreCase))
            {
                return new WnacgChallengeInfo(true, "login", "韩漫内容返回 404（未登录或登录状态失效），请登录后重试");
            }
        }

        if (string.IsNullOrWhiteSpace(html))
        {
            return new WnacgChallengeInfo(false, "none", "");
        }

        if (html.Contains("Just a moment", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("cf-challenge", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("Attention Required! | Cloudflare", StringComparison.OrdinalIgnoreCase))
        {
            return new WnacgChallengeInfo(true, "cloudflare", "检测到 Cloudflare 人机校验，请在内置浏览器中手动通过");
        }

        var hasMangaContent = html.Contains("gallary_item", StringComparison.OrdinalIgnoreCase) ||
                              html.Contains("uwconn", StringComparison.OrdinalIgnoreCase) ||
                              html.Contains("down_btn", StringComparison.OrdinalIgnoreCase);

        if (hasMangaContent)
        {
            return new WnacgChallengeInfo(false, "none", "");
        }

        if (html.Contains("geetest", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("captcha", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("滑塊", StringComparison.Ordinal) ||
            html.Contains("滑块", StringComparison.Ordinal) ||
            html.Contains("拼圖", StringComparison.Ordinal))
        {
            return new WnacgChallengeInfo(true, "captcha", "检测到滑块/图形验证码，请在弹窗中手动滑动完成验证");
        }

        if ((html.Contains("users-check_login", StringComparison.OrdinalIgnoreCase) ||
             html.Contains("login_name", StringComparison.OrdinalIgnoreCase)) &&
            !html.Contains("users-logout", StringComparison.OrdinalIgnoreCase))
        {
            return new WnacgChallengeInfo(true, "login", "需要登录账号后才能访问此内容");
        }

        return new WnacgChallengeInfo(false, "none", "");
    }

    public static WnacgChallengeInfo DetectDownloadQuotaExceeded(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return new WnacgChallengeInfo(false, "none", "");

        // Normal download pages carry static reminder notices alongside valid .zip / down_btn links.
        // Only trigger when NO valid download button or .zip archive URL exists on the page.
        var hasValidDownloadTarget = html.Contains(".zip", StringComparison.OrdinalIgnoreCase) ||
                                     html.Contains("down_btn", StringComparison.OrdinalIgnoreCase);
        if (hasValidDownloadTarget)
        {
            return new WnacgChallengeInfo(false, "none", "");
        }

        if (html.Contains("100个文件", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("100個文件", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("一小时内", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("一小時內", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("下载次数", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("下載次數", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("下载频率", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("下載頻率", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("下载过于频繁", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("下載過於頻繁", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("超过限制", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("超過限制", StringComparison.OrdinalIgnoreCase))
        {
            return new WnacgChallengeInfo(
                true,
                "ratelimit",
                "下载页提示「同 IP 一小时内下载文件已达上限（100 个）」，已自动触发风控熔断暂停。请稍后等待额度恢复，或在设置中更换独立代理 IP 后继续。");
        }

        return new WnacgChallengeInfo(false, "none", "");
    }

    public static string ExtractDirectZipUrl(string? html, string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var fallbackZip = "";
        foreach (Match a in AnchorTagRegex.Matches(html))
        {
            var attrs = ParseAttributes(a.Groups[1].Value);
            if (!attrs.TryGetValue("href", out var href) || string.IsNullOrWhiteSpace(href)) continue;
            var trimmed = WebUtility.HtmlDecode(href.Trim());
            if (!trimmed.Contains(".zip", StringComparison.OrdinalIgnoreCase) &&
                (!attrs.TryGetValue("class", out var cls) || !cls.Contains("down_btn", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            if (trimmed.StartsWith("#", StringComparison.Ordinal) ||
                trimmed.StartsWith("javascript", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var resolved = NormalizeDownloadHref(trimmed, baseUrl);
            if (string.IsNullOrWhiteSpace(resolved)) continue;

            if (attrs.TryGetValue("class", out var btnCls) && btnCls.Contains("down_btn", StringComparison.OrdinalIgnoreCase))
            {
                return resolved;
            }
            if (string.IsNullOrEmpty(fallbackZip) && resolved.Contains(".zip", StringComparison.OrdinalIgnoreCase))
            {
                fallbackZip = resolved;
            }
        }

        return fallbackZip;
    }

    private static string NormalizeDownloadHref(string href, string baseUrl)
    {
        if (href.StartsWith("//", StringComparison.Ordinal)) return "https:" + href;
        if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return href;
        }
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) &&
            Uri.TryCreate(baseUri, href, out var combined))
        {
            return combined.ToString();
        }
        return "";
    }

    public static List<int?> BuildPaginationTokens(int currentPage, int totalPages, bool hasNext)
    {
        var cur = Math.Max(1, currentPage);
        var total = Math.Max(cur, Math.Max(totalPages, hasNext ? cur + 1 : cur));
        var tokens = new List<int?>();

        if (total <= 7)
        {
            for (var p = 1; p <= total; p++) tokens.Add(p);
            return tokens;
        }

        if (cur <= 4)
        {
            for (var p = 1; p <= 5; p++) tokens.Add(p);
            tokens.Add(null);
            tokens.Add(total);
            return tokens;
        }

        if (cur >= total - 3)
        {
            tokens.Add(1);
            tokens.Add(null);
            for (var p = total - 4; p <= total; p++) tokens.Add(p);
            return tokens;
        }

        tokens.Add(1);
        tokens.Add(null);
        for (var p = cur - 2; p <= cur + 2; p++) tokens.Add(p);
        tokens.Add(null);
        tokens.Add(total);
        return tokens;
    }
}
