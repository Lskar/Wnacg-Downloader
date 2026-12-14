using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace WnacgMangaApp.Models;

public sealed class AppConfig
{
    public string BaseUrl { get; set; } = "https://www.wnacg.com";
    public string ProxyMode { get; set; } = "system"; // "system" | "custom" | "direct"
    public string ProxyUrl { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 20;
    public string Theme { get; set; } = "Light"; // "Light" | "Dark"

    public string DownloadDirectory { get; set; } = "";
    public bool CreateMangaSubfolder { get; set; } = true;
    public List<DownloadLocationPreset> DownloadPresets { get; set; } = new();
    public Dictionary<string, string> MangaDownloadPresetMap { get; set; } = new();

    public string LoginUsername { get; set; } = "";
    public string LoginPasswordProtected { get; set; } = "";

    public bool RiskControlEnabled { get; set; } = true;
    public bool RiskControlRecommendDiskCache { get; set; } = true;
    public bool RiskControlBrowsePacing { get; set; } = true;
    public bool RiskControlDownloadThrottle { get; set; } = true;
    public bool RiskControlCircuitBreaker { get; set; } = true;

    [JsonIgnore]
    public bool EffectiveRecommendDiskCache => RiskControlEnabled && RiskControlRecommendDiskCache;

    [JsonIgnore]
    public bool EffectiveBrowsePacing => RiskControlEnabled && RiskControlBrowsePacing;

    [JsonIgnore]
    public bool EffectiveDownloadThrottle => RiskControlEnabled && RiskControlDownloadThrottle;

    [JsonIgnore]
    public bool EffectiveCircuitBreaker => RiskControlEnabled && RiskControlCircuitBreaker;

    [JsonIgnore]
    public bool AnyRiskControlEnabled =>
        EffectiveRecommendDiskCache ||
        EffectiveBrowsePacing ||
        EffectiveDownloadThrottle ||
        EffectiveCircuitBreaker;

    public int MinBrowseDelayMs { get; set; } = 2500;
    public int MaxBrowseDelayMs { get; set; } = 5000;
    public int MinDownloadDelayMs { get; set; } = 3500;
    public int MaxDownloadDelayMs { get; set; } = 6500;
    public int MaxRequestsPerMinute { get; set; } = 15;
    public int MaxDownloadsPerHour { get; set; } = 80;

    public List<MangaCategoryOption> DiscoveredKoreanCategories { get; set; } = new();
    public List<string> SearchHistory { get; set; } = new();
    public List<FavoriteManga> FavoriteMangas { get; set; } = new();
    public List<string> DownloadedChapterAids { get; set; } = new();
    public List<DateTime> RecentDownloadTimestampsUtc { get; set; } = new();

    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }
    public double? RightPanelRatio { get; set; }

    public AppConfig Clone() => new()
    {
        BaseUrl = BaseUrl,
        ProxyMode = ProxyMode,
        ProxyUrl = ProxyUrl,
        TimeoutSeconds = TimeoutSeconds,
        Theme = Theme,
        DownloadDirectory = DownloadDirectory,
        CreateMangaSubfolder = CreateMangaSubfolder,
        DownloadPresets = DownloadPresets.Select(p => p.Clone()).ToList(),
        MangaDownloadPresetMap = new Dictionary<string, string>(MangaDownloadPresetMap, StringComparer.Ordinal),
        LoginUsername = LoginUsername,
        LoginPasswordProtected = LoginPasswordProtected,
        RiskControlEnabled = RiskControlEnabled,
        RiskControlRecommendDiskCache = RiskControlRecommendDiskCache,
        RiskControlBrowsePacing = RiskControlBrowsePacing,
        RiskControlDownloadThrottle = RiskControlDownloadThrottle,
        RiskControlCircuitBreaker = RiskControlCircuitBreaker,
        MinBrowseDelayMs = MinBrowseDelayMs,
        MaxBrowseDelayMs = MaxBrowseDelayMs,
        MinDownloadDelayMs = MinDownloadDelayMs,
        MaxDownloadDelayMs = MaxDownloadDelayMs,
        MaxRequestsPerMinute = MaxRequestsPerMinute,
        MaxDownloadsPerHour = MaxDownloadsPerHour,
        DiscoveredKoreanCategories = DiscoveredKoreanCategories.Select(c => c.Clone()).ToList(),
        SearchHistory = new List<string>(SearchHistory),
        FavoriteMangas = FavoriteMangas.Select(f => f.Clone()).ToList(),
        DownloadedChapterAids = new List<string>(DownloadedChapterAids),
        RecentDownloadTimestampsUtc = new List<DateTime>(RecentDownloadTimestampsUtc),
        WindowWidth = WindowWidth,
        WindowHeight = WindowHeight,
        WindowLeft = WindowLeft,
        WindowTop = WindowTop,
        WindowMaximized = WindowMaximized,
        RightPanelRatio = RightPanelRatio
    };
}
