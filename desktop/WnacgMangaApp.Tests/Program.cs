using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Xml.Linq;
using WnacgMangaApp.Models;
using WnacgMangaApp.Services;

void AssertEq<T>(T actual, T expected, string label)
{
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
    {
        throw new Exception($"Assertion failed [{label}]: expected '{expected}', got '{actual}'");
    }
}

void AssertTrue(bool cond, string label)
{
    if (!cond) throw new Exception($"Assertion failed [{label}]: expected true");
}

// 1. Metadata & Chapter Classification Tests
{
    var cases = new (string Title, string ExpectedType, double? ExpectedEp)[]
    {
        ("[漢化] 美麗新世界 第01話", "单话", 1),
        ("[漢化] 美麗新世界 第12.5话", "单话", 12.5),
        ("社團學姊 Ch.24 [全彩]", "单话", 24),
        ("秘密教學 EP03 汉化", "单话", 3),
        ("美麗新世界 第1-50話 合集", "合集", 1),
        ("戀愛版本更新中 35-36話", "单话", 35),
        ("戀愛版本更新中 1-6話", "单话", 1),
        ("神祕的桌遊 1-10話", "单话", 1),
        ("詛咒性轉物語 1-8話", "单话", 1),
        ("[全彩韩漫] 寄宿日記 全集打包", "合集", null),
        ("某韩漫 Vol.1-5 總集", "合集", 1),
        ("岳母家的刺激生活 1-100话", "单话", 1),
        ("岳母家的刺激生活 全100话", "合集", null),
        ("鄰居姐姐 120話 完", "单话", 120)
    };

    foreach (var tc in cases)
    {
        AssertEq(MangaMetadataParser.ClassifyItemType(tc.Title), tc.ExpectedType, $"Type: {tc.Title}");
        AssertEq(MangaMetadataParser.ExtractChapterNumber(tc.Title), tc.ExpectedEp, $"Ep: {tc.Title}");
    }

    var safe = MangaMetadataParser.SanitizeFileSystemName("  Test: Manga/Name*? <1>  ");
    AssertEq(safe, "Test_ Manga_Name__ _1_", "SanitizeFileSystemName");

    // IsCardCollection, ExtractSeriesKey, ExtractSeriesDisplayTitle & DeduplicateSearchKoreanCards tests
    AssertTrue(MangaMetadataParser.IsCardCollection("逆轉食物鏈", "8話， 更新於2026-12-14 公開漫畫"), "Series collection by infoText");
    AssertTrue(!MangaMetadataParser.IsCardCollection("逆轉食物鏈 21-22話", "48張圖片， 創建於2026-12-14 公開漫畫"), "Single episode range not collection");
    AssertTrue(!MangaMetadataParser.IsCardCollection("寄宿日記 合集", "120張圖片， 創建於2026-12-14"), "Image gallery with 合集 in title alone is not native collection unless picBox/infoText says so");
    AssertTrue(MangaMetadataParser.IsCardCollection("戀愛版本更新中", "16話， 更新於2026-12-05", "<div class='cate'>韓漫/合集</div>"), "Native 韓漫/合集 badge");

    AssertEq(MangaMetadataParser.ExtractSeriesDisplayTitle("戀愛版本更新中 35-36話"), "戀愛版本更新中", "Clean series display title");
    AssertEq(MangaMetadataParser.ExtractSeriesDisplayTitle("MURMUR(耳語) 22+3話[完結]"), "MURMUR(耳語)", "Display title strips 22+3話");
    AssertEq(MangaMetadataParser.ExtractSeriesKey("逆轉食物鏈"), MangaMetadataParser.ExtractSeriesKey("逆轉食物鏈 21-22話"), "Same series key 1");
    AssertEq(MangaMetadataParser.ExtractSeriesKey("詛咒性轉物語"), MangaMetadataParser.ExtractSeriesKey("詛咒性轉物語 55-56話"), "Same series key 2");
    AssertEq(MangaMetadataParser.ExtractSeriesKey("戀愛版本更新中 1-6話"), MangaMetadataParser.ExtractSeriesKey("戀愛版本更新中 35-36話"), "Same series key 3");
    AssertEq(MangaMetadataParser.ExtractSeriesKey("神祕的桌遊"), MangaMetadataParser.ExtractSeriesKey("神秘的桌游"), "Trad/Simp series key 1");
    AssertEq(MangaMetadataParser.ExtractSeriesKey("戀愛版本更新中 35-36話"), MangaMetadataParser.ExtractSeriesKey("恋爱版本更新中"), "Trad/Simp series key 2");
    AssertEq(MangaMetadataParser.ExtractSeriesKey("在大企業當廢柴 [無修正]"), MangaMetadataParser.ExtractSeriesKey("在大企业当废柴"), "Trad/Simp series key 3");
    AssertEq(MangaMetadataParser.ExtractSeriesKey("調教開關：第二季"), MangaMetadataParser.ExtractSeriesKey("调教开关 第2季"), "Chinese season numeral normalization");
    AssertEq(MangaMetadataParser.ExtractSeriesKey("不要戀愛，要打砲"), MangaMetadataParser.ExtractSeriesKey("不要恋爱要打炮"), "Comma punctuation normalization");
    AssertTrue(MangaMetadataParser.ExtractSeriesKey("墮落物語2") != MangaMetadataParser.ExtractSeriesKey("墮落物語"), "Sequel number preserved");

    AssertEq(MangaMetadataParser.ExtractSearchQueryTitle("在大企業當廢柴 [無修正]"), "在大企業當廢柴", "ExtractSearchQueryTitle brackets");
    AssertEq(MangaMetadataParser.ExtractSearchQueryTitle("MURMUR(耳語) 22+3話[完結]"), "MURMUR(耳語)", "ExtractSearchQueryTitle subtitle preserved");

    var loveKey = MangaMetadataParser.ExtractSeriesKey("戀愛版本更新中");
    AssertTrue(MangaMetadataParser.IsSameKoreanSeries("戀愛版本更新中 1-6話", loveKey), "Series match 1-6話");
    AssertTrue(MangaMetadataParser.IsSameKoreanSeries("戀愛版本更新中 番外1話", loveKey), "Series match 番外");
    AssertTrue(!MangaMetadataParser.IsSameKoreanSeries("戀愛版本2 1-2話", loveKey), "Series rejects sequel 2");
    AssertTrue(!MangaMetadataParser.IsSameKoreanSeries("戀愛版本第2季 1-2話", loveKey), "Series rejects Season 2");
    AssertTrue(!MangaMetadataParser.IsSameKoreanSeries("戀愛版本同人", loveKey), "Series rejects non-matching suffix");

    var filterSource = new List<MangaCard>
    {
        new() { Aid = "701", Title = "戀愛版本更新中 1-6話", InfoText = "120張圖片，創建於2026-06-01", IsKoreanManga = true, IsCollection = false },
        new() { Aid = "702", Title = "戀愛版本更新中 35-36話", InfoText = "27張圖片，創建於2026-12-05", IsKoreanManga = true, IsCollection = false },
        new() { Aid = "703", Title = "戀愛版本更新中 番外1話", InfoText = "20張圖片，創建於2026-12-06", IsKoreanManga = true, IsCollection = false },
        new() { Aid = "704", Title = "戀愛版本更新中", InfoText = "16話，更新於2026-12-05", IsKoreanManga = true, IsCollection = true },
        new() { Aid = "705", Title = "戀愛版本2 1-2話", InfoText = "30張圖片，創建於2026-12-06", IsKoreanManga = true, IsCollection = false },
        new() { Aid = "706", Title = "戀愛版本同人", InfoText = "25張圖片，創建於2026-12-06", IsKoreanManga = false, IsCollection = false }
    };
    var filteredSingleEpisodes = MangaMetadataParser.FilterMatchingKoreanSingleEpisodes(
        filterSource,
        loveKey,
        "戀愛版本更新中",
        "704",
        "https://www.wnacg.com");
    AssertEq(filteredSingleEpisodes.Count, 3, "FilterMatchingKoreanSingleEpisodes keeps 3 matching single episodes");
    AssertTrue(filteredSingleEpisodes.All(i => i.ItemType == "单话"), "All filtered episodes classify as 单话");
    AssertEq(filteredSingleEpisodes[0].UploadDate, "2026-06-01", "UploadDate normalized from InfoText");

    // Search deduplication scoped ONLY to Korean manga:
    var dedupInput = new List<MangaCard>
    {
        new() { Aid = "1", Title = "戀愛版本更新中 35-36話", InfoText = "27張圖片，創建於2026-12-05", IsKoreanManga = true, IsCollection = false },
        new() { Aid = "2", Title = "戀愛版本更新中", InfoText = "16話，更新於2026-12-05", IsKoreanManga = true, IsCollection = true },
        new() { Aid = "3", Title = "戀愛版本更新中 33-34話", InfoText = "26張圖片，創建於2026-11-21", IsKoreanManga = true, IsCollection = false },
        new() { Aid = "4", Title = "只有單集沒有合集的韓漫 1-2話", InfoText = "30張圖片", IsKoreanManga = true, IsCollection = false },
        new() { Aid = "5", Title = "只有單集沒有合集的韓漫 3-4話", InfoText = "32張圖片", IsKoreanManga = true, IsCollection = false },
        new() { Aid = "6", Title = "非韓漫同人本 1", InfoText = "20張圖片", IsKoreanManga = false, IsCollection = false },
        new() { Aid = "7", Title = "非韓漫同人本 2", InfoText = "22張圖片", IsKoreanManga = false, IsCollection = false }
    };
    var deduped = MangaMetadataParser.DeduplicateSearchKoreanCards(dedupInput);
    AssertEq(deduped.Count, 5, "Deduplicated: 2 for series with collection + 1 for episodes-only Korean series + 2 untouched non-Korean");
    AssertEq(deduped[0].CardTypeBadge, "单集 · 2", "Series A single merged badge");
    AssertEq(deduped[0].Title, "戀愛版本更新中", "Merged single card displays clean series title");
    AssertEq(deduped[0].MergedSiblings.Count, 2, "Series A single siblings count");
    AssertEq(deduped[1].CardTypeBadge, "合集", "Series A collection badge");
    AssertEq(deduped[2].CardTypeBadge, "单集 · 2", "Episodes-only Korean series does not fabricate collection");
    AssertTrue(!deduped[3].ShowTypeBadge && !deduped[4].ShowTypeBadge, "Non-Korean cards do not show Korean badges and are not merged");

    Console.WriteLine("[PASS] MangaMetadataParser classification, episode extraction, search-only Korean deduplication, filename sanitization");
}

