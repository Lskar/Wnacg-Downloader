using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using WnacgMangaApp.Models;

namespace WnacgMangaApp.Services;

public sealed class ConfigService
{
    private const long MaxBackupFileBytes = 20L * 1024 * 1024;
    private const int MaxSearchHistoryItems = 30;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions BackupJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    public static readonly (string Label, string Url)[] PresetMirrors =
    {
        ("主站 wnacg.com", "https://www.wnacg.com"),
        ("备用镜像 wn01.cfd", "https://www.wn01.cfd"),
        ("备用镜像 wn01.ru", "https://www.wn01.ru")
    };

    private readonly string _configPath;
    private static readonly object FileLock = new();

    public static string ResolveDataDirectory(string? baseDirectory = null)
    {
        var rawDir = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        var dir = Path.GetFullPath(rawDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fallbackDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WnacgMangaStudio");

        static bool IsUnderFolder(string candidate, string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return false;
            var normRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(candidate, normRoot, StringComparison.OrdinalIgnoreCase) ||
                   candidate.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (IsUnderFolder(dir, progFiles) || IsUnderFolder(dir, progFilesX86))
        {
            Directory.CreateDirectory(fallbackDir);
            return fallbackDir;
        }

        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return dir;
        }
        catch
        {
            Directory.CreateDirectory(fallbackDir);
            return fallbackDir;
        }
    }

    public static string GetDefaultDownloadDirectory()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(userProfile, "Downloads", "WnacgManga");
        return downloads;
    }

    public ConfigService(string? configPath = null)
    {
        _configPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(ResolveDataDirectory(), "config.json")
            : configPath;
    }

    public string ConfigPath => _configPath;

