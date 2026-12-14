using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using WnacgMangaApp.Models;

namespace WnacgMangaApp.Services;

public sealed class WnacgBrowserService : IDisposable
{
    private AppConfig _config;
    private readonly PosterCacheService _cacheService;
    private readonly SessionLogger _logger;
    private readonly RateLimitGuard _rateGuard;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _coverFetchGate = new(1, 1);
    private readonly SemaphoreSlim _cookieLock = new(1, 1);
    private readonly Random _rng = new();
    private readonly Dictionary<string, (WnacgListPageResult Result, DateTime CachedAtUtc)> _searchCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (WnacgListPageResult Result, DateTime CachedAtUtc)> _sessionCategoryCache = new(StringComparer.Ordinal);

    private BrowserHostWindow? _hostWindow;
    private CoreWebView2? _core;
    private HttpClient? _coverHttpClient;
    private string _coverHttpSig = "";
    private HttpClient? _fastHttpClient;
    private string _fastHttpSig = "";
    private string _cachedCookieHeader = "";
    private DateTime _cookiesRefreshedUtc = DateTime.MinValue;
    private bool _isInitialized;
    private string _activeProxySignature = "";
    private int _lastMainStatusCode = 200;
    private TaskCompletionSource<bool>? _navTcs;
    private TaskCompletionSource<CoreWebView2DownloadOperation>? _downloadStartTcs;
    private DownloadTaskItem? _pendingDownloadTask;
    private DispatcherTimer? _loginPollTimer;
    private Window? _ownerWindow;
    private bool _disposed;

    public WnacgBrowserService(
        AppConfig config,
        PosterCacheService cacheService,
        SessionLogger logger,
        RateLimitGuard rateGuard)
    {
        _config = config;
        _cacheService = cacheService;
        _logger = logger;
        _rateGuard = rateGuard;
        _rateGuard.LoadDownloadHistory(_config.RecentDownloadTimestampsUtc);
        SyncRateLimitFromConfig();
    }

    public bool IsLoggedIn { get; private set; }
    public string LoggedInUsername { get; private set; } = "";
    public RateLimitGuard RateGuard => _rateGuard;
    public SessionLogger Logger => _logger;
    public PosterCacheService CacheService => _cacheService;

    public event Action<string>? CoverCached;
    public event Action<bool, string, List<MangaCategoryOption>>? LoginStateChanged;
    public event Action<string>? ChallengeDetected;

    public void AttachOwnerWindow(Window owner)
    {
        _ownerWindow = owner;
    }

    public void SyncConfig(AppConfig latestConfig)
    {
        if (latestConfig != null)
        {
            _config = latestConfig;
        }
        SyncRateLimitFromConfig();
    }

    public void SyncRateLimitFromConfig()
    {
        _rateGuard.MinBrowseDelayMs = _config.MinBrowseDelayMs;
        _rateGuard.MaxBrowseDelayMs = _config.MaxBrowseDelayMs;
        _rateGuard.MinDownloadDelayMs = _config.MinDownloadDelayMs;
        _rateGuard.MaxDownloadDelayMs = _config.MaxDownloadDelayMs;
        _rateGuard.MaxRequestsPerMinute = _config.MaxRequestsPerMinute;
        _rateGuard.MaxDownloadsPerHour = _config.MaxDownloadsPerHour;
    }

    public void ClearSearchCache()
    {
        lock (_searchCache)
        {
            _searchCache.Clear();
        }
        lock (_sessionCategoryCache)
        {
            _sessionCategoryCache.Clear();
        }
    }

    public void ApplyThemeToHost()
    {
        if (_hostWindow != null)
        {
            var isDark = !string.Equals(_config.Theme, "Light", StringComparison.OrdinalIgnoreCase);
            App.ApplyWindowTitleBarTheme(_hostWindow, isDark);
        }
    }

    private string BuildProxySignature() => $"{_config.ProxyMode}|{_config.ProxyUrl}";