// 2. WnacgHtmlParser Tests (Categories, List, Detail Chapters, Single Gallery, Login, Challenge)
{
    const string baseHtml = @"
<html><body>
  <div id=""header"">
    <a href=""/users-logout.html"">登出</a> 歡迎: DemoUser
    <ul id=""album_tabs"">
      <li><a href=""/albums-index-cate-5.html"">同人誌</a></li>
      <li>
        <a href=""/albums-index-cate-19.html"">韓漫</a>
        <div class=""drop_dwon"">
          <a href=""/albums-index-cate-20.html"">漢化</a>
          <a href=""/albums-index-cate-21.html"">生肉</a>
        </div>
      </li>
    </ul>
  </div>
  <ul class=""cc"">
    <li class=""gallary_item"">
      <div class=""pic_box""><a href=""/photos-index-aid-280001.html""><img src=""//t1.example.com/1.jpg""/></a></div>
      <div class=""info""><div class=""title""><a href=""/photos-index-aid-280001.html"">美麗新世界 合集</a></div><div class=""info_col"">120張照片 2026-12-01</div></div>
    </li>
    <li class=""gallary_item"">
      <div class=""pic_box""><a href=""/photos-index-aid-280002.html""><img src=""///t2.example.com/2.webp""/></a></div>
      <div class=""info""><div class=""title""><a href=""/photos-index-aid-280002.html"">秘密教學 第01話</a></div><div class=""info_col"">45張照片 2026-12-10</div></div>
    </li>
  </ul>
  <div class=""paginator""><span class=""thispage"">1</span><a href=""/albums-index-page-2-cate-19.html"">2</a><a href=""/albums-index-page-5-cate-19.html"">5</a></div>
</body></html>";

    var cats = WnacgHtmlParser.ParseKoreanCategories(baseHtml);
    AssertEq(cats.Count, 3, "Korean categories count");
    AssertEq(cats[0].Id, "19", "First Korean cat id");
    AssertEq(cats[0].Name, "韩漫", "First Korean cat name");
    AssertEq(cats[1].Name, "韩漫 · 汉化", "Second Korean cat name");

    var list = WnacgHtmlParser.ParseMangaListPage(baseHtml, "https://www.wnacg.com", "韩漫");
    AssertEq(list.Cards.Count, 2, "List cards count");
    AssertEq(list.Cards[0].Aid, "280001", "Card 0 Aid");
    AssertEq(list.Cards[0].CoverUrl, "https://t1.example.com/1.jpg", "Card 0 CoverUrl");
    AssertEq(list.Cards[1].CoverUrl, "https://t2.example.com/2.webp", "Card 1 triple-slash CoverUrl");
    AssertTrue(list.HasNextPage, "HasNextPage");
    AssertEq(list.TotalPages, 5, "TotalPages");

    var (logged, userHint) = WnacgHtmlParser.DetectLoginState(baseHtml);
    AssertTrue(logged, "DetectLoginState logged in");
    AssertEq(userHint, "DemoUser", "DetectLoginState user hint");

    const string detailHtml = @"
<html><body>
  <h2>美麗新世界</h2>
  <div class=""uwthumb""><img src=""//t1.example.com/cover.jpg""/></div>
  <div class=""uwuinfo""><p>某作者</p></div>
  <div class=""uwconn"">
    <label>分類：韓漫／漢化</label>
    <label>章節：120</label>
    <label>狀態：連載中</label>
    <p>簡介：测试简介内容</p>
  </div>
  <div class=""addtags""><a class=""tagshow"">全彩</a><a class=""tagshow"">韓漫</a></div>
  <div class=""sr_compact"">
    <a class=""tagshow"" data-chid=""300101"" title=""2026-12-01"">第01話</a>
    <a class=""tagshow"" data-chid=""300102"" title=""2026-12-05"">第1-10話 合集</a>
  </div>
  <div class=""f_left paginator""><span class=""thispage"">1</span><a href=""/photos-index-aid-280001-page-2.html"">2</a></div>
</body></html>";

    var detail = WnacgHtmlParser.ParseMangaDetail(detailHtml, "280001", "https://www.wnacg.com");
    AssertEq(detail.Title, "美麗新世界", "Detail title");
    AssertEq(detail.Author, "某作者", "Detail author");
    AssertTrue(detail.IsCollection, "Detail IsCollection");
    AssertEq(detail.TotalChapterPages, 2, "Detail TotalChapterPages");
    AssertEq(detail.ChapterPageUrlTemplate, "/photos-index-aid-280001-page-{0}.html", "Detail ChapterPageUrlTemplate");
    AssertEq(detail.Items.Count, 2, "Detail Items count");
    AssertEq(detail.Items[0].ItemType, "单话", "Item 0 type");
    AssertEq(detail.Items[1].ItemType, "合集", "Item 1 type");
    AssertEq(detail.Items[1].DownloadPageUrl, "https://www.wnacg.com/download-index-aid-300102.html", "Item 1 download url");

    // Collection pagination Format A (<div class="pages">, nested div) & Format B (photos-index-page-{p}-aid-{aid}.html)
    const string collectionFormatAHtml = @"
<html><body>
  <h2>異世界騎士團長</h2>
  <div class=""sr_compact""><a class=""tagshow"" data-chid=""400001"">第1話 異世界騎士團長 1-4話</a></div>
  <div class=""pages""><div class=""inner""><span class=""current"">1</span><a href=""/photos-index-aid-390001-page-2.html"">2</a><a href=""/photos-index-aid-390001-page-4.html"">4</a><a href=""/photos-index-aid-390001-page-2.html"">後頁></a></div></div>
</body></html>";
    var colA = WnacgHtmlParser.ParseMangaDetail(collectionFormatAHtml, "390001", "https://www.wnacg.com");
    AssertEq(colA.TotalChapterPages, 4, "Collection Format A TotalChapterPages");
    AssertEq(colA.ChapterPageUrlTemplate, "/photos-index-aid-390001-page-{0}.html", "Collection Format A template");

    const string collectionFormatBHtml = @"
<html><body>
  <h2>某韓漫合集</h2>
  <div class=""sr_compact""><a class=""tagshow"" data-chid=""400002"">第1話</a></div>
  <div class=""f_left paginator""><span class=""thispage"">1</span><a href=""/photos-index-page-2-aid-390002.html"">2</a><a href=""/photos-index-page-4-aid-390002.html"">4</a></div>
</body></html>";
    var colB = WnacgHtmlParser.ParseMangaDetail(collectionFormatBHtml, "390002", "https://www.wnacg.com");
    AssertEq(colB.TotalChapterPages, 4, "Collection Format B TotalChapterPages");
    AssertEq(colB.ChapterPageUrlTemplate, "/photos-index-page-{0}-aid-390002.html", "Collection Format B template");

    const string singleHtml = @"<html><body><h2>戀愛版本更新中 35-36話</h2><div class=""uwconn""><label>頁數：27P</label></div></body></html>";
    var single = WnacgHtmlParser.ParseMangaDetail(singleHtml, "290001", "https://www.wnacg.com");
    AssertEq(single.Items.Count, 1, "Single gallery fallback count");
    AssertEq(single.Items[0].Aid, "290001", "Single gallery fallback aid");
    AssertTrue(!single.IsCollection, "Single 35-36話 page must NOT be marked IsCollection");

    const string searchMixedHtml = @"
<html><body><ul class=""cc"">
  <li class=""gallary_item"">
    <div class=""pic_box""><span class=""cate"">韓漫/漢化</span><a href=""/photos-index-aid-500001.html""><img src=""//t1.example.com/a.jpg""/></a></div>
    <div class=""info""><div class=""title""><a href=""/photos-index-aid-500001.html"">戀愛版本更新中 35-36話</a></div><div class=""info_col"">27張圖片， 創建於2026-12-05</div></div>
  </li>
  <li class=""gallary_item"">
    <div class=""pic_box""><span class=""cate"">韓漫/合集</span><span class=""badge"">合集</span><a href=""/photos-index-aid-500002.html""><img src=""//t1.example.com/b.jpg""/></a></div>
    <div class=""info""><div class=""title""><a href=""/photos-index-aid-500002.html"">戀愛版本更新中</a></div><div class=""info_col"">16話， 更新於2026-12-05</div></div>
  </li>
  <li class=""gallary_item"">
    <div class=""pic_box""><span class=""cate"">同人誌/漢化</span><a href=""/photos-index-aid-500003.html""><img src=""//t1.example.com/c.jpg""/></a></div>
    <div class=""info""><div class=""title""><a href=""/photos-index-aid-500003.html"">某同人誌</a></div><div class=""info_col"">40張圖片， 創建於2026-12-05</div></div>
  </li>
</ul></body></html>";
    var mixedSearch = WnacgHtmlParser.ParseMangaListPage(searchMixedHtml, "https://www.wnacg.com", "全站搜索", assumeKoreanCategory: false);
    AssertEq(mixedSearch.Cards.Count, 3, "Mixed search cards parsed");
    AssertTrue(mixedSearch.Cards[0].IsKoreanManga && !mixedSearch.Cards[0].IsCollection, "Search Korean single card");
    AssertTrue(mixedSearch.Cards[1].IsKoreanManga && mixedSearch.Cards[1].IsCollection, "Search Korean real collection card");
    AssertTrue(!mixedSearch.Cards[2].IsKoreanManga && !mixedSearch.Cards[2].ShowTypeBadge, "Search non-Korean card");
    AssertTrue(!mixedSearch.HasNextPage && mixedSearch.TotalPages == 1, "Single page search without paginator must not report HasNextPage");

    // Regression: CSS pseudo-element / data-wn-badge & cate-20 / cate-38 detection without literal 韓漫 in HTML body
    const string cssBadgeSearchHtml = @"
<html><body>
<ul class=""cc"">
  <li class=""gallary_item"" data-wn-badge=""pic_box | cate-20 | 韓漫/漢化"">
    <div class=""pic_box cate-20""><a href=""/photos-index-aid-600001.html""><img src=""//t1.example.com/1.jpg""/></a></div>
    <div class=""info""><div class=""title""><a href=""/photos-index-aid-600001.html"">神祕的桌遊 第01話</a></div><div class=""info_col"">30張圖片，創建於2026-10-01</div></div>
  </li>
  <li class=""gallary_item"">
    <div class=""pic_box cate-20""><a href=""/photos-index-aid-600002.html""><img src=""//t1.example.com/2.jpg""/></a></div>
    <div class=""info""><div class=""title""><a href=""/photos-index-aid-600002.html"">神秘的桌游 2-3話</a></div><div class=""info_col"">42張圖片，創建於2026-10-15</div></div>
  </li>
  <li class=""gallary_item"" data-wn-badge=""pic_box | cate-38 | 韓漫/合集"">
    <div class=""pic_box cate-38""><a href=""/photos-index-aid-600003.html""><img src=""//t1.example.com/3.jpg""/></a></div>
    <div class=""info""><div class=""title""><a href=""/photos-index-aid-600003.html"">神祕的桌遊</a></div><div class=""info_col"">12話，更新於2026-12-06</div></div>
  </li>
</ul>
<div class=""paginator""><span class=""thispage"">1</span></div>
</body></html>";
    var cssParsed = WnacgHtmlParser.ParseMangaListPage(cssBadgeSearchHtml, "https://www.wnacg.com", "全站搜索", assumeKoreanCategory: false);
    AssertEq(cssParsed.Cards.Count, 3, "CSS badge search parsed 3 cards");
    AssertTrue(cssParsed.Cards[0].IsKoreanManga && !cssParsed.Cards[0].IsCollection, "data-wn-badge Korean single detected");
    AssertTrue(cssParsed.Cards[1].IsKoreanManga && !cssParsed.Cards[1].IsCollection, "CSS cate-20 Korean single detected");
    AssertTrue(cssParsed.Cards[2].IsKoreanManga && cssParsed.Cards[2].IsCollection, "CSS cate-38 Korean collection detected");
    AssertTrue(!cssParsed.HasNextPage && cssParsed.TotalPages == 1, "Single-page paginator has no next page");
    var cssDeduped = MangaMetadataParser.DeduplicateSearchKoreanCards(cssParsed.Cards);
    AssertEq(cssDeduped.Count, 2, "Trad + Simp singles merged into 1 card + 1 collection card");
    AssertEq(cssDeduped[0].CardTypeBadge, "单集 · 2", "Trad + Simp singles merged badge");
    AssertEq(cssDeduped[1].CardTypeBadge, "合集", "Collection card kept distinct");

    // Multi-page search pagination without <div class="paginator"> + DOM-stamped <html> attributes
    const string multiPageSearchHtml = @"
<html data-wn-cur-page=""1"" data-wn-total-pages=""4"" data-wn-has-next=""1""><body>
<ul class=""cc"">
  <li class=""gallary_item"" data-wn-badge=""pic_box | cate-20 | 韓漫/漢化"">
    <div class=""pic_box cate-20""><a href=""/photos-index-aid-700001.html""><img src=""//t1.example.com/1.jpg""/></a></div>
    <div class=""info""><div class=""title""><a href=""/photos-index-aid-700001.html"">人妻獵人 108-109話</a></div><div class=""info_col"">35張圖片，創建於2026-01-17</div></div>
  </li>
</ul>
<div class=""pages""><span class=""current"">1</span><a href=""/search/index.php?q=人妻獵人&p=2"">2</a><a href=""/search/index.php?q=人妻獵人&p=3"">3</a><a href=""/search/index.php?q=人妻獵人&p=4"">4</a></div>
</body></html>";
    var multiSearchParsed = WnacgHtmlParser.ParseMangaListPage(multiPageSearchHtml, "https://www.wnacg.com", "全站搜索", assumeKoreanCategory: false);
    AssertEq(multiSearchParsed.CurrentPage, 1, "Multi-page search current page");
    AssertEq(multiSearchParsed.TotalPages, 4, "Multi-page search total pages");
    AssertTrue(multiSearchParsed.HasNextPage, "Multi-page search HasNextPage");

    // Regex-only fallback without DOM attributes and with nested div inside paginator wrapper
    const string nonDomMultiPageSearchHtml = @"
<html><body>
<ul class=""cc"">
  <li class=""gallary_item""><div class=""pic_box cate-20""><a href=""/photos-index-aid-700002.html""><img src=""//t1.example.com/2.jpg""/></a></div><div class=""info""><div class=""title""><a href=""/photos-index-aid-700002.html"">人妻獵人 106-107話</a></div></div></li>
</ul>
<div class=""fanye""><div class=""inner""><span class=""active"">1</span><a href=""/search/index.php?q=人妻獵人&p=2"">2</a><a href=""/search/index.php?q=人妻獵人&p=4"">4</a></div></div>
</body></html>";
    var nonDomParsed = WnacgHtmlParser.ParseMangaListPage(nonDomMultiPageSearchHtml, "https://www.wnacg.com", "全站搜索", assumeKoreanCategory: false);
    AssertEq(nonDomParsed.CurrentPage, 1, "Non-DOM search current page");
    AssertEq(nonDomParsed.TotalPages, 4, "Non-DOM search total pages");
    AssertTrue(nonDomParsed.HasNextPage, "Non-DOM search HasNextPage");

    // Download quota detection (must ignore normal download pages that carry static reminder notices)
    const string normalDownloadHtml = @"<html><body><p>注意：同一IP一小時內只能下載100個文件</p><a class=""down_btn"" href=""https://down.example.com/test.zip"">本地下載</a></body></html>";
    AssertTrue(!WnacgHtmlParser.DetectDownloadQuotaExceeded(normalDownloadHtml).IsBlocked, "Normal download page with static notice must not false-block");
    const string blockedDownloadHtml = @"<html><body><div class=""msg"">提示：同一IP一小時內只能下載100個文件，已超過限制，請稍後再試</div></body></html>";
    var quotaBlocked = WnacgHtmlParser.DetectDownloadQuotaExceeded(blockedDownloadHtml);
    AssertTrue(quotaBlocked.IsBlocked && quotaBlocked.Kind == "ratelimit", "Quota-exceeded download page detected");

    // ExtractDirectZipUrl extracts absolute/protocol-relative .zip download button URLs
    AssertEq(
        WnacgHtmlParser.ExtractDirectZipUrl(@"<a class=""down_btn"" href=""//down.wnacg.com/data/413293.zip?n=test"">本地下載</a>", "https://www.wnacg.com/download-index-aid-413293.html"),
        "https://down.wnacg.com/data/413293.zip?n=test",
        "ExtractDirectZipUrl normalizes protocol-relative .zip URL");
    AssertEq(
        WnacgHtmlParser.ExtractDirectZipUrl(@"<a href=""/dl/413293.zip"">zip</a>", "https://www.wnacg.com/download-index-aid-413293.html"),
        "https://www.wnacg.com/dl/413293.zip",
        "ExtractDirectZipUrl resolves relative .zip fallback URL");

    // Single episode detail with preview-image pagination (photos-index-page-N-aid-*.html) must keep TotalChapterPages=1
    const string singleEpPreviewPaginatedHtml = @"
<html><body>
  <h2>逆轉食物鏈 第1話</h2>
  <label>分類：韓漫 / 漢化</label>
  <ul class=""cc""><li class=""gallary_item""><a href=""/photos-view-id-1.html"">P1</a></li></ul>
  <div class=""paginator""><a href=""/photos-index-page-2-aid-413293.html"">2</a><a href=""/photos-index-page-3-aid-413293.html"">3</a></div>
</body></html>";
    var singleEpDetail = WnacgHtmlParser.ParseMangaDetail(singleEpPreviewPaginatedHtml, "413293", "https://www.wnacg.com");
    AssertTrue(!singleEpDetail.IsCollection, "Single episode without 合集/話數 label is not a collection");
    AssertEq(singleEpDetail.TotalChapterPages, 1, "Single episode preview pagination ignored for TotalChapterPages");

    AssertTrue(WnacgHtmlParser.DetectBlockOrChallenge(429, "", "").IsBlocked, "429 challenge");
    AssertTrue(WnacgHtmlParser.DetectBlockOrChallenge(404, "/albums-index-cate-19.html", "").IsBlocked, "404 korean guest block");
    AssertTrue(WnacgHtmlParser.DetectBlockOrChallenge(200, "", "<div>請完成滑塊驗證</div>").Kind == "captcha", "Slider captcha detection");

    // Regression: logged-in page with hidden login modal/captcha script strings must still count as logged in & unblocked
    const string loggedInWithModalHtml = @"
<html><body>
  <a href=""/users-logout.html"">登出</a>
  <div id=""login_modal"" style=""display:none""><input name=""login_name""/><script>const x='captcha';</script></div>
  <ul class=""cc"">
    <li class='gallary_item'><div class=""title""><a href=""/photos-index-aid-280099.html"">測試韓漫</a></div></li>
  </ul>
</body></html>";
    var (loggedModal, _) = WnacgHtmlParser.DetectLoginState(loggedInWithModalHtml, "https://www.wnacg.com/albums-index-page-1-cate-19.html");
    AssertTrue(loggedModal, "Logged-in page with hidden login modal");
    AssertTrue(!WnacgHtmlParser.DetectBlockOrChallenge(200, "https://www.wnacg.com/albums-index-page-1-cate-19.html", loggedInWithModalHtml).IsBlocked, "Content page not false-blocked");
    var (unauthLogin, _) = WnacgHtmlParser.DetectLoginState(@"<form action=""/users-check_login.html""><input name=""login_name""/></form>", "https://www.wnacg.com/users-login.html");
    AssertTrue(!unauthLogin, "Login page itself is not logged in");

    static string FmtTokens(int cur, int total, bool next = false) =>
        string.Join(",", WnacgHtmlParser.BuildPaginationTokens(cur, total, next).Select(t => t?.ToString() ?? "..."));
    AssertEq(FmtTokens(1, 1), "1", "Pagination single page");
    AssertEq(FmtTokens(2, 4), "1,2,3,4", "Pagination small page count");
    AssertEq(FmtTokens(4, 7), "1,2,3,4,5,6,7", "Pagination threshold 7 pages");
    AssertEq(FmtTokens(1, 968, true), "1,2,3,4,5,...,968", "Pagination near start (p=1)");
    AssertEq(FmtTokens(4, 968, true), "1,2,3,4,5,...,968", "Pagination near start (p=4)");
    AssertEq(FmtTokens(5, 968, true), "1,...,3,4,5,6,7,...,968", "Pagination early middle (p=5)");
    AssertEq(FmtTokens(17, 968, true), "1,...,15,16,17,18,19,...,968", "Pagination middle (p=17)");
    AssertEq(FmtTokens(965, 968, true), "1,...,964,965,966,967,968", "Pagination near end (p=965)");
    AssertEq(FmtTokens(968, 968, false), "1,...,964,965,966,967,968", "Pagination at end (p=968)");
    Console.WriteLine("[PASS] WnacgHtmlParser categories, list, detail, login, and block detection");
}