    public static string NormalizeBaseUrl(string? rawUrl)
    {
        var trimmed = (rawUrl ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new ArgumentException("站点地址不能为空");
        }

        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = $"https://{trimmed}";
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"无效的站点地址: {rawUrl}");
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        return $"{uri.Scheme}://{uri.Authority}{path}";
    }

    public static string NormalizeProxyUrl(string? rawProxy)
    {
        var trimmed = (rawProxy ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed)) return "";
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = $"http://{trimmed}";
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException("代理地址无效，请使用 http:// 格式（例如 http://127.0.0.1:7890）");
        }

        return uri.ToString().TrimEnd('/');
    }

    public static string NormalizeDownloadDirectory(string? rawDir)
    {
        var trimmed = (rawDir ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return GetDefaultDownloadDirectory();
        }
        try
        {
            return Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return GetDefaultDownloadDirectory();
        }
    }

    public static string ResolveDownloadTargetDirectory(
        string? mangaTitle,
        string? defaultDownloadDirectory,
        bool createMangaSubfolder,
        string? targetDirectoryOverride = null)
    {
        var baseDir = NormalizeDownloadDirectory(
            string.IsNullOrWhiteSpace(targetDirectoryOverride) ? defaultDownloadDirectory : targetDirectoryOverride);
        var targetDir = baseDir;
        if (createMangaSubfolder && !string.IsNullOrWhiteSpace(mangaTitle))
        {
            var folderName = MangaMetadataParser.SanitizeFileSystemName(mangaTitle, "Manga");
            var leafName = Path.GetFileName(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var normLeaf = MangaMetadataParser.ToSimplifiedChinese(leafName);
            var normFolder = MangaMetadataParser.ToSimplifiedChinese(folderName);
            if (!string.Equals(normLeaf, normFolder, StringComparison.OrdinalIgnoreCase))
            {
                targetDir = Path.Combine(baseDir, folderName);
            }
        }
        return targetDir;
    }

    public AppConfig Load()
    {
        var cfg = new AppConfig();
        try
        {
            if (File.Exists(_configPath))
            {
                var raw = File.ReadAllText(_configPath, Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    var loaded = JsonSerializer.Deserialize<AppConfig>(raw, BackupJsonOptions);
                    if (loaded != null) cfg = loaded;
                }
            }
        }
        catch
        {
            cfg = new AppConfig();
        }

        return SanitizeConfig(cfg, strictUrls: false);
    }

    public AppConfig Save(AppConfig incoming)
    {
        var next = SanitizeConfig(incoming, strictUrls: true);
        var json = JsonSerializer.Serialize(next, JsonOptions);
        WriteTextAtomic(_configPath, json);
        return next;
    }

    private static AppConfig SanitizeConfig(AppConfig incoming, bool strictUrls)
    {
        var baseUrl = strictUrls
            ? NormalizeBaseUrl(incoming.BaseUrl)
            : SafeNormalizeBaseUrl(incoming.BaseUrl);
        var proxyUrl = strictUrls
            ? NormalizeProxyUrl(incoming.ProxyUrl)
            : SafeNormalizeProxyUrl(incoming.ProxyUrl);

        var minBrowse = Math.Clamp(incoming.MinBrowseDelayMs is <= 0 ? 2500 : incoming.MinBrowseDelayMs, 800, 30000);
        var maxBrowse = Math.Clamp(incoming.MaxBrowseDelayMs is <= 0 ? 5000 : incoming.MaxBrowseDelayMs, minBrowse, 60000);
        var minDl = Math.Clamp(incoming.MinDownloadDelayMs is <= 0 ? 3500 : incoming.MinDownloadDelayMs, 1500, 60000);
        var maxDl = Math.Clamp(incoming.MaxDownloadDelayMs is <= 0 ? 6500 : incoming.MaxDownloadDelayMs, minDl, 120000);

        var sanitizedPresets = SanitizeDownloadPresets(incoming.DownloadPresets);
        var validPresetIds = new HashSet<string>(sanitizedPresets.Select(p => p.Id), StringComparer.Ordinal);
        var sanitizedPresetMap = SanitizeMangaPresetMap(incoming.MangaDownloadPresetMap, validPresetIds);

        var next = new AppConfig
        {
            BaseUrl = baseUrl,
            ProxyMode = incoming.ProxyMode is "system" or "custom" or "direct" ? incoming.ProxyMode : "system",
            ProxyUrl = proxyUrl,
            TimeoutSeconds = incoming.TimeoutSeconds is >= 5 and <= 120 ? incoming.TimeoutSeconds : 20,
            Theme = incoming.Theme == "Dark" ? "Dark" : "Light",
            DownloadDirectory = NormalizeDownloadDirectory(incoming.DownloadDirectory),
            CreateMangaSubfolder = incoming.CreateMangaSubfolder,
            DownloadPresets = sanitizedPresets,
            MangaDownloadPresetMap = sanitizedPresetMap,
            LoginUsername = (incoming.LoginUsername ?? "").Trim(),
            LoginPasswordProtected = (incoming.LoginPasswordProtected ?? "").Trim(),
            RiskControlEnabled = incoming.RiskControlEnabled,
            RiskControlRecommendDiskCache = incoming.RiskControlRecommendDiskCache,
            RiskControlBrowsePacing = incoming.RiskControlBrowsePacing,
            RiskControlDownloadThrottle = incoming.RiskControlDownloadThrottle,
            RiskControlCircuitBreaker = incoming.RiskControlCircuitBreaker,
            MinBrowseDelayMs = minBrowse,
            MaxBrowseDelayMs = maxBrowse,
            MinDownloadDelayMs = minDl,
            MaxDownloadDelayMs = maxDl,
            MaxRequestsPerMinute = Math.Clamp(incoming.MaxRequestsPerMinute is <= 0 ? 15 : incoming.MaxRequestsPerMinute, 3, 40),
            MaxDownloadsPerHour = Math.Clamp(incoming.MaxDownloadsPerHour is <= 0 ? 80 : incoming.MaxDownloadsPerHour, 10, 95),
            DiscoveredKoreanCategories = SanitizeCategories(incoming.DiscoveredKoreanCategories),
            SearchHistory = SanitizeSearchHistory(incoming.SearchHistory),
            FavoriteMangas = SanitizeFavorites(incoming.FavoriteMangas),
            DownloadedChapterAids = SanitizeAids(incoming.DownloadedChapterAids),
            RecentDownloadTimestampsUtc = SanitizeRecentDownloadTimestamps(incoming.RecentDownloadTimestampsUtc),
            WindowWidth = incoming.WindowWidth,
            WindowHeight = incoming.WindowHeight,
            WindowLeft = incoming.WindowLeft,
            WindowTop = incoming.WindowTop,
            WindowMaximized = incoming.WindowMaximized,
            RightPanelRatio = incoming.RightPanelRatio
        };
        SanitizeLayout(next);
        return next;
    }

    private static string SafeNormalizeBaseUrl(string? raw)
    {
        try { return NormalizeBaseUrl(raw); }
        catch { return "https://www.wnacg.com"; }
    }

    private static string SafeNormalizeProxyUrl(string? raw)
    {
        try { return NormalizeProxyUrl(raw); }
        catch { return ""; }
    }

    private static List<MangaCategoryOption> SanitizeCategories(List<MangaCategoryOption>? raw)
    {
        var result = new List<MangaCategoryOption>();
        if (raw == null) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in raw)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Id)) continue;
            var id = item.Id.Trim();
            if (!seen.Add(id)) continue;
            result.Add(new MangaCategoryOption
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(item.Name) ? $"韩漫 #{id}" : item.Name.Trim(),
                UrlTemplate = string.IsNullOrWhiteSpace(item.UrlTemplate)
                    ? $"albums-index-page-{{0}}-cate-{id}.html"
                    : item.UrlTemplate.Trim()
            });
        }
        return result;
    }

    private static List<string> SanitizeSearchHistory(List<string>? raw)
    {
        var result = new List<string>();
        if (raw == null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in raw)
        {
            var term = (item ?? "").Trim();
            if (string.IsNullOrEmpty(term)) continue;
            if (!seen.Add(term)) continue;
            result.Add(term);
            if (result.Count >= MaxSearchHistoryItems) break;
        }
        return result;
    }

    private static List<string> SanitizeAids(List<string>? raw)
    {
        var result = new List<string>();
        if (raw == null) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in raw)
        {
            var aid = (item ?? "").Trim();
            if (string.IsNullOrEmpty(aid) || !seen.Add(aid)) continue;
            result.Add(aid);
        }
        return result;
    }

    private static List<DateTime> SanitizeRecentDownloadTimestamps(List<DateTime>? raw)
    {
        if (raw == null || raw.Count == 0) return new List<DateTime>();
        var now = DateTime.UtcNow;
        var cutoff = now.AddMinutes(-60);
        return raw
            .Select(dt => dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime())
            .Where(dt => dt >= cutoff && dtoSafe(dt, now))
            .OrderBy(dt => dt)
            .ToList();

        static bool dtoSafe(DateTime dt, DateTime utcNow) => dt <= utcNow.AddMinutes(5);
    }

    private static List<DownloadLocationPreset> SanitizeDownloadPresets(List<DownloadLocationPreset>? raw)
    {
        var result = new List<DownloadLocationPreset>();
        if (raw == null || raw.Count == 0) return result;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in raw)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Directory)) continue;
            var id = string.IsNullOrWhiteSpace(item.Id) ? Guid.NewGuid().ToString("N")[..12] : item.Id.Trim();
            if (!seenIds.Add(id)) continue;
            result.Add(new DownloadLocationPreset
            {
                Id = id,
                Name = item.Name.Trim(),
                Directory = NormalizeDownloadDirectory(item.Directory),
                CreatedAtUtc = item.CreatedAtUtc == default ? DateTime.UtcNow : item.CreatedAtUtc
            });
        }
        return result;
    }

    private static Dictionary<string, string> SanitizeMangaPresetMap(
        Dictionary<string, string>? raw,
        HashSet<string> validPresetIds)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (raw == null || raw.Count == 0 || validPresetIds.Count == 0) return result;
        foreach (var (key, presetId) in raw)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(presetId)) continue;
            var cleanKey = key.Trim();
            var cleanId = presetId.Trim();
            if (validPresetIds.Contains(cleanId))
            {
                result[cleanKey] = cleanId;
            }
        }
        return result;
    }

    private static List<FavoriteManga> SanitizeFavorites(List<FavoriteManga>? raw)
    {
        var result = new List<FavoriteManga>();
        if (raw == null) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in raw)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Aid)) continue;
            var aid = item.Aid.Trim();
            if (!seen.Add(aid)) continue;
            result.Add(new FavoriteManga
            {
                Aid = aid,
                Title = string.IsNullOrWhiteSpace(item.Title) ? $"漫画 #{aid}" : item.Title.Trim(),
                CoverUrl = (item.CoverUrl ?? "").Trim(),
                PageUrl = (item.PageUrl ?? "").Trim(),
                CategoryName = string.IsNullOrWhiteSpace(item.CategoryName) ? "韩漫" : item.CategoryName.Trim(),
                Author = (item.Author ?? "").Trim(),
                Tags = item.Tags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct().ToList() ?? new List<string>(),
                IsCollection = item.IsCollection,
                IsKoreanManga = item.IsKoreanManga,
                SeriesKey = string.IsNullOrWhiteSpace(item.SeriesKey)
                    ? (item.IsKoreanManga ? MangaMetadataParser.ExtractSeriesKey(item.Title) : "")
                    : item.SeriesKey.Trim(),
                SavedChapters = item.SavedChapters?
                    .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Aid))
                    .Select(c => c.Clone())
                    .ToList() ?? new List<SavedChapterEntry>(),
                UpdateText = (item.UpdateText ?? "").Trim(),
                ReadStatus = MangaCard.NormalizeReadStatus(item.ReadStatus),
                AddedAtUtc = item.AddedAtUtc == default ? DateTime.UtcNow : item.AddedAtUtc
            });
        }
        return result;
    }

    private static double? SanitizePositive(double? val, double min, double max)
    {
        if (!val.HasValue || double.IsNaN(val.Value) || double.IsInfinity(val.Value)) return null;
        return Math.Clamp(val.Value, min, max);
    }

    private static double? SanitizeCoordinate(double? val)
    {
        if (!val.HasValue || double.IsNaN(val.Value) || double.IsInfinity(val.Value)) return null;
        return Math.Clamp(val.Value, -32000, 32000);
    }

    private static void SanitizeLayout(AppConfig cfg)
    {
        cfg.WindowWidth = SanitizePositive(cfg.WindowWidth, 640, 10000);
        cfg.WindowHeight = SanitizePositive(cfg.WindowHeight, 440, 10000);
        cfg.WindowLeft = SanitizeCoordinate(cfg.WindowLeft);
        cfg.WindowTop = SanitizeCoordinate(cfg.WindowTop);
        cfg.RightPanelRatio = SanitizePositive(cfg.RightPanelRatio, 0.18, 0.65);
    }

    private static void WriteTextAtomic(string targetPath, string content)
    {
        var dir = Path.GetDirectoryName(targetPath);
        lock (FileLock)
        {
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmpPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tmpPath, content, new UTF8Encoding(false));
                File.Move(tmpPath, targetPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* ignore */ }
                throw;
            }
        }
    }

    public AppBackupPackage CreateBackupPackage(AppConfig current, string? appVersion = null, bool stripCredentials = true)
    {
        var sanitized = SanitizeConfig(current ?? new AppConfig(), strictUrls: false);
        sanitized.RecentDownloadTimestampsUtc.Clear();
        if (stripCredentials)
        {
            sanitized.LoginPasswordProtected = "";
        }
        return new AppBackupPackage
        {
            Format = AppBackupPackage.FormatId,
            SchemaVersion = AppBackupPackage.CurrentSchemaVersion,
            AppVersion = string.IsNullOrWhiteSpace(appVersion) ? "1.0.0" : appVersion.Trim(),
            ExportedAtUtc = DateTime.UtcNow,
            Data = sanitized
        };
    }

    public AppBackupPackage ExportBackup(string filePath, AppConfig current, string? appVersion = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("备份文件保存路径不能为空");
        }
        var fullPath = Path.GetFullPath(filePath.Trim());
        var package = CreateBackupPackage(current, appVersion, stripCredentials: true);
        var json = JsonSerializer.Serialize(package, BackupJsonOptions);
        WriteTextAtomic(fullPath, json);
        return package;
    }

    public static AppBackupPackage ReadBackupFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new ArgumentException("未找到所选备份文件");
        }

        var info = new FileInfo(filePath);
        if (info.Length <= 0) throw new ArgumentException("所选备份文件为空，无法恢复");
        if (info.Length > MaxBackupFileBytes) throw new ArgumentException("备份文件过大（超过 20 MB）");

        var raw = File.ReadAllText(filePath, Encoding.UTF8);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(raw); }
        catch (JsonException) { throw new ArgumentException("所选文件不是有效的 JSON 格式"); }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("所选文件根节点必须是 JSON 对象");
            }

            static bool TryGetPropIgnoreCase(JsonElement obj, string name, out JsonElement val)
            {
                foreach (var prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        val = prop.Value;
                        return true;
                    }
                }
                val = default;
                return false;
            }

            AppBackupPackage? package = null;
            if (TryGetPropIgnoreCase(doc.RootElement, "Data", out var dataProp) &&
                dataProp.ValueKind == JsonValueKind.Object)
            {
                var hasFormat = TryGetPropIgnoreCase(doc.RootElement, "Format", out var fmtProp) &&
                                fmtProp.ValueKind == JsonValueKind.String &&
                                string.Equals(fmtProp.GetString(), AppBackupPackage.FormatId, StringComparison.OrdinalIgnoreCase);
                var hasSchema = TryGetPropIgnoreCase(doc.RootElement, "SchemaVersion", out _);
                if (hasFormat || hasSchema)
                {
                    package = JsonSerializer.Deserialize<AppBackupPackage>(raw, BackupJsonOptions);
                }
            }

            if (package?.Data == null)
            {
                string[] knownConfigKeys =
                {
                    "BaseUrl", "FavoriteMangas", "SearchHistory", "DownloadDirectory", "ProxyMode", "Theme"
                };
                if (!knownConfigKeys.Any(k => TryGetPropIgnoreCase(doc.RootElement, k, out _)))
                {
                    throw new ArgumentException("所选文件不是有效的韩漫下载助手备份或配置文件");
                }
                var rawCfg = JsonSerializer.Deserialize<AppConfig>(raw, BackupJsonOptions)
                    ?? throw new ArgumentException("配置文件解析失败");
                package = new AppBackupPackage
                {
                    Format = "RawConfig",
                    SchemaVersion = 0,
                    ExportedAtUtc = info.LastWriteTimeUtc,
                    Data = rawCfg
                };
            }

            package.Data = SanitizeConfig(package.Data, strictUrls: false);
            return package;
        }
    }

    public (AppConfig RestoredConfig, int AppliedFavorites, int AppliedHistory, string SafetyBackupPath) RestoreFromBackup(
        AppBackupPackage package,
        AppConfig current,
        bool mergeOnly)
    {
        if (package?.Data == null) throw new ArgumentException("备份数据无效");
        var safeCurrent = current ?? new AppConfig();
        var safetyBackupPath = "";
        try
        {
            var dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir))
            {
                var prePath = Path.Combine(dir, "config.pre-restore.bak.json");
                ExportBackup(prePath, safeCurrent);
                safetyBackupPath = prePath;
            }
        }
        catch
        {
            safetyBackupPath = "";
        }

        if (mergeOnly)
        {
            var next = safeCurrent.Clone();
            var existingFavIds = new HashSet<string>(next.FavoriteMangas.Select(f => f.Aid), StringComparer.Ordinal);
            var addedFavs = 0;
            foreach (var fav in package.Data.FavoriteMangas)
            {
                if (fav == null || string.IsNullOrWhiteSpace(fav.Aid)) continue;
                if (!existingFavIds.Add(fav.Aid.Trim())) continue;
                next.FavoriteMangas.Add(fav.Clone());
                addedFavs++;
            }

            var existingHistory = new HashSet<string>(next.SearchHistory, StringComparer.OrdinalIgnoreCase);
            var addedHistory = 0;
            foreach (var term in package.Data.SearchHistory)
            {
                var trimmed = (term ?? "").Trim();
                if (string.IsNullOrEmpty(trimmed) || next.SearchHistory.Count >= MaxSearchHistoryItems) continue;
                if (!existingHistory.Add(trimmed)) continue;
                next.SearchHistory.Add(trimmed);
                addedHistory++;
            }

            var existingDownloaded = new HashSet<string>(next.DownloadedChapterAids, StringComparer.Ordinal);
            foreach (var aid in package.Data.DownloadedChapterAids)
            {
                if (!string.IsNullOrWhiteSpace(aid) && existingDownloaded.Add(aid.Trim()))
                {
                    next.DownloadedChapterAids.Add(aid.Trim());
                }
            }

            var existingPresetIds = new HashSet<string>(next.DownloadPresets.Select(p => p.Id), StringComparer.Ordinal);
            foreach (var preset in package.Data.DownloadPresets)
            {
                if (preset == null || string.IsNullOrWhiteSpace(preset.Id) || string.IsNullOrWhiteSpace(preset.Name)) continue;
                if (existingPresetIds.Add(preset.Id.Trim()))
                {
                    next.DownloadPresets.Add(preset.Clone());
                }
            }
            foreach (var (mKey, pId) in package.Data.MangaDownloadPresetMap)
            {
                if (!string.IsNullOrWhiteSpace(mKey) && !string.IsNullOrWhiteSpace(pId) &&
                    existingPresetIds.Contains(pId) && !next.MangaDownloadPresetMap.ContainsKey(mKey))
                {
                    next.MangaDownloadPresetMap[mKey] = pId;
                }
            }

            var savedMerged = Save(next);
            return (savedMerged, addedFavs, addedHistory, safetyBackupPath);
        }

        var restored = package.Data.Clone();
        restored.WindowWidth = safeCurrent.WindowWidth;
        restored.WindowHeight = safeCurrent.WindowHeight;
        restored.WindowLeft = safeCurrent.WindowLeft;
        restored.WindowTop = safeCurrent.WindowTop;
        restored.WindowMaximized = safeCurrent.WindowMaximized;
        if (string.IsNullOrWhiteSpace(restored.LoginPasswordProtected))
        {
            restored.LoginPasswordProtected = safeCurrent.LoginPasswordProtected;
            if (string.IsNullOrWhiteSpace(restored.LoginUsername))
            {
                restored.LoginUsername = safeCurrent.LoginUsername;
            }
        }

        var savedFull = Save(restored);
        return (savedFull, savedFull.FavoriteMangas.Count, savedFull.SearchHistory.Count, safetyBackupPath);
    }

    public static int UpdatePendingQueueTargetDirectory(
        IEnumerable<DownloadTaskItem> queue,
        ISet<string> activeDetailAids,
        string? activeParentAid,
        string? activeMangaTitle,
        string newDirectory,
        string newPresetName)
    {
        var normDir = NormalizeDownloadDirectory(newDirectory);
        var activeSeriesKey = string.IsNullOrWhiteSpace(activeMangaTitle)
            ? ""
            : MangaMetadataParser.ExtractSeriesKey(activeMangaTitle);
        var updated = 0;

        foreach (var task in queue)
        {
            if (task == null || task.IsActive || task.Status == "已完成") continue;

            var matched =
                activeDetailAids.Contains(task.Aid) ||
                (!string.IsNullOrEmpty(activeParentAid) && string.Equals(task.ParentAid, activeParentAid, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(activeSeriesKey) &&
                 string.Equals(MangaMetadataParser.ExtractSeriesKey(task.MangaTitle), activeSeriesKey, StringComparison.Ordinal));

            if (!matched) continue;

            task.TargetDirectory = normDir;
            task.PresetName = newPresetName;
            updated++;
        }

        return updated;
    }
}