    private async Task EnsureBrowserReadyAsync(CancellationToken ct)
    {
        var sig = BuildProxySignature();
        if (_isInitialized && _core != null && string.Equals(sig, _activeProxySignature, StringComparison.Ordinal))
        {
            return;
        }

        if (_isInitialized && !string.Equals(sig, _activeProxySignature, StringComparison.Ordinal))
        {
            _logger.Log("Browser", $"代理模式变更 ({_activeProxySignature} -> {sig})，正在重建 WebView2 会话...");
            ResetHostWindow();
        }

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (_hostWindow == null)
            {
                _hostWindow = new BrowserHostWindow();
                _hostWindow.AutoFillRequested += async (_, _) => await TryAutoFillLoginFormAsync();
                _hostWindow.GoLoginRequested += async (_, _) => await NavigateDirectAsync($"{_config.BaseUrl.TrimEnd('/')}/users-login.html");
                _hostWindow.OpenDownloadDirRequested += (_, _) => OpenDownloadDirectoryInExplorer();
                _hostWindow.DoneRequested += async (_, _) => await HandleUserDoneInBrowserAsync();
                ApplyThemeToHost();
            }
            _hostWindow.PrepareOffscreenForInit();
        });

        var profileDir = Path.Combine(ConfigService.ResolveDataDirectory(), "webview2-profile");
        Directory.CreateDirectory(profileDir);

        var envOptions = new CoreWebView2EnvironmentOptions();
        if (string.Equals(_config.ProxyMode, "direct", StringComparison.OrdinalIgnoreCase))
        {
            envOptions.AdditionalBrowserArguments = "--no-proxy-server";
        }
        else if (string.Equals(_config.ProxyMode, "custom", StringComparison.OrdinalIgnoreCase) &&
                 !string.IsNullOrWhiteSpace(_config.ProxyUrl))
        {
            envOptions.AdditionalBrowserArguments = $"--proxy-server={_config.ProxyUrl}";
        }

        var env = await CoreWebView2Environment.CreateAsync(null, profileDir, envOptions);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await _hostWindow!.BrowserControl.EnsureCoreWebView2Async(env);
                _core = _hostWindow.BrowserControl.CoreWebView2;

                _core.Settings.AreDefaultContextMenusEnabled = true;
                _core.Settings.IsStatusBarEnabled = false;
                _core.Settings.AreDevToolsEnabled = true;

                _core.NavigationCompleted -= Core_NavigationCompleted;
                _core.NavigationCompleted += Core_NavigationCompleted;
                _core.WebResourceResponseReceived -= Core_WebResourceResponseReceived;
                _core.WebResourceResponseReceived += Core_WebResourceResponseReceived;
                _core.DownloadStarting -= Core_DownloadStarting;
                _core.DownloadStarting += Core_DownloadStarting;
                _core.NewWindowRequested -= Core_NewWindowRequested;
                _core.NewWindowRequested += Core_NewWindowRequested;
                _core.SourceChanged -= Core_SourceChanged;
                _core.SourceChanged += Core_SourceChanged;

                try { await _core.CallDevToolsProtocolMethodAsync("Page.enable", "{}"); } catch { /* ignore */ }

                tcs.TrySetResult(true);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        await tcs.Task.WaitAsync(ct);

        _isInitialized = true;
        _activeProxySignature = sig;
        _logger.Log("Browser", "WebView2 会话初始化完成（持久化 Cookie 已加载）");
    }

    private void ResetHostWindow()
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            _loginPollTimer?.Stop();
            _loginPollTimer = null;
            if (_core != null)
            {
                _core.NavigationCompleted -= Core_NavigationCompleted;
                _core.WebResourceResponseReceived -= Core_WebResourceResponseReceived;
                _core.DownloadStarting -= Core_DownloadStarting;
                _core.NewWindowRequested -= Core_NewWindowRequested;
                _core.SourceChanged -= Core_SourceChanged;
                _core = null;
            }
            _hostWindow?.AllowCloseAndDispose();
            _hostWindow = null;
            _isInitialized = false;
            InvalidateFastCookies();
        });
    }

    private void Core_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        _hostWindow?.UpdateUrlDisplay(_core?.Source);
    }

    private void Core_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        _hostWindow?.UpdateUrlDisplay(_core?.Source);
        _navTcs?.TrySetResult(e.IsSuccess);
    }

    private void Core_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Keep downloads/target="_blank" links inside the controlled WebView2 session
        if (!string.IsNullOrWhiteSpace(e.Uri))
        {
            e.Handled = true;
            _core?.Navigate(e.Uri);
        }
    }

    private async void Core_WebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        try
        {
            if (!e.Request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase)) return;
            var status = e.Response.StatusCode;
            if (status < 200 || status >= 600) return;

            var uri = e.Request.Uri;
            var headers = e.Response.Headers;
            var ct = headers.Contains("Content-Type") ? headers.GetHeader("Content-Type") : "";

            if (ct.Contains("text/html", StringComparison.OrdinalIgnoreCase) &&
                (uri.StartsWith(_config.BaseUrl, StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("wnacg", StringComparison.OrdinalIgnoreCase) ||
                 uri.Contains("wn01", StringComparison.OrdinalIgnoreCase)))
            {
                _lastMainStatusCode = status;
            }
            else if (status == 200 && ct.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                var stream = await e.Response.GetContentAsync();
                if (stream != null)
                {
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms);
                    var bytes = ms.ToArray();
                    if (bytes.Length >= 64)
                    {
                        _cacheService.SaveCoverBytes(uri, bytes);
                        CoverCached?.Invoke(uri);
                    }
                }
            }
        }
        catch
        {
            // Passive capture must never throw or interrupt browsing
        }
    }

    private void Core_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var op = e.DownloadOperation;
        try
        {
            var fileName = Path.GetFileName(e.ResultFilePath);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = $"wnacg-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
            var mangaTitle = _pendingDownloadTask?.MangaTitle ?? "";
            var targetDirOverride = _pendingDownloadTask?.TargetDirectory;
            var dest = PrepareUniqueDownloadPath(mangaTitle, fileName, targetDirOverride);
            e.ResultFilePath = dest;
            e.Handled = true;
            _logger.Log("Download", $"浏览器下载已定向保存 -> {dest}");
        }
        catch (Exception ex)
        {
            _logger.Log("Download", $"下载路径重定向失败: {ex.Message}");
        }

        if (_downloadStartTcs != null && !_downloadStartTcs.Task.IsCompleted)
        {
            _downloadStartTcs.TrySetResult(op);
        }
    }

    public string ResolveDownloadTargetDirectory(string? mangaTitle, string? targetDirectoryOverride = null) =>
        ConfigService.ResolveDownloadTargetDirectory(mangaTitle, _config.DownloadDirectory, _config.CreateMangaSubfolder, targetDirectoryOverride);

    public string PrepareUniqueDownloadPath(string? mangaTitle, string originalFileName, string? targetDirectoryOverride = null)
    {
        var targetDir = ResolveDownloadTargetDirectory(mangaTitle, targetDirectoryOverride);
        Directory.CreateDirectory(targetDir);

        var safeName = MangaMetadataParser.SanitizeFileSystemName(Path.GetFileNameWithoutExtension(originalFileName), "manga");
        var ext = Path.GetExtension(originalFileName);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".zip";

        var candidate = Path.Combine(targetDir, $"{safeName}{ext}");
        var idx = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(targetDir, $"{safeName} ({idx++}){ext}");
        }
        return candidate;
    }

    public void OpenDownloadDirectoryInExplorer(string? directoryOverride = null)
    {
        try
        {
            var raw = string.IsNullOrWhiteSpace(directoryOverride) ? _config.DownloadDirectory : directoryOverride;
            var dir = ConfigService.NormalizeDownloadDirectory(raw);
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch
        {
            // Ignore explorer launch errors
        }
    }

    public async Task ShowBrowserWindowAsync(string badge, string instruction, string? navigateUrl = null)
    {
        await EnsureBrowserReadyAsync(CancellationToken.None);
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            _hostWindow?.ShowInteractive(_ownerWindow, badge, instruction);
        });
        if (!string.IsNullOrWhiteSpace(navigateUrl))
        {
            await NavigateDirectAsync(navigateUrl);
        }
    }

    public async Task OpenLoginPopupAsync(string? usernameOverride = null, string? passwordOverride = null)
    {
        await EnsureBrowserReadyAsync(CancellationToken.None);
        var loginUrl = $"{_config.BaseUrl.TrimEnd('/')}/users-login.html";

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            _hostWindow?.ShowInteractive(
                _ownerWindow,
                "账号登录与滑块验证",
                "已自动填入账号与密码，请您手动完成滑块验证并点击登录；登录成功后将自动返回。");
        });

        await NavigateDirectAsync(loginUrl);
        await Task.Delay(700);
        await TryAutoFillLoginFormAsync(usernameOverride, passwordOverride);
        StartLoginPollTimer();
    }

    private void StartLoginPollTimer()
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            _loginPollTimer?.Stop();
            _loginPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _loginPollTimer.Tick += async (_, _) =>
            {
                if (_core == null || _hostWindow == null || _hostWindow.Opacity < 0.5)
                {
                    _loginPollTimer?.Stop();
                    return;
                }
                try
                {
                    var html = await GetCurrentDomHtmlAsync();
                    var url = await GetCurrentUrlAsync();
                    var (logged, userHint) = WnacgHtmlParser.DetectLoginState(html, url);
                    if (logged)
                    {
                        _loginPollTimer?.Stop();
                        var cats = WnacgHtmlParser.ParseKoreanCategories(html);
                        UpdateLoginState(true, string.IsNullOrWhiteSpace(userHint) ? _config.LoginUsername : userHint, cats);
                        _rateGuard.ResetCircuitBreaker();
                        _hostWindow?.HideToBackground();
                        _logger.Log("Login", $"检测到登录成功 ({LoggedInUsername})，自动收起登录窗口");
                    }
                }
                catch
                {
                    // Ignore transient polling errors while page navigates
                }
            };
            _loginPollTimer.Start();
        });
    }

    private async Task HandleUserDoneInBrowserAsync()
    {
        try
        {
            _loginPollTimer?.Stop();
            if (_core == null) return;
            var html = await GetCurrentDomHtmlAsync();
            var url = await GetCurrentUrlAsync();
            var (logged, userHint) = WnacgHtmlParser.DetectLoginState(html, url);
            var cats = WnacgHtmlParser.ParseKoreanCategories(html);
            if (logged || cats.Count > 0)
            {
                UpdateLoginState(logged || cats.Count > 0, string.IsNullOrWhiteSpace(userHint) ? _config.LoginUsername : userHint, cats);
            }
            _rateGuard.ResetCircuitBreaker();
            _hostWindow?.HideToBackground();
        }
        catch
        {
            _hostWindow?.HideToBackground();
        }
    }

    private void UpdateLoginState(bool loggedIn, string username, List<MangaCategoryOption> discoveredCats)
    {
        IsLoggedIn = loggedIn;
        if (!string.IsNullOrWhiteSpace(username)) LoggedInUsername = username;
        if (discoveredCats.Count > 0)
        {
            _config.DiscoveredKoreanCategories = discoveredCats;
        }
        InvalidateFastCookies();
        LoginStateChanged?.Invoke(IsLoggedIn, LoggedInUsername, discoveredCats);
    }

    public async Task TryAutoFillLoginFormAsync(string? usernameOverride = null, string? passwordOverride = null)
    {
        if (_core == null) return;
        var user = string.IsNullOrWhiteSpace(usernameOverride) ? _config.LoginUsername : usernameOverride.Trim();
        var pass = string.IsNullOrEmpty(passwordOverride)
            ? CredentialProtector.Unprotect(_config.LoginPasswordProtected)
            : passwordOverride;

        if (string.IsNullOrWhiteSpace(user) && string.IsNullOrEmpty(pass)) return;

        var uJson = JsonSerializer.Serialize(user ?? "");
        var pJson = JsonSerializer.Serialize(pass ?? "");

        var js = $@"
(() => {{
  const u = {uJson};
  const p = {pJson};
  const setVal = (el, val) => {{
    if (!el || !val) return false;
    el.focus();
    el.value = val;
    el.dispatchEvent(new Event('input', {{ bubbles: true }}));
    el.dispatchEvent(new Event('change', {{ bubbles: true }}));
    return true;
  }};
  const userEl = document.querySelector('input[name=""login_name""], input[name=""username""], input[type=""text""]');
  const passEl = document.querySelector('input[name=""login_pass""], input[name=""password""], input[type=""password""]');
  const okU = setVal(userEl, u);
  const okP = setVal(passEl, p);
  return okU && okP;
}})();";

        try
        {
            await ExecuteScriptOnUiAsync(js);
            _logger.Log("Login", "已向登录弹窗自动填入账号密码（等待人工滑块验证）");
        }
        catch
        {
            // Ignore script error if user navigated away
        }
    }

    private async Task<string> CallCdpOnUiAsync(string method, string parametersJson)
    {
        if (_core == null) return "";
        var op = Application.Current.Dispatcher.InvokeAsync(() =>
            _core != null ? _core.CallDevToolsProtocolMethodAsync(method, parametersJson) : Task.FromResult(""));
        var innerTask = await op.Task;
        return await innerTask;
    }

    private async Task CaptureMissingCoversViaCdpAsync(IEnumerable<string> coverUrls, CancellationToken ct)
    {
        var missing = coverUrls
            .Where(u => !string.IsNullOrWhiteSpace(u) && !_cacheService.TryReadCoverBytes(u, out _))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (missing.Count == 0 || _core == null) return;

        try
        {
            var treeJson = await CallCdpOnUiAsync("Page.getResourceTree", "{}");
            if (string.IsNullOrWhiteSpace(treeJson)) return;

            using var treeDoc = JsonDocument.Parse(treeJson);
            if (!treeDoc.RootElement.TryGetProperty("frameTree", out var frameTree) ||
                !frameTree.TryGetProperty("frame", out var frameEl) ||
                !frameEl.TryGetProperty("id", out var frameIdEl))
            {
                return;
            }
            var frameId = frameIdEl.GetString();
            if (string.IsNullOrWhiteSpace(frameId)) return;

            var capturedCount = 0;
            foreach (var url in missing)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var reqJson = JsonSerializer.Serialize(new { frameId, url });
                    var resJson = await CallCdpOnUiAsync("Page.getResourceContent", reqJson);
                    if (string.IsNullOrWhiteSpace(resJson)) continue;
                    using var resDoc = JsonDocument.Parse(resJson);
                    if (!resDoc.RootElement.TryGetProperty("content", out var contentEl)) continue;
                    var content = contentEl.GetString();
                    var isBase64 = resDoc.RootElement.TryGetProperty("base64Encoded", out var b64El) && b64El.GetBoolean();
                    if (string.IsNullOrEmpty(content) || !isBase64) continue;

                    var bytes = Convert.FromBase64String(content);
                    if (bytes.Length >= 64)
                    {
                        _cacheService.SaveCoverBytes(url, bytes);
                        CoverCached?.Invoke(url);
                        capturedCount++;
                    }
                }
                catch
                {
                    // Resource may not be in frame tree; fallback HTTP fetcher will handle it
                }
            }
            if (capturedCount > 0)
            {
                _logger.Log("Cover", $"CDP 从浏览器内存提取并缓存 {capturedCount} 张封面（0 额外网络请求）");
            }
        }
        catch
        {
            // Ignore CDP tree parse failures
        }
    }

    public async Task FetchMissingCoversFallbackAsync(IEnumerable<MangaCard> cards, CancellationToken ct)
    {
        var missing = cards
            .Where(c => c != null && !string.IsNullOrWhiteSpace(c.CoverUrl) && !c.HasCoverImage && !_cacheService.TryReadCoverBytes(c.CoverUrl, out _))
            .Select(c => c.CoverUrl)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (missing.Count == 0) return;

        var client = GetOrCreateCoverHttpClient();
        var referer = $"{_config.BaseUrl.TrimEnd('/')}/";

        if (!_config.EffectiveBrowsePacing)
        {
            var fetchedFast = 0;
            using var sem = new SemaphoreSlim(8, 8);
            var tasks = missing.Select(async url =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    if (ct.IsCancellationRequested) return;
                    if (_cacheService.TryReadCoverBytes(url, out _))
                    {
                        CoverCached?.Invoke(url);
                        return;
                    }
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, url);
                        req.Headers.TryAddWithoutValidation("Referer", referer);
                        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
                        if (resp.IsSuccessStatusCode)
                        {
                            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                            if (bytes.Length >= 64)
                            {
                                _cacheService.SaveCoverBytes(url, bytes);
                                CoverCached?.Invoke(url);
                                Interlocked.Increment(ref fetchedFast);
                            }
                        }
                    }
                    catch
                    {
                        // Ignore transient individual cover failure
                    }
                }
                finally
                {
                    sem.Release();
                }
            }).ToList();

            try
            {
                await Task.WhenAll(tasks);
                if (fetchedFast > 0)
                {
                    _logger.Log("Cover", $"极速并发补抓缺失封面 {fetchedFast} 张并落盘缓存");
                }
            }
            catch (OperationCanceledException)
            {
                // Ignore cancellation
            }
            return;
        }

        await _coverFetchGate.WaitAsync(ct);
        try
        {
            var fetched = 0;
            foreach (var url in missing)
            {
                if (ct.IsCancellationRequested) break;
                if (_cacheService.TryReadCoverBytes(url, out _))
                {
                    CoverCached?.Invoke(url);
                    continue;
                }
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("Referer", referer);
                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                        if (bytes.Length >= 64)
                        {
                            _cacheService.SaveCoverBytes(url, bytes);
                            CoverCached?.Invoke(url);
                            fetched++;
                        }
                    }
                }
                catch
                {
                    // Ignore transient individual cover failure
                }

                await Task.Delay(120, ct);
            }
            if (fetched > 0)
            {
                _logger.Log("Cover", $"串行补抓缺失封面 {fetched} 张并永久落盘缓存");
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation
        }
        finally
        {
            _coverFetchGate.Release();
        }
    }

    private HttpClient CreateProxyHttpClient(string acceptHeader, bool useCookies)
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = useCookies
        };
        if (string.Equals(_config.ProxyMode, "direct", StringComparison.OrdinalIgnoreCase))
        {
            handler.UseProxy = false;
        }
        else if (string.Equals(_config.ProxyMode, "custom", StringComparison.OrdinalIgnoreCase) &&
                 !string.IsNullOrWhiteSpace(_config.ProxyUrl))
        {
            handler.UseProxy = true;
            handler.Proxy = new WebProxy(_config.ProxyUrl);
        }
        else
        {
            handler.UseProxy = true;
        }

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", acceptHeader);
        return client;
    }

    private HttpClient GetOrCreateCoverHttpClient()
    {
        var sig = BuildProxySignature();
        if (_coverHttpClient != null && string.Equals(sig, _coverHttpSig, StringComparison.Ordinal))
        {
            return _coverHttpClient;
        }

        _coverHttpClient?.Dispose();
        var client = CreateProxyHttpClient("image/avif,image/webp,image/apng,image/*,*/*;q=0.8", useCookies: true);
        _coverHttpClient = client;
        _coverHttpSig = sig;
        return client;
    }

    private HttpClient GetOrCreateFastHttpClient()
    {
        var sig = BuildProxySignature();
        if (_fastHttpClient != null && string.Equals(sig, _fastHttpSig, StringComparison.Ordinal))
        {
            return _fastHttpClient;
        }

        _fastHttpClient?.Dispose();
        var client = CreateProxyHttpClient("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8", useCookies: false);
        _fastHttpClient = client;
        _fastHttpSig = sig;
        return client;
    }

    private void InvalidateFastCookies()
    {
        _cachedCookieHeader = "";
        _cookiesRefreshedUtc = DateTime.MinValue;
    }

    private async Task<string> GetFastCookieHeaderAsync(CancellationToken ct, bool holdsGate = false)
    {
        if (!string.IsNullOrEmpty(_cachedCookieHeader) &&
            DateTime.UtcNow - _cookiesRefreshedUtc < TimeSpan.FromMinutes(3) &&
            _isInitialized &&
            _core != null)
        {
            return _cachedCookieHeader;
        }

        await _cookieLock.WaitAsync(ct);
        try
        {
            if (!string.IsNullOrEmpty(_cachedCookieHeader) &&
                DateTime.UtcNow - _cookiesRefreshedUtc < TimeSpan.FromMinutes(3) &&
                _isInitialized &&
                _core != null)
            {
                return _cachedCookieHeader;
            }

            if (!_isInitialized || _core == null || !string.Equals(BuildProxySignature(), _activeProxySignature, StringComparison.Ordinal))
            {
                if (holdsGate)
                {
                    await EnsureBrowserReadyAsync(ct);
                }
                else
                {
                    await _gate.WaitAsync(ct);
                    try
                    {
                        await EnsureBrowserReadyAsync(ct);
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }
            }

            if (_core == null) return "";

            var cookieHeader = await Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                if (_core == null) return "";
                var cookies = await _core.CookieManager.GetCookiesAsync(_config.BaseUrl);
                if (cookies == null || cookies.Count == 0) return "";
                return string.Join("; ", cookies
                    .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                    .Select(c => $"{c.Name}={c.Value}"));
            }).Task.Unwrap();

            _cachedCookieHeader = cookieHeader ?? "";
            _cookiesRefreshedUtc = DateTime.UtcNow;
            return _cachedCookieHeader;
        }
        finally
        {
            _cookieLock.Release();
        }
    }

    private async Task<(bool Success, string Html, int StatusCode, string FinalUrl)> TryFetchHtmlFastViaHttpAsync(
        string url,
        CancellationToken ct,
        bool holdsGate = false)
    {
        try
        {
            var cookieHeader = await GetFastCookieHeaderAsync(ct, holdsGate);
            var client = GetOrCreateFastHttpClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Referer", $"{_config.BaseUrl.TrimEnd('/')}/");
            if (!string.IsNullOrEmpty(cookieHeader))
            {
                req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            }

            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
            var status = (int)resp.StatusCode;
            var finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? url;
            var html = await resp.Content.ReadAsStringAsync(ct);

            if (status != 200)
            {
                _logger.Log("FastHttp", $"HTTP {status} 回退内置浏览器: {url}");
                return (false, html, status, finalUrl);
            }

            var challenge = WnacgHtmlParser.DetectBlockOrChallenge(status, finalUrl, html);
            if (challenge.IsBlocked)
            {
                if (string.Equals(challenge.Kind, "login", StringComparison.Ordinal))
                {
                    InvalidateFastCookies();
                }
                _logger.Log("FastHttp", $"拦截状态 ({challenge.Kind}) 回退内置浏览器: {url}");
                return (false, html, status, finalUrl);
            }

            var (logged, userHint) = WnacgHtmlParser.DetectLoginState(html, finalUrl);
            var cats = WnacgHtmlParser.ParseKoreanCategories(html);
            if (logged && !IsLoggedIn)
            {
                UpdateLoginState(true, string.IsNullOrWhiteSpace(userHint) ? _config.LoginUsername : userHint, cats);
            }
            else if (cats.Count > 0 && _config.DiscoveredKoreanCategories.Count == 0)
            {
                _config.DiscoveredKoreanCategories = cats;
            }

            return (true, html, status, finalUrl);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Log("FastHttp", $"极速请求异常回退内置浏览器 ({url}): {ex.Message}");
            return (false, "", 0, url);
        }
    }

    private async Task<string> ExecuteScriptOnUiAsync(string script)
    {
        if (_core == null) return "";
        var op = Application.Current.Dispatcher.InvokeAsync(() =>
            _core != null ? _core.ExecuteScriptAsync(script) : Task.FromResult(""));
        var innerTask = await op.Task;
        return await innerTask;
    }

    private async Task NavigateDirectAsync(string url)
    {
        if (_core == null) return;
        _lastMainStatusCode = 200;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _navTcs = tcs;

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            _core?.Navigate(url);
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(_config.TimeoutSeconds, 8, 60)));
        try
        {
            await tcs.Task.WaitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            _logger.Log("Browser", $"页面加载超时: {url}");
        }
    }

    private async Task<bool> TryHumanClickLinkAsync(string cssSelector, CancellationToken ct)
    {
        if (_core == null) return false;
        var selJson = JsonSerializer.Serialize(cssSelector);
        var js = $@"
(() => {{
  const el = document.querySelector({selJson});
  if (!el) return false;
  el.scrollIntoView({{ behavior: 'smooth', block: 'center' }});
  el.dispatchEvent(new MouseEvent('mouseover', {{ bubbles: true }}));
  setTimeout(() => {{
    el.dispatchEvent(new MouseEvent('mousedown', {{ bubbles: true }}));
    el.dispatchEvent(new MouseEvent('mouseup', {{ bubbles: true }}));
    el.click();
  }}, 260);
  return true;
}})();";

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _navTcs = tcs;
        _lastMainStatusCode = 200;

        var clickedRaw = await ExecuteScriptOnUiAsync(js);

        if (!string.Equals(clickedRaw, "true", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_config.TimeoutSeconds, 8, 45)));
        try
        {
            await tcs.Task.WaitAsync(timeoutCts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<string> GetCurrentDomHtmlAsync()
    {
        if (_core == null) return "";
        var raw = await ExecuteScriptOnUiAsync("document.documentElement.outerHTML");
        if (string.IsNullOrWhiteSpace(raw) || raw == "null") return "";
        try
        {
            return JsonSerializer.Deserialize<string>(raw) ?? "";
        }
        catch
        {
            return raw;
        }
    }

    private async Task<string> GetCurrentUrlAsync()
    {
        if (_core == null) return "";
        string url = "";
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            url = _core?.Source ?? "";
        });
        return url;
    }

    private async Task HumanSettleAsync(int minMs, int maxMs, CancellationToken ct)
    {
        var delay = _rng.Next(minMs, maxMs + 1);
        await Task.Delay(delay, ct);
    }

    private async Task<(string Html, string Url)> NavigateAndInspectAsync(string targetUrl, string? humanClickSelector, bool isDownload, CancellationToken ct)
    {
        await EnsureBrowserReadyAsync(ct);

        if (_config.EffectiveBrowsePacing)
        {
            var waited = await _rateGuard.WaitForNextSlotAsync(isDownload, ct);
            if (waited > 0)
            {
                _logger.Log("RateGuard", $"防风控节奏等待 {waited}ms 后访问 {targetUrl}");
            }
        }
        else
        {
            _rateGuard.RecordRequest();
        }

        var navigated = false;
        if (_config.EffectiveBrowsePacing && !string.IsNullOrWhiteSpace(humanClickSelector))
        {
            navigated = await TryHumanClickLinkAsync(humanClickSelector, ct);
            if (navigated) _logger.Log("Browser", $"模拟人工点击跳转 -> {humanClickSelector}");
        }

        if (!navigated)
        {
            await NavigateDirectAsync(targetUrl);
        }

        if (_config.EffectiveBrowsePacing)
        {
            await HumanSettleAsync(550, 950, ct);
            try
            {
                await ExecuteScriptOnUiAsync("window.scrollTo(0, Math.floor(document.body.scrollHeight * 0.55));");
                await Task.Delay(220, ct);
                await ExecuteScriptOnUiAsync("window.scrollTo(0, document.body.scrollHeight);");
                await Task.Delay(350, ct);
                await ExecuteScriptOnUiAsync("window.scrollTo(0, 0);");
            }
            catch
            {
                // Ignore scroll helper failures
            }
        }
        else
        {
            await Task.Delay(50, ct);
        }
        await StampGalleryBadgesInDomAsync();
        var html = await GetCurrentDomHtmlAsync();
        var currentUrl = await GetCurrentUrlAsync();

        var (logged, userHint) = WnacgHtmlParser.DetectLoginState(html, currentUrl);
        var cats = WnacgHtmlParser.ParseKoreanCategories(html);
        if (logged)
        {
            UpdateLoginState(true, string.IsNullOrWhiteSpace(userHint) ? _config.LoginUsername : userHint, cats);
        }

        var challenge = WnacgHtmlParser.DetectBlockOrChallenge(_lastMainStatusCode, currentUrl, html);
        if (challenge.IsBlocked)
        {
            if (_config.EffectiveCircuitBreaker)
            {
                var cooldown = challenge.Kind == "ratelimit" ? 90 : 45;
                _rateGuard.TripCircuitBreaker(challenge.Message, cooldown);
            }
            _logger.Log("RiskControl", $"拦截触发 [{challenge.Kind}] status={_lastMainStatusCode} htmlLen={html.Length} url={currentUrl}: {challenge.Message}");
            ChallengeDetected?.Invoke(challenge.Message);

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                _hostWindow?.ShowInteractive(
                    _ownerWindow,
                    challenge.Kind == "login" ? "需要登录账号" : "人机验证 / 风控拦截",
                    challenge.Message);
            });
            if (challenge.Kind == "login")
            {
                await TryAutoFillLoginFormAsync();
                StartLoginPollTimer();
            }

            throw new InvalidOperationException(challenge.Message);
        }

        return (html, currentUrl);
    }

    private async Task StampGalleryBadgesInDomAsync()
    {
        if (_core == null) return;
        const string js = @"
(() => {
  const items = document.querySelectorAll('li.gallary_item');
  const cleanContent = (raw) => {
    if (!raw || raw === 'none' || raw === 'normal') return '';
    return raw.replace(/^[""']|[""']$/g, '').trim();
  };
  let count = 0;
  items.forEach(li => {
    const parts = [];
    const seen = new Set();
    const push = (val) => {
      const s = (val || '').replace(/\s+/g, ' ').trim();
      if (s && s.length <= 64 && !seen.has(s)) {
        seen.add(s);
        parts.push(s);
      }
    };
    push(li.className);
    const pic = li.querySelector('.pic_box');
    const targets = pic
      ? [li, pic, ...pic.querySelectorAll('*'), ...li.querySelectorAll('[class*=""cate""], [class*=""badge""], [class*=""tag""]')]
      : [li, ...li.querySelectorAll('*')];
    targets.forEach(el => {
      if (typeof el.className === 'string') push(el.className);
      const before = cleanContent(window.getComputedStyle(el, '::before').content);
      const after = cleanContent(window.getComputedStyle(el, '::after').content);
      if (before) push(before);
      if (after) push(after);
      const href = el.getAttribute && el.getAttribute('href');
      if (href && href.includes('cate-')) push(href);
      const txt = (el.textContent || '').trim();
      if (txt && txt.length <= 24 && (pic && pic.contains(el) || /cate|badge|tag/i.test(el.className || ''))) {
        push(txt);
      }
    });
    li.setAttribute('data-wn-badge', parts.join(' | '));
    count++;
  });

  // Also stamp accurate live pagination metadata onto <html>
  let curPage = 1;
  try {
    const urlStr = window.location.href || '';
    const u = new URL(urlStr);
    const qp = parseInt(u.searchParams.get('p') || u.searchParams.get('page') || '', 10);
    if (!isNaN(qp) && qp >= 1) curPage = qp;
    else {
      const pm = urlStr.match(/(?:albums-index|photos-index)-page-(\d+)|photos-index-aid-\d+-page-(\d+)/i);
      if (pm) curPage = Math.max(1, parseInt(pm[1] || pm[2], 10));
    }
  } catch {}

  const activeEl = document.querySelector('.paginator .thispage, .pagination .active, .pages .current, .thispage');
  if (activeEl) {
    const n = parseInt((activeEl.textContent || '').trim(), 10);
    if (!isNaN(n) && n >= 1) curPage = n;
  }

  let totalPages = curPage;
  let hasNext = false;
  const pageRegex = /(?:[?&](?:p|page)=|albums-index-page-|photos-index-aid-\d+-page-|photos-index-page-)(\d+)/i;
  document.querySelectorAll('a[href]').forEach(a => {
    const href = a.getAttribute('href') || '';
    if (!href || href.startsWith('#') || href.toLowerCase().startsWith('javascript')) return;
    const m = href.match(pageRegex);
    if (m) {
      const p = parseInt(m[1], 10);
      if (!isNaN(p) && p > totalPages) totalPages = p;
    }
    const txt = (a.textContent || '').trim();
    const inPager = !!a.closest('.paginator, .pagination, .pages, .fanye, .bot_toolbar');
    if (inPager && /^(?:後頁|后页|下頁|下一页|next|>|»)$/i.test(txt)) {
      hasNext = true;
    }
  });

  if (totalPages > curPage) hasNext = true;
  document.documentElement.setAttribute('data-wn-cur-page', String(curPage));
  document.documentElement.setAttribute('data-wn-total-pages', String(totalPages));
  document.documentElement.setAttribute('data-wn-has-next', hasNext ? '1' : '0');
  return count;
})();";
        try
        {
            await ExecuteScriptOnUiAsync(js);
        }
        catch
        {
            // Ignore badge inspection failures on non-gallery pages
        }
    }

    public async Task<(bool Ok, bool LoggedIn, string Message)> TestConnectionAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var homeUrl = $"{_config.BaseUrl.TrimEnd('/')}/albums.html";
            var (html, _) = await NavigateAndInspectAsync(homeUrl, null, isDownload: false, ct);
            var (logged, userHint) = WnacgHtmlParser.DetectLoginState(html);
            var cats = WnacgHtmlParser.ParseKoreanCategories(html);
            UpdateLoginState(logged, string.IsNullOrWhiteSpace(userHint) ? _config.LoginUsername : userHint, cats);

            var msg = logged
                ? $"连接成功（已登录：{(string.IsNullOrWhiteSpace(LoggedInUsername) ? "有效会话" : LoggedInUsername)}，发现 {cats.Count} 个韩漫分类）"
                : "连接成功（当前为未登录状态，韩漫分区需登录后查看）";
            _logger.Log("Connect", msg);
            return (true, logged, msg);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(WnacgListPageResult Page, bool FromCache, DateTime CachedAtUtc)> BrowseCategoryPageAsync(
        MangaCategoryOption category,
        int page,
        bool forceRefresh,
        CancellationToken ct)
    {
        var sessionKey = $"{category.Id}|{Math.Max(1, page)}";
        if (_config.EffectiveRecommendDiskCache)
        {
            if (!forceRefresh &&
                _cacheService.TryLoadPage(category.Id, page, _config.BaseUrl, out var cachedCards, out var cachedNext, out var cachedTotal, out var cachedAt))
            {
                _logger.Log("Cache", $"命中本地分页缓存：{category.Name} 第 {page} 页（{cachedCards.Count} 部，0 网络请求）");
                return (new WnacgListPageResult(cachedCards, cachedNext, page, cachedTotal), true, cachedAt);
            }
        }
        else if (!forceRefresh)
        {
            lock (_sessionCategoryCache)
            {
                if (_sessionCategoryCache.TryGetValue(sessionKey, out var memCached))
                {
                    _logger.Log("Cache", $"命中本次会话内存缓存：{category.Name} 第 {page} 页（仅本次运行有效，0 网络请求）");
                    return (memCached.Result, true, memCached.CachedAtUtc);
                }
            }
        }

        if (!_config.EffectiveBrowsePacing)
        {
            var relPathFast = category.BuildPagePath(page);
            var targetUrlFast = $"{_config.BaseUrl.TrimEnd('/')}/{relPathFast.TrimStart('/')}";
            var (fastOk, fastHtml, _, _) = await TryFetchHtmlFastViaHttpAsync(targetUrlFast, ct);
            if (fastOk)
            {
                var parsedFast = WnacgHtmlParser.ParseMangaListPage(fastHtml, _config.BaseUrl, category.Name, assumeKoreanCategory: true);
                if (parsedFast.Cards.Count > 0 || !fastHtml.Contains("gallary_item", StringComparison.OrdinalIgnoreCase))
                {
                    _rateGuard.RecordRequest();
                    if (parsedFast.Cards.Count > 0)
                    {
                        if (_config.EffectiveRecommendDiskCache)
                        {
                            _cacheService.SavePage(category.Id, page, parsedFast.HasNextPage, parsedFast.TotalPages, parsedFast.Cards);
                        }
                        else
                        {
                            lock (_sessionCategoryCache)
                            {
                                _sessionCategoryCache[sessionKey] = (parsedFast, DateTime.UtcNow);
                            }
                        }
                    }
                    _logger.Log("Browse", $"极速加载 {category.Name} 第 {page} 页完成：{parsedFast.Cards.Count} 部 (FastHttp, htmlLen={fastHtml.Length})");
                    return (parsedFast, false, DateTime.UtcNow);
                }
            }
        }

        await _gate.WaitAsync(ct);
        try
        {
            var relPath = category.BuildPagePath(page);
            var targetUrl = $"{_config.BaseUrl.TrimEnd('/')}/{relPath.TrimStart('/')}";
            var clickSel = $"div.paginator a[href*=\"{relPath}\"]";
            var (html, _) = await NavigateAndInspectAsync(targetUrl, clickSel, isDownload: false, ct);
            var parsed = WnacgHtmlParser.ParseMangaListPage(html, _config.BaseUrl, category.Name, assumeKoreanCategory: true);
            await CaptureMissingCoversViaCdpAsync(parsed.Cards.Select(c => c.CoverUrl), ct);
            if (parsed.Cards.Count > 0)
            {
                if (_config.EffectiveRecommendDiskCache)
                {
                    _cacheService.SavePage(category.Id, page, parsed.HasNextPage, parsed.TotalPages, parsed.Cards);
                }
                else
                {
                    lock (_sessionCategoryCache)
                    {
                        _sessionCategoryCache[sessionKey] = (parsed, DateTime.UtcNow);
                    }
                }
            }
            _logger.Log("Browse", $"加载 {category.Name} 第 {page} 页完成：共 {parsed.Cards.Count} 部漫画 (htmlLen={html.Length}, logged={IsLoggedIn})");
            return (parsed, false, DateTime.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WnacgListPageResult> SearchGlobalAsync(string query, string sort, int page, CancellationToken ct)
    {
        var cleanSort = string.IsNullOrWhiteSpace(sort) ? "create_time_DESC" : sort;
        var normPage = Math.Max(1, page);
        var cacheKey = $"{cleanSort}|{query.Trim().ToLowerInvariant()}|{normPage}";
        if (_config.EffectiveBrowsePacing)
        {
            lock (_searchCache)
            {
                if (_searchCache.TryGetValue(cacheKey, out var cached) &&
                    DateTime.UtcNow - cached.CachedAtUtc < TimeSpan.FromMinutes(15))
                {
                    _logger.Log("Cache", $"命中会话搜索缓存：\"{query}\" 第 {normPage}/{cached.Result.TotalPages} 页（0 网络请求）");
                    return cached.Result;
                }
            }
        }

        if (!_config.EffectiveBrowsePacing)
        {
            var targetUrlFast = $"{_config.BaseUrl.TrimEnd('/')}/search/index.php?s={Uri.EscapeDataString(cleanSort)}&q={Uri.EscapeDataString(query.Trim())}&p={normPage}";
            var (fastOk, fastHtml, _, _) = await TryFetchHtmlFastViaHttpAsync(targetUrlFast, ct);
            if (fastOk)
            {
                var parsedFast = WnacgHtmlParser.ParseMangaListPage(fastHtml, _config.BaseUrl, "全站搜索", assumeKoreanCategory: false);
                var hasCateSignal = fastHtml.Contains("cate-", StringComparison.OrdinalIgnoreCase) ||
                                    fastHtml.Contains("cate_", StringComparison.OrdinalIgnoreCase) ||
                                    fastHtml.Contains("韓漫", StringComparison.Ordinal) ||
                                    fastHtml.Contains("韩漫", StringComparison.Ordinal) ||
                                    fastHtml.Contains("同人", StringComparison.Ordinal) ||
                                    fastHtml.Contains("單行", StringComparison.Ordinal);
                if (parsedFast.Cards.Count == 0 || hasCateSignal)
                {
                    _rateGuard.RecordRequest();
                    var kCount = parsedFast.Cards.Count(c => c.IsKoreanManga);
                    var cCount = parsedFast.Cards.Count(c => c.IsCollection);
                    _logger.Log("Search", $"极速全局搜索 \"{query}\" 第 {parsedFast.CurrentPage}/{parsedFast.TotalPages} 页：共 {parsedFast.Cards.Count} 条（韩漫 {kCount} / 合集 {cCount}, FastHttp）");
                    return parsedFast;
                }
                _logger.Log("Search", "FastHttp 搜索结果缺少分类徽章，回退内置浏览器 DOM 识别");
            }
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_config.EffectiveBrowsePacing)
            {
                lock (_searchCache)
                {
                    if (_searchCache.TryGetValue(cacheKey, out var cached) &&
                        DateTime.UtcNow - cached.CachedAtUtc < TimeSpan.FromMinutes(15))
                    {
                        _logger.Log("Cache", $"命中会话搜索缓存：\"{query}\" 第 {normPage}/{cached.Result.TotalPages} 页（0 网络请求）");
                        return cached.Result;
                    }
                }
            }

            var targetUrl = $"{_config.BaseUrl.TrimEnd('/')}/search/index.php?s={Uri.EscapeDataString(cleanSort)}&q={Uri.EscapeDataString(query.Trim())}&p={normPage}";
            var (html, _) = await NavigateAndInspectAsync(targetUrl, null, isDownload: false, ct);
            var parsed = WnacgHtmlParser.ParseMangaListPage(html, _config.BaseUrl, "全站搜索", assumeKoreanCategory: false);
            await CaptureMissingCoversViaCdpAsync(parsed.Cards.Select(c => c.CoverUrl), ct);
            if (parsed.Cards.Count > 0 && _config.EffectiveBrowsePacing)
            {
                lock (_searchCache)
                {
                    _searchCache[cacheKey] = (parsed, DateTime.UtcNow);
                }
            }
            var koreanCount = parsed.Cards.Count(c => c.IsKoreanManga);
            var collCount = parsed.Cards.Count(c => c.IsCollection);
            _logger.Log("Search", $"全局搜索 \"{query}\" 第 {parsed.CurrentPage}/{parsed.TotalPages} 页：共 {parsed.Cards.Count} 条结果（韩漫 {koreanCount} / 合集 {collCount} / next={parsed.HasNextPage}）");
            return parsed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MangaDetail> LoadMangaDetailAsync(string aid, CancellationToken ct)
    {
        var targetUrl = $"{_config.BaseUrl.TrimEnd('/')}/photos-index-aid-{aid}.html";
        if (!_config.EffectiveBrowsePacing)
        {
            var (fastOk, fastHtml, _, _) = await TryFetchHtmlFastViaHttpAsync(targetUrl, ct);
            if (fastOk)
            {
                var detailFast = WnacgHtmlParser.ParseMangaDetail(fastHtml, aid, _config.BaseUrl);
                if (!string.IsNullOrWhiteSpace(detailFast.Title) || detailFast.Items.Count > 0)
                {
                    _rateGuard.RecordRequest();
                    _logger.Log("Detail", $"极速加载漫画详情 AID={aid} 《{detailFast.Title}》：共 {detailFast.Items.Count} 项（章节总页数 {detailFast.TotalChapterPages}, FastHttp）");
                    return detailFast;
                }
            }
        }

        await _gate.WaitAsync(ct);
        try
        {
            var clickSel = $"a[href*=\"photos-index-aid-{aid}.html\"]";
            var (html, _) = await NavigateAndInspectAsync(targetUrl, clickSel, isDownload: false, ct);
            var detail = WnacgHtmlParser.ParseMangaDetail(html, aid, _config.BaseUrl);
            if (!string.IsNullOrWhiteSpace(detail.CoverUrl))
            {
                await CaptureMissingCoversViaCdpAsync(new[] { detail.CoverUrl }, ct);
            }
            _logger.Log("Detail", $"加载漫画详情 AID={aid} 《{detail.Title}》：共 {detail.Items.Count} 个可下载项（章节总页数 {detail.TotalChapterPages}）");
            return detail;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<MangaDownloadItem>> LoadChapterPageAsync(
        string aid,
        string mangaTitle,
        int chapterPage,
        CancellationToken ct,
        string? pageUrlTemplate = null)
    {
        var relPath = !string.IsNullOrWhiteSpace(pageUrlTemplate) && pageUrlTemplate.Contains("{0}", StringComparison.Ordinal)
            ? string.Format(pageUrlTemplate, chapterPage).TrimStart('/')
            : $"photos-index-aid-{aid}-page-{chapterPage}.html";
        var targetUrl = relPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? relPath
            : $"{_config.BaseUrl.TrimEnd('/')}/{relPath}";

        if (!_config.EffectiveBrowsePacing)
        {
            var (fastOk, fastHtml, _, _) = await TryFetchHtmlFastViaHttpAsync(targetUrl, ct);
            if (fastOk)
            {
                var itemsFast = WnacgHtmlParser.ParseChapterItemsFromHtml(fastHtml, aid, mangaTitle, _config.BaseUrl);
                _rateGuard.RecordRequest();
                _logger.Log("Detail", $"极速加载章节第 {chapterPage} 页 (AID={aid})：新增 {itemsFast.Count} 项 (FastHttp)");
                return itemsFast;
            }
        }

        await _gate.WaitAsync(ct);
        try
        {
            var clickHint = relPath.Contains('?') ? relPath : (relPath.Split('/').LastOrDefault() ?? relPath);
            var clickSel = $"a[href*=\"{clickHint}\"]";
            var (html, _) = await NavigateAndInspectAsync(targetUrl, clickSel, isDownload: false, ct);
            var items = WnacgHtmlParser.ParseChapterItemsFromHtml(html, aid, mangaTitle, _config.BaseUrl);
            _logger.Log("Detail", $"按需加载章节第 {chapterPage} 页 (AID={aid})：新增 {items.Count} 项");
            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> DownloadItemViaBrowserAsync(DownloadTaskItem task, CancellationToken ct)
    {
        var downloadPageUrl = string.IsNullOrWhiteSpace(task.DownloadPageUrl)
            ? $"{_config.BaseUrl.TrimEnd('/')}/download-index-aid-{task.Aid}.html"
            : task.DownloadPageUrl;

        if (!_config.EffectiveDownloadThrottle)
        {
            return await DownloadItemFastViaBrowserAsync(task, downloadPageUrl, ct);
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (!_rateGuard.CanStartDownload(out var recentHourly, out var waitMin))
            {
                var limitMsg = $"已达到本小时安全下载上限 ({recentHourly}/{_rateGuard.MaxDownloadsPerHour})，为避免触发网站「同 IP 每小时 100 文件」限制已自动暂停，约 {waitMin} 分钟后恢复（或切换独立 IP 后继续）。";
                _logger.Log("RiskControl", limitMsg);
                ChallengeDetected?.Invoke(limitMsg);
                throw new InvalidOperationException(limitMsg);
            }

            await EnsureBrowserReadyAsync(ct);

            task.Status = "等待防风控节奏...";
            task.IsActive = true;
            var waited = await _rateGuard.WaitForNextSlotAsync(isDownload: true, ct);
            if (waited > 0)
            {
                _logger.Log("Download", $"防风控冷却 {waited}ms 后准备下载 AID={task.Aid}");
            }

            task.Status = "打开下载页...";
            var (html, currentUrl) = await NavigateRawNoRateWaitAsync(downloadPageUrl, ct, fastMode: false);

            var challenge = WnacgHtmlParser.DetectBlockOrChallenge(_lastMainStatusCode, currentUrl, html);
            if (!challenge.IsBlocked)
            {
                challenge = WnacgHtmlParser.DetectDownloadQuotaExceeded(html);
            }
            if (challenge.IsBlocked)
            {
                if (_config.EffectiveCircuitBreaker)
                {
                    var cooldown = challenge.Kind == "ratelimit" ? 300 : 60;
                    _rateGuard.TripCircuitBreaker(challenge.Message, cooldown);
                }
                _logger.Log("RiskControl", $"下载页触发拦截: {challenge.Message}");
                ChallengeDetected?.Invoke(challenge.Message);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _hostWindow?.ShowInteractive(_ownerWindow, "下载验证 / 限流拦截", challenge.Message);
                });
                throw new InvalidOperationException(challenge.Message);
            }

            await HumanSettleAsync(900, 1800, ct);
            ct.ThrowIfCancellationRequested();

            var dlTcs = new TaskCompletionSource<CoreWebView2DownloadOperation>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingDownloadTask = task;
            _downloadStartTcs = dlTcs;

            task.Status = "模拟点击下载按钮...";
            var clicked = await ClickDownloadButtonInDomAsync(fastMode: false);
            if (!clicked)
            {
                _logger.Log("Download", $"未自动定位到下载按钮 (AID={task.Aid})，弹出浏览器供人工确认");
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _hostWindow?.ShowInteractive(
                        _ownerWindow,
                        "请手动点击下载",
                        $"未能自动识别《{task.Title}》的下载按钮，请在下方页面手动点击下载链接（文件将自动保存到您设置的下载目录）。");
                });
            }

            CoreWebView2DownloadOperation op;
            try
            {
                using var waitDlCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitDlCts.CancelAfter(TimeSpan.FromSeconds(clicked ? 20 : 90));
                op = await dlTcs.Task.WaitAsync(waitDlCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("等待浏览器响应下载超时，可能触发页面校验或链接失效");
            }
            finally
            {
                _downloadStartTcs = null;
            }

            var savedPath = await TrackDownloadOperationAsync(op, task, ct);
            _rateGuard.RecordDownloadCompleted();
            _logger.Log("Download", $"浏览器下载完成：{task.Title} -> {savedPath}（本小时累计下载 {_rateGuard.GetRecentHourlyDownloadCount()}/{_rateGuard.MaxDownloadsPerHour}）");
            return savedPath;
        }
        finally
        {
            task.IsActive = false;
            _pendingDownloadTask = null;
            _downloadStartTcs = null;
            _gate.Release();
        }
    }

    private async Task<string> DownloadItemFastViaBrowserAsync(DownloadTaskItem task, string downloadPageUrl, CancellationToken ct)
    {
        task.IsActive = true;
        task.Status = "极速解析下载链接...";
        try
        {
            // Fetch ZIP link outside _gate so queued downloads prepare in parallel.
            var (fastOk, fastHtml, _, fastUrl) = await TryFetchHtmlFastViaHttpAsync(downloadPageUrl, ct);
            var directZipUrl = "";
            if (fastOk)
            {
                var quotaChallenge = WnacgHtmlParser.DetectDownloadQuotaExceeded(fastHtml);
                if (quotaChallenge.IsBlocked)
                {
                    ChallengeDetected?.Invoke(quotaChallenge.Message);
                    throw new InvalidOperationException(quotaChallenge.Message);
                }
                directZipUrl = WnacgHtmlParser.ExtractDirectZipUrl(fastHtml, fastUrl);
            }

            CoreWebView2DownloadOperation? op = null;
            await _gate.WaitAsync(ct);
            try
            {
                await EnsureBrowserReadyAsync(ct);
                _rateGuard.RecordRequest();

                if (!string.IsNullOrWhiteSpace(directZipUrl))
                {
                    var dlTcsDirect = new TaskCompletionSource<CoreWebView2DownloadOperation>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pendingDownloadTask = task;
                    _downloadStartTcs = dlTcsDirect;
                    task.Status = "极速触发浏览器下载...";
                    try
                    {
                        await Application.Current.Dispatcher.InvokeAsync(() => _core?.Navigate(directZipUrl));
                        using var directWaitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        directWaitCts.CancelAfter(TimeSpan.FromSeconds(12));
                        op = await dlTcsDirect.Task.WaitAsync(directWaitCts.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        op = null;
                    }
                    finally
                    {
                        _pendingDownloadTask = null;
                        _downloadStartTcs = null;
                    }
                }

                if (op == null)
                {
                    task.Status = "打开下载页...";
                    var (html, currentUrl) = await NavigateRawNoRateWaitAsync(downloadPageUrl, ct, fastMode: true);
                    var challenge = WnacgHtmlParser.DetectBlockOrChallenge(_lastMainStatusCode, currentUrl, html);
                    if (!challenge.IsBlocked)
                    {
                        challenge = WnacgHtmlParser.DetectDownloadQuotaExceeded(html);
                    }
                    if (challenge.IsBlocked)
                    {
                        _logger.Log("RiskControl", $"下载页触发拦截: {challenge.Message}");
                        ChallengeDetected?.Invoke(challenge.Message);
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            _hostWindow?.ShowInteractive(_ownerWindow, "下载验证 / 限流拦截", challenge.Message);
                        });
                        throw new InvalidOperationException(challenge.Message);
                    }

                    await Task.Delay(50, ct);
                    var dlTcs = new TaskCompletionSource<CoreWebView2DownloadOperation>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pendingDownloadTask = task;
                    _downloadStartTcs = dlTcs;
                    task.Status = "极速点击下载...";
                    try
                    {
                        var clicked = await ClickDownloadButtonInDomAsync(fastMode: true);
                        if (!clicked)
                        {
                            _logger.Log("Download", $"未自动定位到下载按钮 (AID={task.Aid})，弹出浏览器供人工确认");
                            await Application.Current.Dispatcher.InvokeAsync(() =>
                            {
                                _hostWindow?.ShowInteractive(
                                    _ownerWindow,
                                    "请手动点击下载",
                                    $"未能自动识别《{task.Title}》的下载按钮，请在下方页面手动点击下载链接（文件将自动保存到您设置的下载目录）。");
                            });
                        }

                        using var waitDlCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        waitDlCts.CancelAfter(TimeSpan.FromSeconds(clicked ? 20 : 90));
                        op = await dlTcs.Task.WaitAsync(waitDlCts.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new TimeoutException("等待浏览器响应下载超时，可能触发页面校验或链接失效");
                    }
                    finally
                    {
                        _pendingDownloadTask = null;
                        _downloadStartTcs = null;
                    }
                }
            }
            finally
            {
                _pendingDownloadTask = null;
                _downloadStartTcs = null;
                _gate.Release();
            }

            // Track WebView2 download stream outside _gate so concurrent downloads run in parallel.
            var savedPath = await TrackDownloadOperationAsync(op!, task, ct);
            _rateGuard.RecordDownloadCompleted();
            _logger.Log("Download", $"极速浏览器下载完成：{task.Title} -> {savedPath}");
            return savedPath;
        }
        finally
        {
            task.IsActive = false;
        }
    }

    private async Task<(string Html, string Url)> NavigateRawNoRateWaitAsync(string targetUrl, CancellationToken ct, bool fastMode = false)
    {
        await NavigateDirectAsync(targetUrl);
        if (fastMode)
        {
            await Task.Delay(120, ct);
        }
        else
        {
            await HumanSettleAsync(500, 1000, ct);
        }
        return (await GetCurrentDomHtmlAsync(), await GetCurrentUrlAsync());
    }

    private async Task<bool> ClickDownloadButtonInDomAsync(bool fastMode = false)
    {
        if (_core == null) return false;
        var delayMs = fastMode ? 40 : 320;
        var js = $@"
(() => {{
  const candidates = Array.from(document.querySelectorAll('a.down_btn, a[href*="".zip""], a[href*=""down""]'));
  const isBad = (el) => {{
    const href = (el.getAttribute('href') || '').toLowerCase();
    const txt = (el.innerText || '').toLowerCase();
    if (!href || href.startsWith('javascript')) return true;
    if (href.includes('ads') || href.includes('promo') || href.includes('.apk') || href.includes('.exe')) return true;
    if (txt.includes('广告') || txt.includes('廣告') || txt.includes('app')) return true;
    return false;
  }};
  let target = candidates.find(el => !isBad(el) && el.classList.contains('down_btn') && (el.getAttribute('href') || '').toLowerCase().includes('.zip'));
  if (!target) {{
    target = candidates.find(el => !isBad(el) && (el.getAttribute('href') || '').toLowerCase().includes('.zip'));
  }}
  if (!target) {{
    target = candidates.find(el => !isBad(el) && ((el.innerText || '').includes('本地下載') || (el.innerText || '').includes('本地下载') || (el.innerText || '').includes('備用下載') || (el.innerText || '').includes('备用下载')));
  }}
  if (!target) return false;
  target.scrollIntoView({{ behavior: '{(fastMode ? "auto" : "smooth")}', block: 'center' }});
  target.dispatchEvent(new MouseEvent('mouseover', {{ bubbles: true }}));
  setTimeout(() => {{
    target.dispatchEvent(new MouseEvent('mousedown', {{ bubbles: true }}));
    target.dispatchEvent(new MouseEvent('mouseup', {{ bubbles: true }}));
    target.click();
  }}, {delayMs});
  return true;
}})();";

        var raw = await ExecuteScriptOnUiAsync(js);
        return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> TrackDownloadOperationAsync(CoreWebView2DownloadOperation op, DownloadTaskItem task, CancellationToken ct)
    {
        var completionTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finalPath = "";

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var suggestedName = Path.GetFileName(op.ResultFilePath);
            if (string.IsNullOrWhiteSpace(suggestedName))
            {
                suggestedName = $"{MangaMetadataParser.SanitizeFileSystemName(task.Title, task.Aid)}.zip";
            }
            var resolvedTargetDir = ResolveDownloadTargetDirectory(task.MangaTitle, task.TargetDirectory);
            var existingSrcDir = string.IsNullOrWhiteSpace(op.ResultFilePath)
                ? ""
                : (Path.GetDirectoryName(op.ResultFilePath) ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            finalPath = !string.IsNullOrWhiteSpace(op.ResultFilePath) &&
                        string.Equals(existingSrcDir, resolvedTargetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                ? op.ResultFilePath
                : PrepareUniqueDownloadPath(task.MangaTitle, suggestedName, task.TargetDirectory);

            // Note: ResultFilePath in DownloadStarting was already handled if we set it in event;
            // here we attach progress handlers and move file if WebView2 used its default path.
            var initialTarget = op.ResultFilePath;
            task.Status = "浏览器下载中...";

            op.BytesReceivedChanged += (_, _) =>
            {
                task.BytesReceived = op.BytesReceived;
                task.TotalBytes = op.TotalBytesToReceive.HasValue ? (long)op.TotalBytesToReceive.Value : 0;
                if (task.TotalBytes > 0)
                {
                    task.Progress = Math.Clamp(op.BytesReceived * 100.0 / task.TotalBytes, 0, 100);
                    task.SizeDisplay = $"{PosterCacheService.FormatBytes(op.BytesReceived)} / {PosterCacheService.FormatBytes(task.TotalBytes)}";
                }
                else
                {
                    task.SizeDisplay = PosterCacheService.FormatBytes(op.BytesReceived);
                }
            };

            op.StateChanged += (_, _) =>
            {
                if (op.State == CoreWebView2DownloadState.Completed)
                {
                    task.Progress = 100;
                    var src = op.ResultFilePath;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(src) && File.Exists(src) &&
                            !string.Equals(src, finalPath, StringComparison.OrdinalIgnoreCase))
                        {
                            var dir = Path.GetDirectoryName(finalPath);
                            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                            File.Move(src, finalPath, overwrite: true);
                        }
                        else if (!string.IsNullOrWhiteSpace(src))
                        {
                            finalPath = src;
                        }
                    }
                    catch
                    {
                        finalPath = src;
                    }
                    task.LocalSavedPath = finalPath;
                    task.Status = "已完成";
                    task.StatusDetail = finalPath;
                    completionTcs.TrySetResult(finalPath);
                }
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                {
                    task.Status = "已中断";
                    task.StatusDetail = op.InterruptReason.ToString();
                    completionTcs.TrySetException(new IOException($"浏览器下载中断: {op.InterruptReason}"));
                }
            };

            if (op.State == CoreWebView2DownloadState.Completed)
            {
                task.Progress = 100;
                task.LocalSavedPath = initialTarget;
                task.Status = "已完成";
                completionTcs.TrySetResult(initialTarget);
            }
        });

        using var reg = ct.Register(() =>
        {
            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                try { op.Cancel(); } catch { /* ignore */ }
            });
            completionTcs.TrySetCanceled(ct);
        });

        return await completionTcs.Task;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            ResetHostWindow();
            _coverHttpClient?.Dispose();
            _fastHttpClient?.Dispose();
        }
        catch
        {
            // Ignore shutdown disposal errors
        }
        _cookieLock.Dispose();
        _coverFetchGate.Dispose();
        _gate.Dispose();
    }
}