// 3. RateLimitGuard Tests
{
    var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    var delays = new List<int>();
    var guard = new RateLimitGuard(
        utcNow: () => now,
        delayAsync: (ms, _) =>
        {
            delays.Add(ms);
            now = now.AddMilliseconds(ms);
            return Task.CompletedTask;
        })
    {
        MinBrowseDelayMs = 2000,
        MaxBrowseDelayMs = 2000,
        MinDownloadDelayMs = 4000,
        MaxDownloadDelayMs = 4000,
        MaxRequestsPerMinute = 3
    };

    await guard.WaitForNextSlotAsync(isDownload: false, CancellationToken.None);
    await guard.WaitForNextSlotAsync(isDownload: false, CancellationToken.None);
    AssertEq(delays.Count, 1, "Second request waited");
    AssertEq(delays[0], 2000, "Browse delay enforced");

    await guard.WaitForNextSlotAsync(isDownload: true, CancellationToken.None);
    AssertEq(delays[1], 4000, "Download delay enforced");

    // 4th request within 1 minute hits MaxRequestsPerMinute=3 -> waits until minute window clears
    await guard.WaitForNextSlotAsync(isDownload: false, CancellationToken.None);
    AssertTrue(delays[2] > 50000, "1-minute hard request cap enforced");

    guard.TripCircuitBreaker("HTTP 429", 30);
    AssertTrue(guard.IsCircuitBroken, "Circuit breaker tripped");
    var threw = false;
    try { await guard.WaitForNextSlotAsync(false, CancellationToken.None); }
    catch (InvalidOperationException) { threw = true; }
    AssertTrue(threw, "Circuit breaker blocks requests");
    guard.ResetCircuitBreaker();
    AssertTrue(!guard.IsCircuitBroken, "Circuit breaker reset");

    // Rolling 1-hour IP download cap test
    guard.MaxDownloadsPerHour = 2;
    AssertTrue(guard.CanStartDownload(out var c0, out _) && c0 == 0, "Hourly quota starts empty");
    guard.RecordDownloadCompleted();
    guard.RecordDownloadCompleted();
    AssertTrue(!guard.CanStartDownload(out var c2, out var waitMin) && c2 == 2 && waitMin > 0, "Hourly quota blocks 3rd download when cap=2");
    now = now.AddMinutes(61);
    AssertTrue(guard.CanStartDownload(out var cAfter, out _) && cAfter == 0, "Hourly quota resets after 61 minutes");
    Console.WriteLine("[PASS] RateLimitGuard pacing, 1-min cap, 1-hour download quota, and circuit breaker");
}

// 4. DPAPI CredentialProtector, ConfigService & Backup Tests
{
    var secret = "SampleTestSecret#123";
    var enc = CredentialProtector.Protect(secret);
    AssertTrue(!string.IsNullOrWhiteSpace(enc) && enc != secret, "DPAPI encrypted");
    AssertEq(CredentialProtector.Unprotect(enc), secret, "DPAPI roundtrip");

    var tmpDir = Path.Combine(Path.GetTempPath(), $"wnacg-test-{Guid.NewGuid():N}");
    Directory.CreateDirectory(tmpDir);
    try
    {
        var cfgPath = Path.Combine(tmpDir, "config.json");
        var svc = new ConfigService(cfgPath);
        var cfg = svc.Load();
        cfg.LoginUsername = "TestUser";
        cfg.LoginPasswordProtected = enc;
        cfg.DownloadDirectory = Path.Combine(tmpDir, "Downloads");
        cfg.FavoriteMangas.Add(new FavoriteManga { Aid = "1001", Title = "测试收藏韩漫" });
        cfg.SearchHistory.Add("测试搜索");
        cfg.MaxDownloadsPerHour = 120; // should clamp to <= 95
        cfg.RecentDownloadTimestampsUtc.Add(DateTime.UtcNow.AddMinutes(-90)); // should prune >60 min
        cfg.RecentDownloadTimestampsUtc.Add(DateTime.UtcNow.AddMinutes(-10)); // should keep

        // Risk control granular toggles default ON
        AssertTrue(cfg.RiskControlEnabled && cfg.EffectiveRecommendDiskCache && cfg.EffectiveBrowsePacing && cfg.EffectiveDownloadThrottle && cfg.EffectiveCircuitBreaker, "Risk control defaults all enabled");
        cfg.RiskControlBrowsePacing = false;
        AssertTrue(!cfg.EffectiveBrowsePacing && cfg.EffectiveRecommendDiskCache && cfg.EffectiveDownloadThrottle && cfg.AnyRiskControlEnabled, "Granular sub-toggle independence");
        cfg.RiskControlEnabled = false;
        AssertTrue(!cfg.EffectiveRecommendDiskCache && !cfg.EffectiveBrowsePacing && !cfg.EffectiveDownloadThrottle && !cfg.EffectiveCircuitBreaker && !cfg.AnyRiskControlEnabled, "Master switch disables all effective risk control");

        // Named download presets & per-manga preset map sanitization
        var presetDir = Path.Combine(tmpDir, "CustomPresets", "人妻獵人");
        cfg.DownloadPresets.Add(new DownloadLocationPreset { Id = "p1", Name = "人妻獵人", Directory = presetDir });
        cfg.MangaDownloadPresetMap["series:人妻猎人"] = "p1";
        cfg.MangaDownloadPresetMap["series:orphan"] = "missing-id";

        var saved = svc.Save(cfg);
        AssertEq(saved.MaxDownloadsPerHour, 95, "MaxDownloadsPerHour clamped to 95");
        AssertEq(saved.RecentDownloadTimestampsUtc.Count, 1, "Old >60m download timestamp pruned");
        AssertTrue(!saved.RiskControlEnabled && !saved.RiskControlBrowsePacing && saved.RiskControlRecommendDiskCache, "Granular risk toggles persisted");
        AssertEq(saved.DownloadPresets.Count, 1, "Download preset persisted");
        AssertTrue(saved.MangaDownloadPresetMap.ContainsKey("series:人妻猎人") && !saved.MangaDownloadPresetMap.ContainsKey("series:orphan"), "Dangling preset mapping pruned");

        // ResolveDownloadTargetDirectory avoids double subfolder when preset dir already ends with manga title (including Trad/Simp)
        var dedupDir = ConfigService.ResolveDownloadTargetDirectory("人妻獵人", saved.DownloadDirectory, saved.CreateMangaSubfolder, presetDir);
        AssertEq(Path.GetFullPath(dedupDir), Path.GetFullPath(presetDir), "Preset folder named after manga avoids double nesting");
        var simpPresetDir = Path.Combine(tmpDir, "逆转食物链");
        var tradSimpDedupDir = ConfigService.ResolveDownloadTargetDirectory("逆轉食物鏈", saved.DownloadDirectory, saved.CreateMangaSubfolder, simpPresetDir);
        AssertEq(Path.GetFullPath(tradSimpDedupDir), Path.GetFullPath(simpPresetDir), "Trad/Simp preset folder avoids double nesting");
        var archiveDir = ConfigService.ResolveDownloadTargetDirectory("人妻獵人", saved.DownloadDirectory, saved.CreateMangaSubfolder, Path.Combine(tmpDir, "Archive"));
        AssertEq(Path.GetFullPath(archiveDir), Path.GetFullPath(Path.Combine(tmpDir, "Archive", "人妻獵人")), "Generic archive folder still creates manga subfolder");

        // UpdatePendingQueueTargetDirectory updates queued pending items for active manga across Trad/Simp variants
        var qTarget = Path.Combine(tmpDir, "AuthorA", "测试漫画甲");
        var qOtherDir = Path.Combine(tmpDir, "AuthorB", "测试漫画乙");
        var queue = new List<DownloadTaskItem>
        {
            new() { Aid = "901", ParentAid = "900", MangaTitle = "測試漫畫甲 47-48話", TargetDirectory = saved.DownloadDirectory, PresetName = "默认下载目录", Status = "待下载" },
            new() { Aid = "902", ParentAid = "", MangaTitle = "測試漫畫甲 49-50話", TargetDirectory = saved.DownloadDirectory, PresetName = "默认下载目录", Status = "待重新下载" },
            new() { Aid = "903", ParentAid = "900", MangaTitle = "測試漫畫甲 45-46話", TargetDirectory = saved.DownloadDirectory, PresetName = "默认下载目录", Status = "已完成" },
            new() { Aid = "904", ParentAid = "900", MangaTitle = "測試漫畫甲 51-52話", TargetDirectory = saved.DownloadDirectory, PresetName = "默认下载目录", IsActive = true, Status = "下载中" },
            new() { Aid = "999", ParentAid = "990", MangaTitle = "測試漫畫乙 1-2話", TargetDirectory = qOtherDir, PresetName = "测试漫画乙", Status = "待下载" }
        };
        var syncedCount = ConfigService.UpdatePendingQueueTargetDirectory(
            queue,
            new HashSet<string>(StringComparer.Ordinal) { "901" },
            "900",
            "測試漫畫甲",
            qTarget,
            "測試漫畫甲");
        AssertEq(syncedCount, 2, "Only matching non-active non-completed queued tasks are updated");
        AssertEq(Path.GetFullPath(queue[0].TargetDirectory), Path.GetFullPath(qTarget), "Queued task matched by AID/ParentAid updated");
        AssertEq(queue[0].PresetName, "測試漫畫甲", "Updated PresetName for queue[0]");
        AssertEq(Path.GetFullPath(queue[1].TargetDirectory), Path.GetFullPath(qTarget), "Queued task matched by Trad/Simp series key updated");
        AssertEq(Path.GetFullPath(queue[2].TargetDirectory), Path.GetFullPath(saved.DownloadDirectory), "Completed task keeps original path");
        AssertEq(Path.GetFullPath(queue[3].TargetDirectory), Path.GetFullPath(saved.DownloadDirectory), "Active downloading task keeps original path");
        AssertEq(Path.GetFullPath(queue[4].TargetDirectory), Path.GetFullPath(qOtherDir), "Different manga in queue is untouched");

        var reloaded = svc.Load();
        AssertEq(reloaded.FavoriteMangas.Count, 1, "Favorites persisted");
        AssertEq(reloaded.RecentDownloadTimestampsUtc.Count, 1, "Recent download timestamp persisted");
        AssertEq(reloaded.DownloadPresets[0].Name, "人妻獵人", "Preset name persisted");
        AssertEq(reloaded.DownloadPresets[0].ToString(), "人妻獵人", "Preset ToString renders Name for ComboBox");
        AssertEq(CredentialProtector.Unprotect(reloaded.LoginPasswordProtected), secret, "Encrypted password persisted");

        var backupPath = Path.Combine(tmpDir, "backup.json");
        var pkg = svc.ExportBackup(backupPath, reloaded);
        AssertEq(pkg.Data.LoginPasswordProtected, "", "Backup strips encrypted password");
        AssertEq(pkg.Data.RecentDownloadTimestampsUtc.Count, 0, "Backup strips runtime hourly timestamps");

        var readPkg = ConfigService.ReadBackupFile(backupPath);
        AssertEq(readPkg.Data.FavoriteMangas.Count, 1, "Backup reads favorites");

        // Merge restore should keep existing credentials & add new favorite + new preset
        readPkg.Data.FavoriteMangas.Add(new FavoriteManga { Aid = "1002", Title = "新增合并漫画" });
        readPkg.Data.DownloadPresets.Add(new DownloadLocationPreset { Id = "p2", Name = "第二配置", Directory = Path.Combine(tmpDir, "P2") });
        readPkg.Data.MangaDownloadPresetMap["aid:1002"] = "p2";
        var (merged, addedFavs, _, safety) = svc.RestoreFromBackup(readPkg, reloaded, mergeOnly: true);
        AssertEq(addedFavs, 1, "Merge added 1 favorite");
        AssertEq(merged.FavoriteMangas.Count, 2, "Merged total 2 favorites");
        AssertEq(merged.DownloadPresets.Count, 2, "Merge added 1 download preset");
        AssertEq(merged.MangaDownloadPresetMap["aid:1002"], "p2", "Merge added manga preset mapping");
        AssertTrue(File.Exists(safety), "Safety pre-restore snapshot created");
        Console.WriteLine("[PASS] CredentialProtector, ConfigService, Granular Risk Toggles & Download Presets");
    }
    finally
    {
        try { Directory.Delete(tmpDir, true); } catch { /* ignore */ }
    }
}

// 5. PosterCacheService Tests
{
    var tmpCache = Path.Combine(Path.GetTempPath(), $"wnacg-cache-test-{Guid.NewGuid():N}");
    try
    {
        var cache = new PosterCacheService(tmpCache);
        var cards = new List<MangaCard>
        {
            new() { Aid = "555", Title = "缓存漫画", CoverUrl = "https://t1.example.com/555.jpg" }
        };
        cache.SavePage("19", 1, true, 3, cards);
        AssertTrue(cache.TryLoadPage("19", 1, "https://www.wnacg.com", out var loaded, out var hasNext, out var total, out _), "Page cache load");
        AssertEq(loaded.Count, 1, "Loaded card count");
        AssertTrue(hasNext && total == 3, "Loaded pagination metadata");

        var imgBytes = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        cache.SaveCoverBytes("https://t1.example.com/555.jpg", imgBytes);
        AssertTrue(cache.TryReadCoverBytes("https://t1.example.com/555.jpg", out var readBytes), "Cover bytes load");
        AssertEq(readBytes.Length, 64, "Cover bytes length");
        var stats = cache.GetStats();
        AssertEq(stats.PageCount, 1, "Cache stats pages");
        AssertEq(stats.CoverCount, 1, "Cache stats covers");
        cache.ClearAll();
        AssertEq(cache.GetStats().PageCount, 0, "Cache cleared");
        Console.WriteLine("[PASS] PosterCacheService");
    }
    finally
    {
        try { Directory.Delete(tmpCache, true); } catch { /* ignore */ }
    }
}

// 6. Icons.xaml Geometry & Zero-Emoji & Secret-Hygiene Audit
{
    var desktopDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
    var iconsPath = Path.Combine(desktopDir, "Resources", "Icons.xaml");
    var iconsDoc = XDocument.Load(iconsPath);
    XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    var geomCount = 0;
    foreach (var el in iconsDoc.Descendants().Where(e => e.Name.LocalName == "StreamGeometry"))
    {
        var key = el.Attribute(xNs + "Key")?.Value ?? "(unknown)";
        var geom = Geometry.Parse(el.Value);
        AssertTrue(geom != null, $"Geometry.Parse({key})");
        geomCount++;
    }
    AssertTrue(geomCount >= 20, "All StreamGeometry icons parsed");

    var sourceFiles = Directory.GetFiles(desktopDir, "*.*", SearchOption.AllDirectories)
        .Where(f => (f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) &&
                    !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                    !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
        .ToList();

    foreach (var f in sourceFiles)
    {
        var text = File.ReadAllText(f, Encoding.UTF8);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value >= 0x1F300 && rune.Value <= 0x1FAFF)
            {
                throw new Exception($"Emoji detected in {f}: U+{rune.Value:X}");
            }
        }
    }
    Console.WriteLine($"[PASS] Icons.xaml ({geomCount} vector geometries) & Zero-Emoji audit ({sourceFiles.Count} files)");
}
