using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WnacgMangaApp.Models;
using WnacgMangaApp.Services;

namespace WnacgMangaApp;

public partial class MainWindow : Window
{
    private readonly ConfigService _configService = new();
    private AppConfig _config;
    private readonly PosterCacheService _cacheService = new();
    private readonly SessionLogger _logger = new();
    private readonly RateLimitGuard _rateGuard = new();
    private readonly WnacgBrowserService _browserService;

    private readonly ObservableCollection<MangaCard> _recommendCards = new();
    private readonly ObservableCollection<MangaCard> _searchCards = new();
    private readonly ObservableCollection<MangaCard> _favoriteCards = new();
    private readonly ObservableCollection<DownloadTaskItem> _downloadQueue = new();

    private List<MangaCard> _currentRecommendAllCards = new();
    private List<MangaCard> _lastRawSearchCards = new();
    private MangaDetail? _activeDetail;
    private List<MangaDownloadItem> _rawDetailItems = new();
    private List<MangaDownloadItem> _filteredDetailItems = new();
    private readonly ObservableCollection<MangaDownloadItem> _visibleDetailItems = new();

    private List<MangaCategoryOption> _categories = new();
    private MangaCategoryOption _activeCategory;
    private int _recommendPage = 1;
    private bool _recommendHasNext;
    private int _recommendTotalPages = 1;

    private string _currentSearchQuery = "";
    private int _searchPage = 1;
    private bool _searchHasNext;
    private int _searchTotalPages = 1;

    private string _activeRootTab = "recommend"; // "recommend" | "favorites" | "settings"
    private string _currentView = "recommend";    // "recommend" | "favorites" | "settings" | "search" | "detail"
    private string _searchReturnView = "recommend";
    private string _detailReturnView = "recommend";
    private string _selectedFavCategory = "all";
    private bool _favSortByTitle;
    private string _detailTypeFilter = "all";
    private MangaCard? _activeMangaCard;

    private bool _isInitializingUi = true;
    private bool _isUpdatingReadStatusUi;
    private bool _isUpdatingPresetUi;
    private bool _isUpdatingRiskUi;
    private bool _isSwitchingNavTab;
    private bool _uiLoggedIn;
    private CancellationTokenSource? _browseCts;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _detailCts;
    private CancellationTokenSource? _chapterLoadCts;
    private CancellationTokenSource? _downloadCts;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };

    public MainWindow()
    {
        InitializeComponent();

        _config = _configService.Load();
        RestoreWindowLayout();

        _browserService = new WnacgBrowserService(_config, _cacheService, _logger, _rateGuard);
        _browserService.AttachOwnerWindow(this);
        _browserService.CoverCached += OnBrowserCoverCached;
        _browserService.LoginStateChanged += OnBrowserLoginStateChanged;
        _browserService.ChallengeDetected += OnBrowserChallengeDetected;

        RecommendCardsList.ItemsSource = _recommendCards;
        SearchBangumiGrid.ItemsSource = _searchCards;
        FavoritesCardsList.ItemsSource = _favoriteCards;
        FavoritesListItems.ItemsSource = _favoriteCards;
        DetailItemsList.ItemsSource = _visibleDetailItems;
        DownloadQueueList.ItemsSource = _downloadQueue;

        _categories = _config.DiscoveredKoreanCategories.Count > 0
            ? _config.DiscoveredKoreanCategories.Select(c => c.Clone()).ToList()
            : MangaCategoryOption.DefaultKoreanCategories().ToList();
        _activeCategory = _categories[0];

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToastAnimated();
        };

        SourceInitialized += (_, _) => ApplyCurrentTheme();
        Loaded += (_, _) =>
        {
            if (_config.WindowMaximized) WindowState = WindowState.Maximized;
            UpdateWindowChromeState();
            if (MainPageScroller.ViewportHeight > 100)
            {
                RightStickyHost.MaxHeight = Math.Max(320.0, MainPageScroller.ViewportHeight - 16.0);
            }
            UpdateRightStickyPosition();

            RenderCategoryPills();
            RefreshFavoritesCollection();
            UpdateQueueSummary();
            RefreshDetailSavePathUi();
            RenderHistoryList();
            RefreshSettingsDashboard();
            UpdateRateBadgeUi();
            SwitchView("recommend", animate: false);

            if (_config.EffectiveRecommendDiskCache)
            {
                // Load Page 1 from local disk cache at startup (0 network requests)
                TryLoadRecommendFromLocalCacheOnStartup();
            }
            else
            {
                // Persistent disk cache disabled: reload fresh on startup
                _ = LoadRecommendPageAsync(1, forceRefresh: true);
            }
            _isInitializingUi = false;
        };

        Closing += (_, _) => SaveWindowLayout();
        Closed += (_, _) =>
        {
            _browseCts?.Cancel();
            _searchCts?.Cancel();
            _detailCts?.Cancel();
            _chapterLoadCts?.Cancel();
            _downloadCts?.Cancel();
            _browserService.Dispose();
            Application.Current?.Shutdown();
        };
    }

    private void RestoreWindowLayout()
    {
        var maxW = Math.Max(MinWidth, SystemParameters.VirtualScreenWidth);
        var maxH = Math.Max(MinHeight, SystemParameters.VirtualScreenHeight);

        if (_config.WindowWidth.HasValue) Width = Math.Clamp(_config.WindowWidth.Value, MinWidth, maxW);
        if (_config.WindowHeight.HasValue) Height = Math.Clamp(_config.WindowHeight.Value, MinHeight, maxH);

        if (_config.WindowLeft.HasValue && _config.WindowTop.HasValue)
        {
            var left = _config.WindowLeft.Value;
            var top = _config.WindowTop.Value;
            var vLeft = SystemParameters.VirtualScreenLeft;
            var vTop = SystemParameters.VirtualScreenTop;
            var vRight = vLeft + SystemParameters.VirtualScreenWidth;
            var vBottom = vTop + SystemParameters.VirtualScreenHeight;

            if (left + Width >= vLeft + 80 && left <= vRight - 80 &&
                top + 40 >= vTop && top <= vBottom - 60)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
            }
        }

        if (_config.RightPanelRatio.HasValue)
        {
            var rightRatio = Math.Clamp(_config.RightPanelRatio.Value, 0.18, 0.65);
            LeftWorkspaceColumn.Width = new GridLength(1.0 - rightRatio, GridUnitType.Star);
            RightOrganizerColumn.Width = new GridLength(rightRatio, GridUnitType.Star);
        }
    }

    private void CaptureWindowLayout()
    {
        if (!IsLoaded) return;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty && bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            _config.WindowWidth = Math.Round(bounds.Width);
            _config.WindowHeight = Math.Round(bounds.Height);
            _config.WindowLeft = Math.Round(bounds.Left);
            _config.WindowTop = Math.Round(bounds.Top);
        }
        _config.WindowMaximized = WindowState == WindowState.Maximized;

        var totalW = LeftWorkspaceColumn.ActualWidth + RightOrganizerColumn.ActualWidth;
        if (totalW > 100)
        {
            _config.RightPanelRatio = Math.Round(Math.Clamp(RightOrganizerColumn.ActualWidth / totalW, 0.18, 0.65), 4);
        }
    }

    private void SaveWindowLayout()
    {
        try
        {
            CaptureWindowLayout();
            _config = _configService.Save(_config);
        }
        catch
        {
            // Ignore shutdown save errors
        }
    }

    private void ApplyCurrentTheme()
    {
        App.ApplyTheme(_config.Theme);
        var isDark = !string.Equals(_config.Theme, "Light", StringComparison.OrdinalIgnoreCase);
        App.ApplyWindowTitleBarTheme(this, isDark);
        _browserService.ApplyThemeToHost();
        if (SettingsThemeIconPath != null && SettingsThemeLabel != null)
        {
            SettingsThemeIconPath.Data = (Geometry)FindResource(isDark ? "IconMoon" : "IconSun");
            SettingsThemeLabel.Text = isDark ? "深色模式" : "浅色模式";
        }
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        ToastBorder.BeginAnimation(OpacityProperty, null);
        ToastTransform.BeginAnimation(TranslateTransform.YProperty, null);

        ToastBorder.Opacity = 0;
        ToastTransform.Y = 14;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ToastBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        ToastTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });

        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToastAnimated()
    {
        var anim = new DoubleAnimation(ToastBorder.Opacity, 0, TimeSpan.FromMilliseconds(180));
        anim.Completed += (_, _) =>
        {
            if (ToastBorder.Opacity <= 0.05) ToastBorder.Visibility = Visibility.Collapsed;
        };
        ToastBorder.BeginAnimation(OpacityProperty, anim);
    }

    #region Custom Window Chrome & Navigation

    private void NavRailBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource == sender) TryDragMove();
    }

    private void MainContentShell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.GetPosition(MainContentShell).Y > 64) return;
        if (IsInteractiveAncestor(e.OriginalSource as DependencyObject)) return;
        if (e.ClickCount == 2) ToggleMaximize();
        else TryDragMove();
    }

    private static bool IsInteractiveAncestor(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is Button or RadioButton or CheckBox or TextBox or PasswordBox or ComboBox or ScrollBar) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void TryDragMove()
    {
        try { DragMove(); } catch { /* ignore */ }
    }

    private void WinMinBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void WinMaxBtn_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void WinCloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Window_StateChanged(object? sender, EventArgs e) => UpdateWindowChromeState();

    private void UpdateWindowChromeState()
    {
        if (!IsLoaded) return;
        var isMax = WindowState == WindowState.Maximized;
        RootChromeGrid.Margin = isMax ? new Thickness(7) : new Thickness(0);
        MainContentShell.CornerRadius = isMax ? new CornerRadius(0) : new CornerRadius(22, 0, 0, 0);
        WinMaxIconPath.Data = (Geometry)FindResource(isMax ? "IconWinRestore" : "IconWinMaximize");
        WinMaxBtn.ToolTip = isMax ? "还原" : "最大化";
    }

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isSwitchingNavTab) return;
        if (sender is not RadioButton rb) return;
        var target = rb.Uid;
        if (string.IsNullOrWhiteSpace(target)) return;

        _activeRootTab = target;
        if (target == "favorites") RefreshFavoritesCollection();
        else if (target == "settings")
        {
            ShowSettingsSubPanel(null);
            RefreshSettingsDashboard();
        }
        SwitchView(target, animate: true);
    }

    private void NavSearchFab_Click(object sender, RoutedEventArgs e)
    {
        if (_currentView is "recommend" or "favorites" or "settings") _searchReturnView = _currentView;
        RenderHistoryList();
        SwitchView("search", animate: true);
        Dispatcher.BeginInvoke(() =>
        {
            SearchInputBox.Focus();
            SearchInputBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void SearchBackBtn_Click(object sender, RoutedEventArgs e) =>
        SwitchView(string.IsNullOrEmpty(_searchReturnView) ? _activeRootTab : _searchReturnView, animate: true);

    private void BackToSearchBtn_Click(object sender, RoutedEventArgs e) =>
        SwitchView(string.IsNullOrEmpty(_detailReturnView) ? _activeRootTab : _detailReturnView, animate: true);

    private void SwitchView(string viewName, bool animate)
    {
        _currentView = viewName;
        var showRail = viewName is "recommend" or "favorites" or "settings";
        NavRailBorder.Visibility = showRail ? Visibility.Visible : Visibility.Collapsed;

        if (showRail)
        {
            _isSwitchingNavTab = true;
            NavRecommendTab.IsChecked = viewName == "recommend";
            NavFavoritesTab.IsChecked = viewName == "favorites";
            NavSettingsTab.IsChecked = viewName == "settings";
            _isSwitchingNavTab = false;
        }

        var map = new Dictionary<string, (Grid Root, TranslateTransform Transform)>
        {
            ["recommend"] = (RecommendPageRoot, RecommendPageTransform),
            ["search"] = (SearchPageRoot, SearchPageTransform),
            ["detail"] = (DetailPageRoot, DetailPageTransform),
            ["favorites"] = (FavoritesPageRoot, FavoritesPageTransform),
            ["settings"] = (SettingsPageRoot, SettingsPageTransform)
        };

        foreach (var (key, entry) in map)
        {
            if (key == viewName)
            {
                entry.Root.Visibility = Visibility.Visible;
                if (animate)
                {
                    entry.Root.BeginAnimation(OpacityProperty, null);
                    entry.Transform.BeginAnimation(TranslateTransform.YProperty, null);
                    entry.Root.Opacity = 0;
                    entry.Transform.Y = 14;
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    entry.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
                    entry.Transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
                }
                else
                {
                    entry.Root.Opacity = 1;
                    entry.Transform.Y = 0;
                }
            }
            else
            {
                entry.Root.BeginAnimation(OpacityProperty, null);
                entry.Root.Opacity = 0;
                entry.Root.Visibility = Visibility.Collapsed;
            }
        }

        if (viewName == "detail")
        {
            BackToSearchBtnText.Text = _detailReturnView switch
            {
                "search" => "返回搜索",
                "favorites" => "返回收藏",
                _ => "返回推荐"
            };
        }
    }

    private void PageScroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scroller) return;
        Button? fab = scroller == RecommendPageScroller ? RecommendScrollTopBtn
            : scroller == SearchPageScroller ? SearchScrollTopBtn
            : null;
        if (fab == null) return;

        var show = scroller.VerticalOffset > 280;
        if (show && !fab.IsHitTestVisible)
        {
            fab.IsHitTestVisible = true;
            fab.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        }
        else if (!show && fab.IsHitTestVisible)
        {
            fab.IsHitTestVisible = false;
            fab.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)));
        }
    }

    private void RecommendScrollTopBtn_Click(object sender, RoutedEventArgs e) => RecommendPageScroller.ScrollToTop();
    private void SearchScrollTopBtn_Click(object sender, RoutedEventArgs e) => SearchPageScroller.ScrollToTop();

    #endregion

    #region Recommend (Korean Category Browser)

    private void RenderCategoryPills()
    {
        CategoryPillsHost.Children.Clear();
        foreach (var cat in _categories)
        {
            var rb = new RadioButton
            {
                GroupName = "MangaCategoryPick",
                Style = (Style)FindResource("PillTabRadioStyle"),
                Content = cat.Name,
                Tag = cat,
                IsChecked = string.Equals(cat.Id, _activeCategory.Id, StringComparison.Ordinal),
                Margin = new Thickness(0, 0, 6, 4)
            };
            rb.Click += CategoryPill_Click;
            CategoryPillsHost.Children.Add(rb);
        }
    }

    private async void CategoryPill_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        if (sender is not RadioButton rb || rb.Tag is not MangaCategoryOption cat) return;
        _activeCategory = cat;
        _recommendPage = 1;
        await LoadRecommendPageAsync(_recommendPage, forceRefresh: false);
    }

    private void TryLoadRecommendFromLocalCacheOnStartup()
    {
        if (_cacheService.TryLoadPage(_activeCategory.Id, 1, _config.BaseUrl, out var cards, out var hasNext, out var totalPages, out var cachedAt))
        {
            _recommendPage = 1;
            _recommendHasNext = hasNext;
            _recommendTotalPages = totalPages;
            _currentRecommendAllCards = cards;
            SyncCardsWithFavorites(_currentRecommendAllCards);
            BindCachedCovers(_currentRecommendAllCards);
            ApplyRecommendFilter();
            UpdateRecommendPagerUi();
            RecommendCountText.Text = $"{_currentRecommendAllCards.Count} 部 (本地缓存)";
            SetRecommendBanner($"已加载本地缓存（《{_activeCategory.Name}》第 1 页，{cachedAt.ToLocalTime():MM-dd HH:mm}）。", isError: false, showLoginBtn: false);
            TriggerMissingCoversFallback(_currentRecommendAllCards);
        }
        else
        {
            _currentRecommendAllCards.Clear();
            _recommendCards.Clear();
            RecommendEmptyPanel.Visibility = Visibility.Visible;
            RecommendPagerBar.Visibility = Visibility.Collapsed;
            RecommendCountText.Text = "等待操作";
        }
    }

    private async void RecommendLoadPage1Btn_Click(object sender, RoutedEventArgs e)
    {
        _recommendPage = 1;
        await LoadRecommendPageAsync(1, forceRefresh: false);
    }

    private async void RecommendRefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        await LoadRecommendPageAsync(_recommendPage, forceRefresh: true);
    }

    private async Task GoToRecommendPageAsync(int targetPage)
    {
        var maxPage = Math.Max(_recommendPage, Math.Max(_recommendTotalPages, _recommendHasNext ? _recommendPage + 1 : _recommendPage));
        var clamped = Math.Clamp(targetPage, 1, Math.Max(1, maxPage));
        if (clamped == _recommendPage) return;

        _recommendPage = clamped;
        await LoadRecommendPageAsync(_recommendPage, forceRefresh: false);
        RecommendPageScroller.ScrollToTop();
    }

    private async void RecommendPrevPageBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_recommendPage <= 1) return;
        await GoToRecommendPageAsync(_recommendPage - 1);
    }

    private async void RecommendNextPageBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_recommendHasNext) return;
        await GoToRecommendPageAsync(_recommendPage + 1);
    }

    private async void RecommendPageBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int targetPage)
        {
            await GoToRecommendPageAsync(targetPage);
        }
    }

    private async void RecommendJumpPageBtn_Click(object sender, RoutedEventArgs e) =>
        await TryJumpRecommendPageAsync();

    private async void RecommendJumpPageBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await TryJumpRecommendPageAsync();
    }

    private async Task TryJumpRecommendPageAsync()
    {
        if (!int.TryParse((RecommendJumpPageBox.Text ?? "").Trim(), out var targetPage) || targetPage < 1)
        {
            ShowToast("请输入有效的页码数字");
            RecommendJumpPageBox.Focus();
            RecommendJumpPageBox.SelectAll();
            return;
        }

        RecommendJumpPageBox.Text = "";
        await GoToRecommendPageAsync(targetPage);
    }

    private async Task LoadRecommendPageAsync(int page, bool forceRefresh)
    {
        _browseCts?.Cancel();
        _browseCts?.Dispose();
        _browseCts = new CancellationTokenSource();
        var ct = _browseCts.Token;

        RecommendCategoryTitle.Text = _activeCategory.Name;
        RecommendCountText.Text = "加载中...";
        RecommendRefreshBtn.IsEnabled = false;
        RecommendEmptyPanel.Visibility = Visibility.Collapsed;
        if (_config.EffectiveBrowsePacing)
        {
            SetRecommendBanner(
                $"正在按人工节奏加载《{_activeCategory.Name}》第 {page} 页...",
                isError: false,
                showLoginBtn: false);
        }
        else
        {
            // Keep banner hidden in fast mode so loading never shifts the poster grid vertically.
            RecommendStatusBanner.Visibility = Visibility.Collapsed;
        }

        try
        {
            var (result, fromCache, cachedAt) = await _browserService.BrowseCategoryPageAsync(_activeCategory, page, forceRefresh, ct);
            if (ct.IsCancellationRequested) return;

            _recommendPage = result.CurrentPage;
            _recommendHasNext = result.HasNextPage;
            _recommendTotalPages = result.TotalPages;
            _currentRecommendAllCards = result.Cards;
            SyncCardsWithFavorites(_currentRecommendAllCards);
            BindCachedCovers(_currentRecommendAllCards);
            ApplyRecommendFilter();
            UpdateRecommendPagerUi();
            UpdateRateBadgeUi();
            TriggerMissingCoversFallback(_currentRecommendAllCards, ct);

            if (_currentRecommendAllCards.Count == 0)
            {
                RecommendEmptyPanel.Visibility = Visibility.Visible;
                RecommendCountText.Text = "0 部";
                if (_browserService.IsLoggedIn)
                {
                    SetRecommendBanner("当前分类页暂未解析到条目，可点击右上角「内置浏览器」查看页面实际情况或切换其他韩漫子分类。", isError: true, showLoginBtn: false);
                }
                else
                {
                    SetRecommendBanner("当前页未解析到韩漫条目，请确认已在内置浏览器完成登录。", isError: true, showLoginBtn: true);
                }
            }
            else if (fromCache)
            {
                RecommendCountText.Text = _config.EffectiveRecommendDiskCache
                    ? $"{_currentRecommendAllCards.Count} 部 (缓存)"
                    : $"{_currentRecommendAllCards.Count} 部 (会话缓存)";
                if (_config.EffectiveBrowsePacing && _config.EffectiveRecommendDiskCache)
                {
                    SetRecommendBanner(
                        $"当前显示本地缓存（{cachedAt.ToLocalTime():MM-dd HH:mm}），点击右上角可刷新最新内容。",
                        isError: false,
                        showLoginBtn: false);
                }
                else
                {
                    RecommendStatusBanner.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                RecommendCountText.Text = $"{_currentRecommendAllCards.Count} 部";
                RecommendStatusBanner.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore user-cancelled navigation
        }
        catch (Exception ex)
        {
            UpdateRateBadgeUi();
            RecommendCountText.Text = "加载受阻";
            RecommendEmptyPanel.Visibility = _recommendCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SetRecommendBanner(ex.Message, isError: true, showLoginBtn: true);
        }
        finally
        {
            RecommendRefreshBtn.IsEnabled = true;
        }
    }

    private void UpdateRecommendPagerUi()
    {
        if (_currentRecommendAllCards.Count == 0 && _recommendPage == 1)
        {
            RecommendPagerBar.Visibility = Visibility.Collapsed;
            return;
        }
        RecommendPagerBar.Visibility = Visibility.Visible;
        RecommendPrevPageBtn.IsEnabled = _recommendPage > 1;
        RecommendNextPageBtn.IsEnabled = _recommendHasNext;

        var tokens = WnacgHtmlParser.BuildPaginationTokens(_recommendPage, _recommendTotalPages, _recommendHasNext);
        var effectiveTotal = Math.Max(_recommendPage, Math.Max(_recommendTotalPages, _recommendHasNext ? _recommendPage + 1 : _recommendPage));
        RecommendPageNumbersHost.Children.Clear();
        var activeStyle = (Style)FindResource("PrimaryButtonStyle");
        var normalStyle = (Style)FindResource("SecondaryButtonStyle");

        foreach (var token in tokens)
        {
            if (token is int pageNum)
            {
                var btn = new Button
                {
                    Content = pageNum.ToString(),
                    MinWidth = 34,
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(3, 0, 3, 0),
                    Style = pageNum == _recommendPage ? activeStyle : normalStyle,
                    Tag = pageNum,
                    ToolTip = pageNum == _recommendPage ? $"当前第 {pageNum} 页" : $"前往第 {pageNum} 页"
                };
                btn.Click += RecommendPageBtn_Click;
                RecommendPageNumbersHost.Children.Add(btn);
            }
            else
            {
                var ellipsisText = new TextBlock
                {
                    Text = "...",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 6, 0)
                };
                ellipsisText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                RecommendPageNumbersHost.Children.Add(ellipsisText);
            }
        }

        RecommendJumpHost.Visibility = effectiveTotal > 7 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RecommendFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RecommendFilterPlaceholder.Visibility = string.IsNullOrEmpty(RecommendFilterBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyRecommendFilter();
    }

    private void ApplyRecommendFilter()
    {
        var kw = (RecommendFilterBox.Text ?? "").Trim();
        _recommendCards.Clear();
        IEnumerable<MangaCard> source = _currentRecommendAllCards;
        if (!string.IsNullOrEmpty(kw))
        {
            source = source.Where(c => c.Title.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                                       c.InfoText.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }
        foreach (var card in source) _recommendCards.Add(card);
    }

    private void SetRecommendBanner(string message, bool isError, bool showLoginBtn)
    {
        RecommendStatusBanner.Visibility = Visibility.Visible;
        RecommendStatusText.Text = message;
        RecommendStatusActionBtn.Visibility = showLoginBtn ? Visibility.Visible : Visibility.Collapsed;
        RecommendStatusBanner.Background = (Brush)FindResource(isError ? "RoseSoftBrush" : "BgElevatedBrush");
        RecommendStatusBanner.BorderBrush = (Brush)FindResource(isError ? "RoseBrush" : "BorderBrushTheme");
        RecommendStatusIcon.Fill = (Brush)FindResource(isError ? "RoseBrush" : "AccentBrush");
    }

    #endregion

    #region Global Search

    private void SearchInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var empty = string.IsNullOrEmpty(SearchInputBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SearchInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = ExecuteGlobalSearchAsync(SearchInputBox.Text, 1);
        }
    }

    private void SearchBtn_Click(object sender, RoutedEventArgs e) =>
        _ = ExecuteGlobalSearchAsync(SearchInputBox.Text, 1);

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchInputBox.Text = "";
        SearchIdlePanel.Visibility = Visibility.Visible;
        SearchResultsPanel.Visibility = Visibility.Collapsed;
        SearchInputBox.Focus();
    }

    private async void SearchPrevPageBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_searchPage <= 1 || string.IsNullOrWhiteSpace(_currentSearchQuery)) return;
        await ExecuteGlobalSearchAsync(_currentSearchQuery, _searchPage - 1);
        SearchPageScroller.ScrollToTop();
    }

    private async void SearchNextPageBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_searchHasNext || string.IsNullOrWhiteSpace(_currentSearchQuery)) return;
        await ExecuteGlobalSearchAsync(_currentSearchQuery, _searchPage + 1);
        SearchPageScroller.ScrollToTop();
    }

    private async Task ExecuteGlobalSearchAsync(string? rawQuery, int page)
    {
        var query = (rawQuery ?? "").Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            ShowToast("请输入搜索关键词");
            return;
        }

        _currentSearchQuery = query;
        _searchPage = Math.Max(1, page);
        AddToSearchHistory(query);

        SearchIdlePanel.Visibility = Visibility.Collapsed;
        SearchResultsPanel.Visibility = Visibility.Visible;
        SearchEmptyPanel.Visibility = Visibility.Visible;
        SearchEmptyTitle.Text = "正在搜索...";
        SearchEmptyDesc.Text = _config.EffectiveBrowsePacing ? "严格单线程低频访问，请稍候" : "极速模式搜索中，请稍候";
        SearchPagerBar.Visibility = Visibility.Collapsed;
        SearchStatusBanner.Visibility = Visibility.Collapsed;
        _searchCards.Clear();
        SearchResultCountText.Text = _config.EffectiveBrowsePacing
            ? "正在通过内置浏览器按低频节奏全局搜索..."
            : "正在极速全局搜索...";

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        var sortTag = (SearchSortCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "create_time_DESC";

        try
        {
            SearchBtn.IsEnabled = false;
            var res = await _browserService.SearchGlobalAsync(query, sortTag, _searchPage, ct);
            if (ct.IsCancellationRequested) return;

            _searchPage = res.CurrentPage;
            _searchHasNext = res.HasNextPage;
            _searchTotalPages = res.TotalPages;
            _lastRawSearchCards = res.Cards;
            var dedupedSearchCards = MangaMetadataParser.DeduplicateSearchKoreanCards(res.Cards);
            SyncCardsWithFavorites(dedupedSearchCards);
            BindCachedCovers(dedupedSearchCards);

            foreach (var card in dedupedSearchCards) _searchCards.Add(card);
            SearchEmptyPanel.Visibility = _searchCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_searchCards.Count == 0)
            {
                SearchEmptyTitle.Text = "未找到匹配的漫画";
                SearchEmptyDesc.Text = "可尝试更换关键词或检查是否已在内置浏览器中登录";
            }

            SearchResultCountText.Text = dedupedSearchCards.Count == res.Cards.Count
                ? $"关键词「{query}」第 {_searchPage} 页 · {dedupedSearchCards.Count} 部结果"
                : $"关键词「{query}」第 {_searchPage} 页 · 去重后 {dedupedSearchCards.Count} 项（原 {res.Cards.Count} 条）";
            SearchPagerBar.Visibility = res.Cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SearchPrevPageBtn.IsEnabled = _searchPage > 1;
            SearchNextPageBtn.IsEnabled = _searchHasNext;
            SearchPageNumText.Text = _searchTotalPages > 1
                ? $"第 {_searchPage} / {_searchTotalPages} 页"
                : $"第 {_searchPage} 页";
            UpdateRateBadgeUi();
            TriggerMissingCoversFallback(dedupedSearchCards, ct);
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        catch (Exception ex)
        {
            UpdateRateBadgeUi();
            SearchEmptyPanel.Visibility = Visibility.Collapsed;
            SearchStatusBanner.Visibility = Visibility.Visible;
            SearchStatusText.Text = ex.Message;
            SearchStatusBanner.Background = (Brush)FindResource("RoseSoftBrush");
            SearchStatusBanner.BorderBrush = (Brush)FindResource("RoseBrush");
            SearchResultCountText.Text = "搜索受阻";
        }
        finally
        {
            SearchBtn.IsEnabled = true;
        }
    }

    private void AddToSearchHistory(string query)
    {
        _config.SearchHistory.RemoveAll(s => string.Equals(s, query, StringComparison.OrdinalIgnoreCase));
        _config.SearchHistory.Insert(0, query);
        if (_config.SearchHistory.Count > 30) _config.SearchHistory.RemoveRange(30, _config.SearchHistory.Count - 30);
        _config = _configService.Save(_config);
        RenderHistoryList();
        RefreshSettingsDashboard();
    }

    private void RenderHistoryList()
    {
        HistoryListHost.Children.Clear();
        var hasHistory = _config.SearchHistory.Count > 0;
        ClearHistoryBtn.Visibility = hasHistory ? Visibility.Visible : Visibility.Collapsed;
        NoHistoryText.Visibility = hasHistory ? Visibility.Collapsed : Visibility.Visible;

        foreach (var term in _config.SearchHistory)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var clickBtn = new Button
            {
                Style = (Style)FindResource("SecondaryButtonStyle"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 7, 10, 7),
                Content = term,
                Tag = term
            };
            clickBtn.Click += (_, _) =>
            {
                SearchInputBox.Text = term;
                _ = ExecuteGlobalSearchAsync(term, 1);
            };
            Grid.SetColumn(clickBtn, 0);

            var delBtn = new Button
            {
                Style = (Style)FindResource("IconCircleButtonStyle"),
                Width = 30,
                Height = 30,
                ToolTip = "删除该条记录",
                Content = new System.Windows.Shapes.Path
                {
                    Data = (Geometry)FindResource("IconClose"),
                    Fill = (Brush)FindResource("TextMutedBrush"),
                    Stretch = Stretch.Uniform,
                    Width = 10,
                    Height = 10
                }
            };
            delBtn.Click += (_, _) =>
            {
                _config.SearchHistory.RemoveAll(s => string.Equals(s, term, StringComparison.OrdinalIgnoreCase));
                _config = _configService.Save(_config);
                RenderHistoryList();
                RefreshSettingsDashboard();
            };
            Grid.SetColumn(delBtn, 1);

            row.Children.Add(clickBtn);
            row.Children.Add(delBtn);
            HistoryListHost.Children.Add(row);
        }
    }

    private void ClearHistoryBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.SearchHistory.Clear();
        _config = _configService.Save(_config);
        RenderHistoryList();
        RefreshSettingsDashboard();
        ShowToast("已清空搜索记录");
    }

    #endregion

    #region Poster Cover Binding & Detail Page

    private void BindCachedCovers(IEnumerable<MangaCard> cards)
    {
        foreach (var card in cards)
        {
            if (string.IsNullOrWhiteSpace(card.CoverUrl)) continue;
            if (_cacheService.TryReadCoverBytes(card.CoverUrl, out var bytes))
            {
                SetCardCoverFromBytes(card, bytes);
            }
        }
    }

    private void TriggerMissingCoversFallback(IEnumerable<MangaCard> cards, CancellationToken ct = default)
    {
        var missing = cards.Where(c => !c.HasCoverImage && !string.IsNullOrWhiteSpace(c.CoverUrl)).ToList();
        if (missing.Count > 0)
        {
            _ = _browserService.FetchMissingCoversFallbackAsync(missing, ct);
        }
    }

    private void OnBrowserCoverCached(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        var key = PosterCacheService.BuildCoverCacheKey(url);
        if (string.IsNullOrEmpty(key)) return;
        if (!_cacheService.TryReadCoverBytes(url, out var bytes)) return;

        Dispatcher.BeginInvoke(() =>
        {
            foreach (var card in _recommendCards.Concat(_searchCards).Concat(_favoriteCards))
            {
                if (!card.HasCoverImage && string.Equals(PosterCacheService.BuildCoverCacheKey(card.CoverUrl), key, StringComparison.Ordinal))
                {
                    SetCardCoverFromBytes(card, bytes);
                }
            }
            if (_activeMangaCard != null && !_activeMangaCard.HasCoverImage &&
                string.Equals(PosterCacheService.BuildCoverCacheKey(_activeMangaCard.CoverUrl), key, StringComparison.Ordinal))
            {
                SetCardCoverFromBytes(_activeMangaCard, bytes);
                DetailCoverImage.Source = _activeMangaCard.CoverImage;
            }
        }, DispatcherPriority.Background);
    }

    private static void SetCardCoverFromBytes(MangaCard card, byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 360;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            card.CoverImage = bmp;
            card.IsCoverLoading = false;
        }
        catch
        {
            card.IsCoverLoading = false;
        }
    }

    private async void PosterCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not MangaCard card) return;
        await OpenMangaDetailAsync(card);
    }

    private async Task OpenMangaDetailAsync(MangaCard card)
    {
        if (_currentView != "detail") _detailReturnView = _currentView;
        _activeMangaCard = card;
        _activeDetail = null;
        _rawDetailItems.Clear();
        _filteredDetailItems.Clear();
        _visibleDetailItems.Clear();

        var isFromRecommendSingle = _detailReturnView == "recommend" && !card.IsCollection;
        var isFromSearchCollection = _detailReturnView == "search" && card.IsCollection;
        var useGlobalSearchEpisodes = card.IsKoreanManga && !isFromRecommendSingle && !isFromSearchCollection;
        var baseRawTitle = string.IsNullOrWhiteSpace(card.RawTitle) ? card.Title : card.RawTitle;
        var initialSeriesTitle = useGlobalSearchEpisodes
            ? MangaMetadataParser.ExtractSeriesDisplayTitle(baseRawTitle)
            : card.Title;
        if (string.IsNullOrWhiteSpace(initialSeriesTitle)) initialSeriesTitle = card.Title;

        DetailTitleText.Text = initialSeriesTitle;
        DetailSubText.Text = useGlobalSearchEpisodes
            ? (_config.EffectiveBrowsePacing
                ? "正在从全站全局搜索查找并整合单集..."
                : "极速模式：正在全站搜索并整合单集...")
            : (isFromSearchCollection
                ? "正在读取合集原页章节列表与分页..."
                : (_config.EffectiveBrowsePacing
                    ? "正在模拟浏览并获取章节/合集下载列表..."
                    : "极速模式：正在获取章节下载列表..."));
        DetailCoverImage.Source = card.CoverImage;
        ChapterPagesBar.Visibility = Visibility.Collapsed;
        StatusBanner.Visibility = Visibility.Collapsed;
        EmptyStatePanel.Visibility = Visibility.Visible;
        EmptyTitleText.Text = useGlobalSearchEpisodes ? "正在全站扫描匹配单集..." : "正在获取漫画详情...";
        EmptyDescText.Text = _config.EffectiveBrowsePacing ? "严格单线程控频加载，请稍候" : "极速模式加载中，请稍候";
        RefreshDetailSavePathUi();
        UpdateDetailFavoriteButtonUi();
        SwitchView("detail", animate: true);

        _detailCts?.Cancel();
        _detailCts?.Dispose();
        _detailCts = new CancellationTokenSource();
        var ct = _detailCts.Token;

        try
        {
            var downloadedSet = new HashSet<string>(_config.DownloadedChapterAids, StringComparer.Ordinal);
            var cleanBase = _config.BaseUrl.TrimEnd('/');

            if (useGlobalSearchEpisodes)
            {
                var seriesDisplayTitle = initialSeriesTitle;
                var searchQuery = MangaMetadataParser.ExtractSearchQueryTitle(baseRawTitle);
                if (string.IsNullOrWhiteSpace(searchQuery)) searchQuery = seriesDisplayTitle;

                var targetSeriesKey = MangaMetadataParser.ExtractSeriesKey(baseRawTitle);
                if (string.IsNullOrWhiteSpace(targetSeriesKey))
                {
                    targetSeriesKey = MangaMetadataParser.ExtractSeriesKey(searchQuery);
                }
                if (string.IsNullOrWhiteSpace(targetSeriesKey) && !string.IsNullOrWhiteSpace(card.SeriesKey))
                {
                    targetSeriesKey = MangaMetadataParser.ToSimplifiedChinese(card.SeriesKey).ToLowerInvariant();
                }

                List<MangaCard> pageCards;
                bool searchHasNext;
                int searchCurrentPage;
                int searchTotalPages;

                var canReuseExistingSearchPage1 =
                    _detailReturnView == "search" &&
                    _searchPage == 1 &&
                    _lastRawSearchCards.Count > 0 &&
                    !string.IsNullOrWhiteSpace(_currentSearchQuery) &&
                    !string.IsNullOrWhiteSpace(targetSeriesKey) &&
                    string.Equals(MangaMetadataParser.ExtractSeriesKey(_currentSearchQuery), targetSeriesKey, StringComparison.Ordinal);

                if (canReuseExistingSearchPage1)
                {
                    pageCards = _lastRawSearchCards;
                    searchHasNext = _searchHasNext;
                    searchCurrentPage = _searchPage;
                    searchTotalPages = _searchTotalPages;
                }
                else
                {
                    var searchResult = await _browserService.SearchGlobalAsync(searchQuery, "create_time_DESC", 1, ct);
                    if (ct.IsCancellationRequested) return;
                    pageCards = searchResult.Cards;
                    searchHasNext = searchResult.HasNextPage;
                    searchCurrentPage = searchResult.CurrentPage;
                    searchTotalPages = searchResult.TotalPages;
                }

                var searchItems = MangaMetadataParser.FilterMatchingKoreanSingleEpisodes(
                    pageCards,
                    targetSeriesKey,
                    seriesDisplayTitle,
                    card.Aid,
                    cleanBase);

                // Merge any cached sibling single cards or offline favorite chapter snapshots (never fabricated collections)
                var existingAids = new HashSet<string>(searchItems.Select(i => i.Aid), StringComparer.Ordinal);
                var nextOrder = searchItems.Count;
                foreach (var sib in card.MergedSiblings)
                {
                    if (sib == null || sib.IsCollection || !existingAids.Add(sib.Aid)) continue;
                    var sibTitle = string.IsNullOrWhiteSpace(sib.RawTitle) ? sib.Title : sib.RawTitle;
                    searchItems.Add(new MangaDownloadItem
                    {
                        Aid = sib.Aid,
                        ParentAid = card.Aid,
                        MangaTitle = seriesDisplayTitle,
                        Title = sibTitle,
                        ItemType = MangaMetadataParser.ClassifyItemType(sibTitle),
                        ChapterNumber = MangaMetadataParser.ExtractChapterNumber(sibTitle),
                        UploadDate = MangaMetadataParser.ExtractUploadDate(sib.InfoText),
                        DownloadPageUrl = $"{cleanBase}/download-index-aid-{sib.Aid}.html",
                        DetailPageUrl = $"{cleanBase}/photos-index-aid-{sib.Aid}.html",
                        OriginalOrder = nextOrder++
                    });
                }

                foreach (var savedCh in card.SavedChapters)
                {
                    if (savedCh == null || string.IsNullOrWhiteSpace(savedCh.Aid) || !existingAids.Add(savedCh.Aid)) continue;
                    searchItems.Add(new MangaDownloadItem
                    {
                        Aid = savedCh.Aid,
                        ParentAid = card.Aid,
                        MangaTitle = seriesDisplayTitle,
                        Title = savedCh.Title,
                        ItemType = MangaMetadataParser.ClassifyItemType(savedCh.Title),
                        ChapterNumber = MangaMetadataParser.ExtractChapterNumber(savedCh.Title),
                        UploadDate = savedCh.UploadDate,
                        DownloadPageUrl = string.IsNullOrWhiteSpace(savedCh.DownloadPageUrl)
                            ? $"{cleanBase}/download-index-aid-{savedCh.Aid}.html"
                            : savedCh.DownloadPageUrl,
                        DetailPageUrl = $"{cleanBase}/photos-index-aid-{savedCh.Aid}.html",
                        OriginalOrder = nextOrder++
                    });
                }

                if (searchItems.Count > 0)
                {
                    _activeDetail = new MangaDetail
                    {
                        Aid = card.Aid,
                        Title = seriesDisplayTitle,
                        CoverUrl = card.CoverUrl,
                        Author = card.Author,
                        Category = "韩漫 · 全局搜索单集整合",
                        StatusText = searchHasNext ? $"第 {searchCurrentPage}/{Math.Max(searchCurrentPage, searchTotalPages)} 页" : "全部已扫描",
                        IsCollection = false,
                        IsSearchEpisodeMode = true,
                        SearchQuery = searchQuery,
                        TargetSeriesKey = targetSeriesKey,
                        HasNextSearchPage = searchHasNext,
                        TotalChapterPages = Math.Max(searchCurrentPage, searchTotalPages),
                        LoadedChapterPages = searchCurrentPage,
                        Items = searchItems
                    };

                    DetailTitleText.Text = seriesDisplayTitle;
                    DetailSubText.Text = searchHasNext
                        ? $"韩漫 · 全局搜索单集整合 · 共 {searchItems.Count} 个单集（已扫描第 {searchCurrentPage}/{Math.Max(searchCurrentPage, searchTotalPages)} 页，可继续加载下一页）"
                        : $"韩漫 · 全局搜索单集整合 · 共 {searchItems.Count} 个可下载单集";

                    foreach (var item in searchItems)
                    {
                        item.IsDownloaded = downloadedSet.Contains(item.Aid);
                        item.IsChecked = false;
                    }

                    _rawDetailItems = searchItems;
                    UpdateChapterPagesBarUi();
                    ApplyDetailFiltersAndSort();
                    UpdateRateBadgeUi();

                    if (!_config.EffectiveBrowsePacing &&
                        (_activeDetail.HasNextSearchPage || _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages))
                    {
                        await ScanRemainingDetailPagesAsync(maxPages: 20, isFastMode: true, existingCt: ct);
                    }
                    return;
                }

                // Fallback to direct page load when global search finds zero standalone single episodes
                DetailSubText.Text = "全局搜索暂未匹配到单集，正在回退读取原页面条目...";
            }

            var detail = await _browserService.LoadMangaDetailAsync(card.Aid, ct);
            if (ct.IsCancellationRequested) return;

            _activeDetail = detail;
            var isMergedKoreanEpisodes = card.IsKoreanManga && !card.IsCollection &&
                                         (card.MergedSiblings.Count > 1 || card.SavedChapters.Count > 1);
            if (!string.IsNullOrWhiteSpace(detail.Title))
            {
                if (isMergedKoreanEpisodes)
                {
                    var cleanSeriesName = MangaMetadataParser.ExtractSeriesDisplayTitle(detail.Title);
                    DetailTitleText.Text = string.IsNullOrWhiteSpace(cleanSeriesName) ? detail.Title : cleanSeriesName;
                }
                else
                {
                    DetailTitleText.Text = detail.Title;
                    if (!card.IsCollection) card.Title = detail.Title;
                }
            }
            if (!string.IsNullOrWhiteSpace(detail.CoverUrl))
            {
                card.CoverUrl = detail.CoverUrl;
                if (_cacheService.TryReadCoverBytes(detail.CoverUrl, out var bytes))
                {
                    SetCardCoverFromBytes(card, bytes);
                    DetailCoverImage.Source = card.CoverImage;
                }
            }

            var subParts = new List<string>();
            if (detail.IsCollection) subParts.Add("合集原页章节");
            if (!string.IsNullOrWhiteSpace(detail.Category)) subParts.Add(detail.Category);
            if (!string.IsNullOrWhiteSpace(detail.Author)) subParts.Add($"作者: {detail.Author}");
            if (!string.IsNullOrWhiteSpace(detail.StatusText)) subParts.Add(detail.StatusText);
            if (useGlobalSearchEpisodes) subParts.Add("全局搜索未发现单集，已显示原页条目");
            subParts.Add(detail.TotalChapterPages > 1
                ? $"已加载第 {detail.LoadedChapterPages}/{detail.TotalChapterPages} 页 · 共 {detail.Items.Count} 项"
                : $"共 {detail.Items.Count} 个可下载项");
            DetailSubText.Text = string.Join(" · ", subParts);

            if (card.IsKoreanManga && !card.IsCollection && !detail.IsCollection &&
                (card.MergedSiblings.Count > 1 || card.SavedChapters.Count > 1))
            {
                var seriesDisplayTitle = DetailTitleText.Text;
                var existingAids = new HashSet<string>(detail.Items.Select(i => i.Aid), StringComparer.Ordinal);
                var order = detail.Items.Count;

                foreach (var item in detail.Items)
                {
                    item.MangaTitle = seriesDisplayTitle;
                }

                foreach (var sib in card.MergedSiblings)
                {
                    if (!existingAids.Add(sib.Aid)) continue;
                    var sibTitle = string.IsNullOrWhiteSpace(sib.RawTitle) ? sib.Title : sib.RawTitle;
                    detail.Items.Add(new MangaDownloadItem
                    {
                        Aid = sib.Aid,
                        ParentAid = card.Aid,
                        MangaTitle = seriesDisplayTitle,
                        Title = sibTitle,
                        ItemType = MangaMetadataParser.ClassifyItemType(sibTitle),
                        ChapterNumber = MangaMetadataParser.ExtractChapterNumber(sibTitle),
                        UploadDate = MangaMetadataParser.ExtractUploadDate(sib.InfoText),
                        DownloadPageUrl = $"{cleanBase}/download-index-aid-{sib.Aid}.html",
                        DetailPageUrl = $"{cleanBase}/photos-index-aid-{sib.Aid}.html",
                        OriginalOrder = order++
                    });
                }

                foreach (var savedCh in card.SavedChapters)
                {
                    if (!existingAids.Add(savedCh.Aid)) continue;
                    detail.Items.Add(new MangaDownloadItem
                    {
                        Aid = savedCh.Aid,
                        ParentAid = card.Aid,
                        MangaTitle = seriesDisplayTitle,
                        Title = savedCh.Title,
                        ItemType = MangaMetadataParser.ClassifyItemType(savedCh.Title),
                        ChapterNumber = MangaMetadataParser.ExtractChapterNumber(savedCh.Title),
                        UploadDate = savedCh.UploadDate,
                        DownloadPageUrl = string.IsNullOrWhiteSpace(savedCh.DownloadPageUrl)
                            ? $"{cleanBase}/download-index-aid-{savedCh.Aid}.html"
                            : savedCh.DownloadPageUrl,
                        DetailPageUrl = $"{cleanBase}/photos-index-aid-{savedCh.Aid}.html",
                        OriginalOrder = order++
                    });
                }

                if (detail.Items.Count > 1)
                {
                    DetailSubText.Text = string.Join(" · ", subParts.Take(Math.Max(0, subParts.Count - 1))) +
                                         (subParts.Count > 1 ? " · " : "") +
                                         $"共 {detail.Items.Count} 个可下载单集";
                }
            }

            foreach (var item in detail.Items)
            {
                item.IsDownloaded = downloadedSet.Contains(item.Aid);
                item.IsChecked = false;
            }

            _rawDetailItems = detail.Items;
            UpdateChapterPagesBarUi();
            ApplyDetailFiltersAndSort();
            UpdateRateBadgeUi();

            if (!_config.EffectiveBrowsePacing && detail.TotalChapterPages > detail.LoadedChapterPages)
            {
                await ScanRemainingDetailPagesAsync(maxPages: 20, isFastMode: true, existingCt: ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        catch (Exception ex)
        {
            UpdateRateBadgeUi();
            DetailSubText.Text = "加载失败";
            EmptyStatePanel.Visibility = Visibility.Visible;
            EmptyTitleText.Text = "获取漫画详情失败";
            EmptyDescText.Text = ex.Message;
            StatusBanner.Visibility = Visibility.Visible;
            StatusText.Text = ex.Message;
            StatusBanner.Background = (Brush)FindResource("RoseSoftBrush");
            StatusBanner.BorderBrush = (Brush)FindResource("RoseBrush");
        }
    }

    private void UpdateChapterPagesBarUi()
    {
        if (_activeDetail == null)
        {
            ChapterPagesBar.Visibility = Visibility.Collapsed;
            return;
        }

        if (_activeDetail.IsSearchEpisodeMode)
        {
            var hasMoreSearch = _activeDetail.HasNextSearchPage || _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages;
            if (!hasMoreSearch && _activeDetail.TotalChapterPages <= 1)
            {
                ChapterPagesBar.Visibility = Visibility.Collapsed;
                return;
            }

            ChapterPagesBar.Visibility = Visibility.Visible;
            ChapterPagesBar.Background = (Brush)FindResource(hasMoreSearch ? "AccentSoftBrush" : "BgSoftBrush");
            ChapterPagesBar.BorderBrush = (Brush)FindResource(hasMoreSearch ? "AccentBorderBrush" : "BorderBrushTheme");

            var totalDisplay = Math.Max(_activeDetail.LoadedChapterPages, _activeDetail.TotalChapterPages);
            if (_config.EffectiveBrowsePacing)
            {
                ChapterPagesInfoText.Text = hasMoreSearch
                    ? $"共 {totalDisplay} 页单集，已加载第 {_activeDetail.LoadedChapterPages} / {totalDisplay} 页（已整合 {_rawDetailItems.Count} 集）· 防风控按需分页"
                    : $"已扫描全部 {totalDisplay} 页搜索结果（共整合 {_rawDetailItems.Count} 个单集）";
                LoadAllChapterPagesBtn.Content = "低频依次扫描剩余页";
            }
            else
            {
                ChapterPagesInfoText.Text = hasMoreSearch
                    ? $"极速模式：已加载第 {_activeDetail.LoadedChapterPages} / {totalDisplay} 页（共整合 {_rawDetailItems.Count} 集）"
                    : $"极速模式：已全部扫描完成 ({totalDisplay} 页 / 共 {_rawDetailItems.Count} 集)";
                LoadAllChapterPagesBtn.Content = "一键扫描剩余页";
            }

            LoadNextChapterPageBtn.Content = hasMoreSearch
                ? $"加载下一页 (第 {_activeDetail.LoadedChapterPages + 1} 页)"
                : "已无更多分页";
            LoadNextChapterPageBtn.IsEnabled = hasMoreSearch;
            LoadAllChapterPagesBtn.IsEnabled = hasMoreSearch;
            return;
        }

        if (_activeDetail.TotalChapterPages <= 1)
        {
            ChapterPagesBar.Visibility = Visibility.Collapsed;
            return;
        }

        var hasMore = _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages;
        ChapterPagesBar.Visibility = Visibility.Visible;
        ChapterPagesBar.Background = (Brush)FindResource(hasMore ? "AccentSoftBrush" : "BgSoftBrush");
        ChapterPagesBar.BorderBrush = (Brush)FindResource(hasMore ? "AccentBorderBrush" : "BorderBrushTheme");
        if (_config.EffectiveBrowsePacing)
        {
            ChapterPagesInfoText.Text = hasMore
                ? $"合集内章节分页：已加载第 {_activeDetail.LoadedChapterPages} / {_activeDetail.TotalChapterPages} 页（共 {_rawDetailItems.Count} 话）· 防风控按需分页"
                : $"合集内章节分页：已全部加载 ({_activeDetail.TotalChapterPages} 页 / 共 {_rawDetailItems.Count} 话)";
            LoadAllChapterPagesBtn.Content = "低频依次加载剩余页";
        }
        else
        {
            ChapterPagesInfoText.Text = hasMore
                ? $"极速模式：已加载合集第 {_activeDetail.LoadedChapterPages} / {_activeDetail.TotalChapterPages} 页（共 {_rawDetailItems.Count} 话）"
                : $"极速模式：合集分页已全部加载 ({_activeDetail.TotalChapterPages} 页 / 共 {_rawDetailItems.Count} 话)";
            LoadAllChapterPagesBtn.Content = "一键加载剩余页";
        }
        LoadNextChapterPageBtn.Content = hasMore
            ? $"加载下一页 (第 {_activeDetail.LoadedChapterPages + 1} 页)"
            : "已无更多分页";
        LoadNextChapterPageBtn.IsEnabled = hasMore;
        LoadAllChapterPagesBtn.IsEnabled = hasMore;
    }

    private void CancelChapterScanBtn_Click(object sender, RoutedEventArgs e)
    {
        _chapterLoadCts?.Cancel();
        ShowToast("正在停止低频分页扫描...");
    }

    private async void LoadNextChapterPageBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeDetail == null) return;
        var hasMore = _activeDetail.IsSearchEpisodeMode
            ? (_activeDetail.HasNextSearchPage || _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages)
            : (_activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages);
        if (!hasMore) return;

        _chapterLoadCts?.Cancel();
        _chapterLoadCts = new CancellationTokenSource();
        var ct = _chapterLoadCts.Token;

        try
        {
            LoadNextChapterPageBtn.IsEnabled = false;
            var nextPage = _activeDetail.LoadedChapterPages + 1;
            if (_activeDetail.IsSearchEpisodeMode)
            {
                var res = await _browserService.SearchGlobalAsync(_activeDetail.SearchQuery, "create_time_DESC", nextPage, ct);
                _activeDetail.HasNextSearchPage = res.HasNextPage;
                _activeDetail.TotalChapterPages = Math.Max(_activeDetail.TotalChapterPages, res.TotalPages);
                var more = MangaMetadataParser.FilterMatchingKoreanSingleEpisodes(
                    res.Cards,
                    _activeDetail.TargetSeriesKey,
                    DetailTitleText.Text,
                    _activeDetail.Aid,
                    _config.BaseUrl);
                var added = MergeMoreChapterItems(more, res.CurrentPage);
                DetailSubText.Text = $"韩漫 · 全局搜索单集整合 · 共 {_rawDetailItems.Count} 个单集（已扫描第 {_activeDetail.LoadedChapterPages}/{_activeDetail.TotalChapterPages} 页）";
                ShowToast(added > 0 ? $"第 {res.CurrentPage} 页新整合 {added} 个单集" : $"第 {res.CurrentPage} 页未发现更多匹配单集");
            }
            else
            {
                var more = await _browserService.LoadChapterPageAsync(
                    _activeDetail.Aid,
                    _activeDetail.Title,
                    nextPage,
                    ct,
                    _activeDetail.ChapterPageUrlTemplate);
                var added = MergeMoreChapterItems(more, nextPage);
                DetailSubText.Text = $"合集原页章节 · 已加载第 {_activeDetail.LoadedChapterPages}/{_activeDetail.TotalChapterPages} 页 · 共 {_rawDetailItems.Count} 个可下载项";
                ShowToast(added > 0 ? $"第 {nextPage} 页新加载 {added} 话" : $"第 {nextPage} 页无新增章节");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowToast(ex.Message);
        }
        finally
        {
            UpdateChapterPagesBarUi();
            UpdateRateBadgeUi();
        }
    }

    private async void LoadAllChapterPagesBtn_Click(object sender, RoutedEventArgs e)
    {
        var fast = !_config.EffectiveBrowsePacing;
        await ScanRemainingDetailPagesAsync(maxPages: fast ? 20 : 10, isFastMode: fast);
    }

    private async Task ScanRemainingDetailPagesAsync(int maxPages, bool isFastMode, CancellationToken? existingCt = null)
    {
        if (_activeDetail == null) return;
        var hasMore = _activeDetail.IsSearchEpisodeMode
            ? (_activeDetail.HasNextSearchPage || _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages)
            : (_activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages);
        if (!hasMore) return;

        _chapterLoadCts?.Cancel();
        _chapterLoadCts = existingCt.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(existingCt.Value)
            : new CancellationTokenSource();
        var ct = _chapterLoadCts.Token;

        try
        {
            LoadAllChapterPagesBtn.IsEnabled = false;
            LoadNextChapterPageBtn.IsEnabled = false;
            CancelChapterScanBtn.Visibility = Visibility.Visible;

            if (_activeDetail.IsSearchEpisodeMode)
            {
                var scanned = 0;
                if (isFastMode)
                {
                    using var sem = new System.Threading.SemaphoreSlim(4, 4);
                    while (_activeDetail != null &&
                           scanned < maxPages &&
                           (_activeDetail.HasNextSearchPage || _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages))
                    {
                        ct.ThrowIfCancellationRequested();
                        var startPage = _activeDetail.LoadedChapterPages + 1;
                        var endPage = Math.Min(_activeDetail.LoadedChapterPages + (maxPages - scanned), Math.Max(startPage, _activeDetail.TotalChapterPages));
                        var batchPages = Enumerable.Range(startPage, endPage - startPage + 1).ToList();
                        ChapterPagesInfoText.Text = batchPages.Count > 1
                            ? $"极速模式：正在并发整合第 {batchPages[0]}~{batchPages[^1]} / {Math.Max(endPage, _activeDetail.TotalChapterPages)} 页..."
                            : $"极速模式：正在整合第 {startPage} 页...";

                        var pageResults = new System.Collections.Concurrent.ConcurrentDictionary<int, WnacgListPageResult>();
                        var detailSnapshot = _activeDetail;
                        var batchTasks = batchPages.Select(async p =>
                        {
                            await sem.WaitAsync(ct);
                            try
                            {
                                pageResults[p] = await _browserService.SearchGlobalAsync(detailSnapshot.SearchQuery, "create_time_DESC", p, ct);
                            }
                            finally
                            {
                                sem.Release();
                            }
                        }).ToList();
                        await Task.WhenAll(batchTasks);

                        var hitEmptyPage = false;
                        foreach (var p in batchPages)
                        {
                            if (!pageResults.TryGetValue(p, out var res) || _activeDetail == null) continue;
                            _activeDetail.HasNextSearchPage = res.HasNextPage;
                            _activeDetail.TotalChapterPages = Math.Max(_activeDetail.TotalChapterPages, res.TotalPages);
                            var more = MangaMetadataParser.FilterMatchingKoreanSingleEpisodes(
                                res.Cards,
                                _activeDetail.TargetSeriesKey,
                                DetailTitleText.Text,
                                _activeDetail.Aid,
                                _config.BaseUrl);
                            var added = MergeMoreChapterItems(more, res.CurrentPage);
                            scanned++;
                            if (added == 0)
                            {
                                ShowToast($"第 {res.CurrentPage} 页无新匹配单集，已停止继续扫描（共 {_rawDetailItems.Count} 集）");
                                hitEmptyPage = true;
                                break;
                            }
                        }
                        if (hitEmptyPage) break;
                    }
                }
                else
                {
                    while (_activeDetail != null &&
                           scanned < maxPages &&
                           (_activeDetail.HasNextSearchPage || _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages))
                    {
                        ct.ThrowIfCancellationRequested();
                        var nextPage = _activeDetail.LoadedChapterPages + 1;
                        ChapterPagesInfoText.Text = $"正在低频扫描全局搜索第 {nextPage} / {Math.Max(nextPage, _activeDetail.TotalChapterPages)} 页...";
                        var res = await _browserService.SearchGlobalAsync(_activeDetail.SearchQuery, "create_time_DESC", nextPage, ct);
                        _activeDetail.HasNextSearchPage = res.HasNextPage;
                        _activeDetail.TotalChapterPages = Math.Max(_activeDetail.TotalChapterPages, res.TotalPages);
                        var more = MangaMetadataParser.FilterMatchingKoreanSingleEpisodes(
                            res.Cards,
                            _activeDetail.TargetSeriesKey,
                            DetailTitleText.Text,
                            _activeDetail.Aid,
                            _config.BaseUrl);
                        var added = MergeMoreChapterItems(more, res.CurrentPage);
                        scanned++;
                        if (added == 0)
                        {
                            ShowToast($"第 {res.CurrentPage} 页无新匹配单集，已停止继续扫描（共 {_rawDetailItems.Count} 集）");
                            break;
                        }
                    }
                }
                if (_activeDetail != null)
                {
                    var remPages = _activeDetail.HasNextSearchPage || _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages;
                    DetailSubText.Text = remPages
                        ? $"韩漫 · 全局搜索单集整合 · 已扫描第 {_activeDetail.LoadedChapterPages}/{_activeDetail.TotalChapterPages} 页（共 {_rawDetailItems.Count} 集）"
                        : $"韩漫 · 全局搜索单集整合 · 共 {_rawDetailItems.Count} 个可下载单集";
                    ShowToast(remPages
                        ? $"已扫描 {scanned} 页（共 {_rawDetailItems.Count} 集），可继续点击扫描剩余页"
                        : $"单集整合完成，共 {_rawDetailItems.Count} 个单集");
                }
            }
            else
            {
                var scanned = 0;
                if (isFastMode)
                {
                    var remainingCount = Math.Min(maxPages, Math.Max(0, _activeDetail.TotalChapterPages - _activeDetail.LoadedChapterPages));
                    if (remainingCount > 0)
                    {
                        var pagesToFetch = Enumerable.Range(_activeDetail.LoadedChapterPages + 1, remainingCount).ToList();
                        ChapterPagesInfoText.Text = pagesToFetch.Count > 1
                            ? $"极速模式：正在并发加载合集第 {pagesToFetch[0]}~{pagesToFetch[^1]} / {_activeDetail.TotalChapterPages} 页..."
                            : $"极速模式：正在加载合集第 {pagesToFetch[0]} / {_activeDetail.TotalChapterPages} 页...";

                        using var sem = new System.Threading.SemaphoreSlim(4, 4);
                        var pageResults = new System.Collections.Concurrent.ConcurrentDictionary<int, List<MangaDownloadItem>>();
                        var detailSnapshot = _activeDetail;
                        var tasks = pagesToFetch.Select(async p =>
                        {
                            await sem.WaitAsync(ct);
                            try
                            {
                                pageResults[p] = await _browserService.LoadChapterPageAsync(
                                    detailSnapshot.Aid,
                                    detailSnapshot.Title,
                                    p,
                                    ct,
                                    detailSnapshot.ChapterPageUrlTemplate);
                            }
                            finally
                            {
                                sem.Release();
                            }
                        }).ToList();
                        await Task.WhenAll(tasks);

                        foreach (var p in pagesToFetch)
                        {
                            if (pageResults.TryGetValue(p, out var more))
                            {
                                MergeMoreChapterItems(more, p);
                                scanned++;
                            }
                        }
                    }
                }
                else
                {
                    while (_activeDetail != null &&
                           scanned < maxPages &&
                           _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages)
                    {
                        ct.ThrowIfCancellationRequested();
                        var nextPage = _activeDetail.LoadedChapterPages + 1;
                        ChapterPagesInfoText.Text = $"正在低频加载合集第 {nextPage} / {_activeDetail.TotalChapterPages} 页...";
                        var more = await _browserService.LoadChapterPageAsync(
                            _activeDetail.Aid,
                            _activeDetail.Title,
                            nextPage,
                            ct,
                            _activeDetail.ChapterPageUrlTemplate);
                        MergeMoreChapterItems(more, nextPage);
                        scanned++;
                    }
                }
                if (_activeDetail != null)
                {
                    DetailSubText.Text = _activeDetail.LoadedChapterPages < _activeDetail.TotalChapterPages
                        ? $"合集原页章节 · 已加载第 {_activeDetail.LoadedChapterPages}/{_activeDetail.TotalChapterPages} 页（共 {_rawDetailItems.Count} 项）"
                        : $"合集原页章节 · 已全部加载 ({_activeDetail.TotalChapterPages} 页 / 共 {_rawDetailItems.Count} 项)";
                }
                ShowToast($"合集章节已加载至 {_rawDetailItems.Count} 话");
            }
        }
        catch (OperationCanceledException)
        {
            ShowToast("已停止分页扫描");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowToast(ex.Message);
        }
        finally
        {
            CancelChapterScanBtn.Visibility = Visibility.Collapsed;
            UpdateChapterPagesBarUi();
            UpdateRateBadgeUi();
        }
    }

    private int MergeMoreChapterItems(List<MangaDownloadItem> more, int pageLoaded)
    {
        if (_activeDetail == null) return 0;
        var seen = new HashSet<string>(_rawDetailItems.Select(x => x.Aid), StringComparer.Ordinal);
        var downloadedSet = new HashSet<string>(_config.DownloadedChapterAids, StringComparer.Ordinal);
        var nextOrder = _rawDetailItems.Count;
        var added = 0;
        foreach (var item in more)
        {
            if (!seen.Add(item.Aid)) continue;
            item.OriginalOrder = nextOrder++;
            item.IsDownloaded = downloadedSet.Contains(item.Aid);
            _rawDetailItems.Add(item);
            added++;
        }
        _activeDetail.LoadedChapterPages = pageLoaded;
        UpdateChapterPagesBarUi();
        ApplyDetailFiltersAndSort();
        return added;
    }

    private void DetailFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is RadioButton rb && rb.Tag is string tag) _detailTypeFilter = tag;
        ApplyDetailFiltersAndSort();
    }

    private void KeywordBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyDetailFiltersAndSort();
    private void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) ApplyDetailFiltersAndSort();
    }

    private void ApplyDetailFiltersAndSort()
    {
        if (_rawDetailItems == null) return;

        var includeWords = (IncludeKwBox.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var excludeWords = (ExcludeKwBox.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        IEnumerable<MangaDownloadItem> q = _rawDetailItems;
        q = _detailTypeFilter switch
        {
            "合集" => q.Where(x => x.ItemType == "合集"),
            "单话" => q.Where(x => x.ItemType == "单话"),
            "undownloaded" => q.Where(x => !x.IsDownloaded),
            _ => q
        };

        if (includeWords.Length > 0)
        {
            q = q.Where(x => includeWords.All(w => x.Title.Contains(w, StringComparison.OrdinalIgnoreCase)));
        }
        if (excludeWords.Length > 0)
        {
            q = q.Where(x => !excludeWords.Any(w => x.Title.Contains(w, StringComparison.OrdinalIgnoreCase)));
        }

        var sortTag = (SortCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "ep-asc";
        q = sortTag switch
        {
            "ep-asc" => q.OrderBy(x => x.IsCollection ? 0 : 1)
                         .ThenBy(x => x.ChapterNumber ?? double.MaxValue)
                         .ThenBy(x => x.OriginalOrder),
            "ep-desc" => q.OrderBy(x => x.IsCollection ? 0 : 1)
                          .ThenByDescending(x => x.ChapterNumber ?? double.MinValue)
                          .ThenBy(x => x.OriginalOrder),
            "date-desc" => q.OrderByDescending(x => x.UploadDate).ThenBy(x => x.OriginalOrder),
            _ => q.OrderBy(x => x.OriginalOrder)
        };

        _filteredDetailItems = q.ToList();
        _visibleDetailItems.Clear();
        foreach (var item in _filteredDetailItems) _visibleDetailItems.Add(item);

        EmptyStatePanel.Visibility = _visibleDetailItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_visibleDetailItems.Count == 0 && _activeDetail != null)
        {
            EmptyTitleText.Text = "没有符合筛选条件的章节或合集";
            EmptyDescText.Text = "可切换「全部」或清空关键词过滤";
        }

        ResultSummaryText.Text = $"可下载列表 · 显示 {_visibleDetailItems.Count} / {_rawDetailItems.Count} 项";
        UpdateSelectionHint();
    }

    private void DetailItemCheck_Changed(object sender, RoutedEventArgs e) => UpdateSelectionHint();

    private void UpdateSelectionHint()
    {
        var count = _visibleDetailItems.Count(x => x.IsChecked);
        SelectionHintText.Text = $"已勾选 {count} 项";
    }

    private void SelectAllBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _visibleDetailItems) item.IsChecked = true;
        UpdateSelectionHint();
    }

    private void SelectUndownloadedBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _visibleDetailItems) item.IsChecked = !item.IsDownloaded;
        UpdateSelectionHint();
    }

    private void InvertSelBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _visibleDetailItems) item.IsChecked = !item.IsChecked;
        UpdateSelectionHint();
    }

    private void ClearSelBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _visibleDetailItems) item.IsChecked = false;
        UpdateSelectionHint();
    }

    private void DetailOpenInEmbeddedBrowserBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeMangaCard == null) return;
        var url = !string.IsNullOrWhiteSpace(_activeMangaCard.PageUrl)
            ? _activeMangaCard.PageUrl
            : $"{_config.BaseUrl.TrimEnd('/')}/photos-index-aid-{_activeMangaCard.Aid}.html";
        _ = _browserService.ShowBrowserWindowAsync("内置浏览器查看", $"正在查看《{_activeMangaCard.Title}》原网页", url);
    }

    private void DetailTitleArea_Click(object sender, RoutedEventArgs e)
    {
        var title = (DetailTitleText.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(title) || title == "漫画详情") return;

        try
        {
            Clipboard.SetText(title);
        }
        catch
        {
            try
            {
                Clipboard.SetDataObject(title, true);
            }
            catch (Exception ex)
            {
                ShowToast($"复制漫画名称失败：{ex.Message}");
                e.Handled = true;
                return;
            }
        }

        ShowToast($"已复制漫画名称：{title}");
        e.Handled = true;
    }

    private void DetailOpenSiteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeMangaCard == null) return;
        var url = !string.IsNullOrWhiteSpace(_activeMangaCard.PageUrl)
            ? _activeMangaCard.PageUrl
            : $"{_config.BaseUrl.TrimEnd('/')}/photos-index-aid-{_activeMangaCard.Aid}.html";
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { /* ignore */ }
    }

    #endregion

    #region Browser Download Queue & Execution

    private void AddCheckedToQueueBtn_Click(object sender, RoutedEventArgs e)
    {
        var checkedItems = _visibleDetailItems.Where(x => x.IsChecked).ToList();
        if (checkedItems.Count == 0)
        {
            ShowToast("请先勾选要下载的合集或单话");
            return;
        }
        var added = EnqueueDownloadItems(checkedItems);
        ShowToast(added > 0 ? $"已加入 {added} 项到浏览器下载队列" : "所选项目已在下载队列中");
    }

    private void AddSingleToQueueBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not MangaDownloadItem item) return;
        var added = EnqueueDownloadItems(new[] { item });
        ShowToast(added > 0 ? $"已加入队列：{item.Title}" : "该项目已在下载队列中");
    }

    private async void DownloadSingleNowBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not MangaDownloadItem item) return;
        EnqueueDownloadItems(new[] { item });
        await RunDownloadQueueAsync(onlyTargetAid: item.Aid);
    }

    private int EnqueueDownloadItems(IEnumerable<MangaDownloadItem> items)
    {
        var existingByAid = new Dictionary<string, DownloadTaskItem>(StringComparer.Ordinal);
        foreach (var existingTask in _downloadQueue)
        {
            existingByAid.TryAdd(existingTask.Aid, existingTask);
        }

        var activeTarget = GetActiveDetailDownloadTarget();
        var added = 0;
        foreach (var item in items)
        {
            if (existingByAid.TryGetValue(item.Aid, out var existing))
            {
                if (!existing.IsActive && existing.Status != "已完成")
                {
                    existing.TargetDirectory = activeTarget.Directory;
                    existing.PresetName = activeTarget.PresetName;
                    existing.IsChecked = true;
                }
                continue;
            }

            var newTask = new DownloadTaskItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Aid = item.Aid,
                ParentAid = item.ParentAid,
                MangaTitle = string.IsNullOrWhiteSpace(item.MangaTitle) ? DetailTitleText.Text : item.MangaTitle,
                Title = item.Title,
                ItemType = item.ItemType,
                DownloadPageUrl = item.DownloadPageUrl,
                TargetDirectory = activeTarget.Directory,
                PresetName = activeTarget.PresetName,
                IsChecked = true,
                Status = item.IsDownloaded ? "待重新下载" : "待下载"
            };
            existingByAid[item.Aid] = newTask;
            _downloadQueue.Add(newTask);
            added++;
        }
        UpdateQueueSummary();
        return added;
    }

    private void QueueItemCheck_Changed(object sender, RoutedEventArgs e) => UpdateQueueSummary();

    private void QueueSelectAllBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var q in _downloadQueue) q.IsChecked = true;
        UpdateQueueSummary();
    }

    private void QueueInvertSelBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var q in _downloadQueue) q.IsChecked = !q.IsChecked;
        UpdateQueueSummary();
    }

    private void QueueRemoveSelectedBtn_Click(object sender, RoutedEventArgs e)
    {
        for (var i = _downloadQueue.Count - 1; i >= 0; i--)
        {
            if (_downloadQueue[i].IsChecked && !_downloadQueue[i].IsActive) _downloadQueue.RemoveAt(i);
        }
        UpdateQueueSummary();
    }

    private void RemoveQueueItemBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string id) return;
        var target = _downloadQueue.FirstOrDefault(q => q.Id == id);
        if (target != null && !target.IsActive)
        {
            _downloadQueue.Remove(target);
            UpdateQueueSummary();
        }
    }

    private void QueueClearBtn_Click(object sender, RoutedEventArgs e)
    {
        for (var i = _downloadQueue.Count - 1; i >= 0; i--)
        {
            if (!_downloadQueue[i].IsActive) _downloadQueue.RemoveAt(i);
        }
        UpdateQueueSummary();
        ShowToast("已清空待下载队列");
    }

    private void UpdateQueueSummary()
    {
        var total = _downloadQueue.Count;
        var checkedCount = _downloadQueue.Count(q => q.IsChecked);
        QueueCountText.Text = $"共 {total} 项";
        QueueEmptyText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        StartBrowserDownloadBtnText.Text = $"开始通过浏览器下载 ({checkedCount})";

        RecommendQueueJumpText.Text = $"队列 ({total})";
        RecommendQueueJumpBtn.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;

        SettingsQueueCountText.Text = total.ToString();
        SettingsQueueSummaryText.Text = total > 0
            ? $"当前共 {total} 项任务 · 查看或管理日志"
            : "查看队列任务与风控运行日志";
        SettingsQueueDetailStatusText.Text = $"当前队列共 {total} 项（已勾选 {checkedCount} 项）";
    }

    private void RecommendQueueJumpBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeMangaCard != null)
        {
            SwitchView("detail", animate: true);
        }
        else
        {
            ShowSettingsSubPanel(SettingsQueueLogPanel);
            SwitchView("settings", animate: true);
        }
    }

    private async void StartBrowserDownloadBtn_Click(object sender, RoutedEventArgs e) =>
        await RunDownloadQueueAsync(onlyTargetAid: null);

    private void CancelDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        ShowToast("正在停止浏览器下载队列...");
    }

    private async Task RunDownloadQueueAsync(string? onlyTargetAid)
    {
        if (_downloadCts != null)
        {
            ShowToast("下载队列正在运行中，请等待当前任务完成或先点击停止");
            return;
        }

        var targets = _downloadQueue
            .Where(t => (onlyTargetAid != null ? t.Aid == onlyTargetAid : t.IsChecked) && t.Status != "已完成")
            .ToList();

        if (targets.Count == 0)
        {
            ShowToast("没有待下载的已勾选任务");
            return;
        }

        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;
        StartBrowserDownloadBtn.IsEnabled = false;
        CancelDownloadBtn.Visibility = Visibility.Visible;

        var successCount = 0;
        try
        {
            // Site rejects concurrent archive downloads; run sequentially while keeping fast-mode zero-delay per item.
            foreach (var task in targets)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await _browserService.DownloadItemViaBrowserAsync(task, ct);
                    successCount++;
                    MarkChapterDownloaded(task.Aid);
                    UpdateRateBadgeUi();
                }
                catch (OperationCanceledException)
                {
                    task.Status = "已取消";
                    throw;
                }
                catch (Exception ex)
                {
                    task.Status = "暂停 / 需处理";
                    task.StatusDetail = ex.Message;
                    UpdateRateBadgeUi();
                    ShowToast($"下载已暂停：{ex.Message}");
                    break;
                }
            }

            if (successCount > 0)
            {
                var destSample = string.IsNullOrWhiteSpace(targets[0].TargetDirectory)
                    ? _config.DownloadDirectory
                    : targets[0].TargetDirectory;
                ShowToast($"浏览器下载完成 {successCount} 项，已保存至 {destSample}");
            }
        }
        catch (OperationCanceledException)
        {
            ShowToast("已停止下载队列");
        }
        finally
        {
            _downloadCts?.Dispose();
            _downloadCts = null;
            StartBrowserDownloadBtn.IsEnabled = true;
            CancelDownloadBtn.Visibility = Visibility.Collapsed;
            UpdateQueueSummary();
        }
    }

    private void SaveAndSyncConfig()
    {
        _config = _configService.Save(_config);
        _browserService.SyncConfig(_config);
    }

    private void MarkChapterDownloaded(string aid)
    {
        if (!string.IsNullOrWhiteSpace(aid) && !_config.DownloadedChapterAids.Contains(aid, StringComparer.Ordinal))
        {
            _config.DownloadedChapterAids.Add(aid);
        }
        _config.RecentDownloadTimestampsUtc = _rateGuard.GetRecentDownloadTimestampsUtc();
        SaveAndSyncConfig();
        foreach (var item in _rawDetailItems.Where(i => i.Aid == aid))
        {
            item.IsDownloaded = true;
        }
        RefreshSettingsDashboard();
    }

    private IEnumerable<string> GetCandidateMangaPresetKeys()
    {
        if (_activeMangaCard == null) yield break;
        var rawTitle = string.IsNullOrWhiteSpace(_activeMangaCard.RawTitle) ? _activeMangaCard.Title : _activeMangaCard.RawTitle;
        var sk = MangaMetadataParser.ExtractSeriesKey(rawTitle);
        if (!string.IsNullOrWhiteSpace(sk))
        {
            yield return $"series:{sk}";
        }
        if (!string.IsNullOrWhiteSpace(_activeMangaCard.Aid))
        {
            yield return $"aid:{_activeMangaCard.Aid}";
        }
    }

    private string GetCurrentMangaPresetKey()
    {
        if (_activeMangaCard == null) return "";
        if (_activeMangaCard.IsKoreanManga)
        {
            var rawTitle = string.IsNullOrWhiteSpace(_activeMangaCard.RawTitle) ? _activeMangaCard.Title : _activeMangaCard.RawTitle;
            var sk = MangaMetadataParser.ExtractSeriesKey(rawTitle);
            if (!string.IsNullOrWhiteSpace(sk)) return $"series:{sk}";
        }
        return !string.IsNullOrWhiteSpace(_activeMangaCard.Aid) ? $"aid:{_activeMangaCard.Aid}" : "";
    }

    private DownloadLocationPreset? ResolveMappedPresetForActiveManga(IEnumerable<DownloadLocationPreset> candidates)
    {
        var pool = candidates as IList<DownloadLocationPreset> ?? candidates.ToList();
        foreach (var key in GetCandidateMangaPresetKeys())
        {
            if (_config.MangaDownloadPresetMap.TryGetValue(key, out var mappedId))
            {
                var match = pool.FirstOrDefault(p => string.Equals(p.Id, mappedId, StringComparison.Ordinal));
                if (match != null) return match;
            }
        }
        return null;
    }

    private (string Directory, string PresetId, string PresetName) GetActiveDetailDownloadTarget()
    {
        if (DetailPresetCombo?.SelectedItem is DownloadLocationPreset selected && !string.IsNullOrEmpty(selected.Id))
        {
            return (ConfigService.NormalizeDownloadDirectory(selected.Directory), selected.Id, selected.Name);
        }

        var mappedPreset = ResolveMappedPresetForActiveManga(_config.DownloadPresets);
        if (mappedPreset != null)
        {
            return (ConfigService.NormalizeDownloadDirectory(mappedPreset.Directory), mappedPreset.Id, mappedPreset.Name);
        }

        return (ConfigService.NormalizeDownloadDirectory(_config.DownloadDirectory), "", "默认下载目录");
    }

    private DownloadLocationPreset CreateAndSaveDownloadPreset(string name, string rawDirectory, string? mapToMangaKey)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? "自定义下载位置" : name.Trim();
        var cleanDir = ConfigService.NormalizeDownloadDirectory(rawDirectory);
        Directory.CreateDirectory(cleanDir);

        var preset = new DownloadLocationPreset
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Name = cleanName,
            Directory = cleanDir,
            CreatedAtUtc = DateTime.UtcNow
        };
        _config.DownloadPresets.Insert(0, preset);
        if (!string.IsNullOrWhiteSpace(mapToMangaKey))
        {
            _config.MangaDownloadPresetMap[mapToMangaKey] = preset.Id;
        }
        SaveAndSyncConfig();
        return preset;
    }

    private void ChangeDownloadDirBtn_Click(object sender, RoutedEventArgs e)
    {
        var oldDefaultDir = ConfigService.NormalizeDownloadDirectory(_config.DownloadDirectory);
        var dialog = new OpenFolderDialog
        {
            Title = "选择默认漫画下载保存文件夹",
            InitialDirectory = Directory.Exists(_config.DownloadDirectory)
                ? _config.DownloadDirectory
                : ConfigService.GetDefaultDownloadDirectory()
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _config.DownloadDirectory = dialog.FolderName;
            SaveAndSyncConfig();

            var newDefaultDir = ConfigService.NormalizeDownloadDirectory(_config.DownloadDirectory);
            var synced = 0;
            foreach (var q in _downloadQueue)
            {
                if (q.IsActive || q.Status == "已完成") continue;
                var qNorm = ConfigService.NormalizeDownloadDirectory(q.TargetDirectory);
                if (q.PresetName == "默认下载目录" || string.Equals(qNorm, oldDefaultDir, StringComparison.OrdinalIgnoreCase))
                {
                    q.TargetDirectory = newDefaultDir;
                    synced++;
                }
            }

            RefreshDetailSavePathUi();
            RefreshSettingsDashboard();
            ShowToast(synced > 0
                ? $"已更改默认下载位置：{dialog.FolderName}（已同步队列中 {synced} 项）"
                : $"已更改默认下载位置：{dialog.FolderName}");
        }
    }

    private int SyncPendingQueueTargetForActiveManga(string targetDir, string presetName)
    {
        var activeAids = new HashSet<string>(_rawDetailItems.Select(i => i.Aid), StringComparer.Ordinal);
        var activeTitle = DetailTitleText.Text == "漫画详情" ? _activeMangaCard?.Title : DetailTitleText.Text;
        return ConfigService.UpdatePendingQueueTargetDirectory(
            _downloadQueue,
            activeAids,
            _activeMangaCard?.Aid,
            activeTitle,
            targetDir,
            presetName);
    }

    private void OpenDownloadDirBtn_Click(object sender, RoutedEventArgs e)
    {
        var dir = _currentView == "detail" && !string.IsNullOrWhiteSpace(DetailSaveDirText.Text)
            ? DetailSaveDirText.Text
            : _config.DownloadDirectory;
        _browserService.OpenDownloadDirectoryInExplorer(dir);
    }

    private void DetailSubfolderCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isInitializingUi) return;
        _config.CreateMangaSubfolder = DetailSubfolderCheck.IsChecked == true;
        SaveAndSyncConfig();
        RefreshSettingsDashboard();
    }

    private void DetailPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _isUpdatingPresetUi || _isInitializingUi) return;
        if (DetailPresetCombo.SelectedItem is not DownloadLocationPreset selected) return;

        var primaryKey = GetCurrentMangaPresetKey();
        if (!string.IsNullOrEmpty(primaryKey))
        {
            if (string.IsNullOrEmpty(selected.Id))
            {
                foreach (var k in GetCandidateMangaPresetKeys())
                {
                    _config.MangaDownloadPresetMap.Remove(k);
                }
            }
            else
            {
                _config.MangaDownloadPresetMap[primaryKey] = selected.Id;
            }
            SaveAndSyncConfig();
        }

        DetailSaveDirText.Text = string.IsNullOrEmpty(selected.Id)
            ? _config.DownloadDirectory
            : selected.Directory;
        var presetLabel = string.IsNullOrEmpty(selected.Id) ? "默认下载目录" : selected.Name;
        var synced = SyncPendingQueueTargetForActiveManga(DetailSaveDirText.Text, presetLabel);
        var baseMsg = string.IsNullOrEmpty(selected.Id)
            ? "已保存设置：使用默认下载目录"
            : $"已保存本漫画下载配置「{selected.Name}」";
        ShowToast(synced > 0 ? $"{baseMsg}（已同步队列中 {synced} 项）" : baseMsg);
    }

    private void DetailToggleNewPresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (DetailNewPresetPanel.Visibility == Visibility.Visible)
        {
            DetailNewPresetPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var defaultName = string.IsNullOrWhiteSpace(DetailTitleText.Text) || DetailTitleText.Text == "漫画详情"
            ? (_activeMangaCard?.Title ?? "自定义下载位置")
            : DetailTitleText.Text;
        DetailNewPresetNameBox.Text = defaultName;
        DetailNewPresetDirBox.Text = string.IsNullOrWhiteSpace(DetailSaveDirText.Text)
            ? _config.DownloadDirectory
            : DetailSaveDirText.Text;
        DetailNewPresetPanel.Visibility = Visibility.Visible;
        DetailNewPresetNameBox.Focus();
        DetailNewPresetNameBox.SelectAll();
    }

    private void DetailBrowseNewPresetDirBtn_Click(object sender, RoutedEventArgs e)
    {
        var initial = Directory.Exists(DetailNewPresetDirBox.Text)
            ? DetailNewPresetDirBox.Text
            : _config.DownloadDirectory;
        var dialog = new OpenFolderDialog
        {
            Title = "选择该配置保存的文件夹",
            InitialDirectory = Directory.Exists(initial) ? initial : ConfigService.GetDefaultDownloadDirectory()
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            DetailNewPresetDirBox.Text = dialog.FolderName;
        }
    }

    private void DetailSaveNewPresetBtn_Click(object sender, RoutedEventArgs e)
    {
        var rawName = (DetailNewPresetNameBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(rawName))
        {
            rawName = string.IsNullOrWhiteSpace(DetailTitleText.Text) ? "自定义配置" : DetailTitleText.Text.Trim();
        }
        var rawDir = (DetailNewPresetDirBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(rawDir))
        {
            ShowToast("请先选择或填写保存文件夹路径");
            return;
        }

        try
        {
            var preset = CreateAndSaveDownloadPreset(rawName, rawDir, GetCurrentMangaPresetKey());
            DetailNewPresetPanel.Visibility = Visibility.Collapsed;
            RefreshDetailSavePathUi();
            RefreshSettingsDashboard();
            var synced = SyncPendingQueueTargetForActiveManga(preset.Directory, preset.Name);
            ShowToast(synced > 0
                ? $"已新建并选用下载配置「{preset.Name}」（已同步队列中 {synced} 项）"
                : $"已新建并选用下载配置「{preset.Name}」");
        }
        catch (Exception ex)
        {
            ShowToast($"创建配置失败：{ex.Message}");
        }
    }

    private void DetailCancelNewPresetBtn_Click(object sender, RoutedEventArgs e)
    {
        DetailNewPresetPanel.Visibility = Visibility.Collapsed;
    }

    private void RefreshDetailSavePathUi()
    {
        if (DetailPresetCombo != null)
        {
            _isUpdatingPresetUi = true;
            try
            {
                var options = new List<DownloadLocationPreset>
                {
                    new()
                    {
                        Id = "",
                        Name = "默认下载目录",
                        Directory = _config.DownloadDirectory
                    }
                };
                options.AddRange(_config.DownloadPresets);
                DetailPresetCombo.ItemsSource = options;

                var mapped = ResolveMappedPresetForActiveManga(_config.DownloadPresets);
                var selected = mapped != null
                    ? (options.FirstOrDefault(o => string.Equals(o.Id, mapped.Id, StringComparison.Ordinal)) ?? options[0])
                    : options[0];
                DetailPresetCombo.SelectedItem = selected;
                DetailSaveDirText.Text = selected.Directory;
            }
            finally
            {
                _isUpdatingPresetUi = false;
            }
        }
        else
        {
            DetailSaveDirText.Text = _config.DownloadDirectory;
        }

        DetailNewPresetPanel.Visibility = Visibility.Collapsed;
        DetailSubfolderCheck.IsChecked = _config.CreateMangaSubfolder;
        UpdateRateBadgeUi();
    }

    private void UpdateRateBadgeUi()
    {
        UpdateRiskControlIcons();

        var recent = _rateGuard.GetRecentRequestCount();
        var recentHourly = _rateGuard.GetRecentHourlyDownloadCount();
        if (_config.EffectiveCircuitBreaker && _rateGuard.IsCircuitBroken)
        {
            var rem = _rateGuard.GetRemainingCooldownSeconds();
            RecommendRateBadgeText.Text = $"风控熔断冷却中 ({rem}s)";
            DetailRatePolicyText.Text = $"熔断保护中 ({rem}s)：{_rateGuard.CircuitBreakerReason}";
            return;
        }

        if (!_config.AnyRiskControlEnabled)
        {
            RecommendRateBadgeText.Text = "极速模式 · 防风控已关闭";
            DetailRatePolicyText.Text = "极速模式：浏览、详情与下载均跳过延时、持久化缓存与限流等待（请自行注意站方频率）";
            return;
        }

        var enabledFlags = new List<string>();
        if (_config.EffectiveRecommendDiskCache) enabledFlags.Add("硬盘缓存");
        if (_config.EffectiveBrowsePacing) enabledFlags.Add("浏览控频");
        if (_config.EffectiveDownloadThrottle) enabledFlags.Add("下载限流");
        if (_config.EffectiveCircuitBreaker) enabledFlags.Add("熔断");

        var modePrefix = enabledFlags.Count == 4
            ? "防风控安全"
            : $"部分防风控 ({string.Join("/", enabledFlags)})";

        RecommendRateBadgeText.Text = _config.EffectiveDownloadThrottle
            ? $"{modePrefix} · 本分 {recent}/{_config.MaxRequestsPerMinute} · 本时ZIP {recentHourly}/{_config.MaxDownloadsPerHour}"
            : $"{modePrefix} · 本分 {recent} 次";

        DetailRatePolicyText.Text = _config.EffectiveDownloadThrottle
            ? $"{modePrefix}: 单线程点击 · 间隔 {_config.MinDownloadDelayMs / 1000.0:F1}~{_config.MaxDownloadDelayMs / 1000.0:F1}s · 本分 {recent}/{_config.MaxRequestsPerMinute} · 本时ZIP {recentHourly}/{_config.MaxDownloadsPerHour} (站点上限100/h)"
            : $"{modePrefix}: 下载已开启极速模式（无任务等待/无每小时限流拦截）";
    }

    private void UpdateRiskControlIcons()
    {
        string iconKey;
        string heroBgKey;
        string heroFgKey;
        string rateBrushKey;

        if (_config.EffectiveCircuitBreaker && _rateGuard.IsCircuitBroken)
        {
            iconKey = "IconShieldAlert";
            heroBgKey = "HeroCardOffBadgeBgBrush";
            heroFgKey = "HeroCardOffBadgeFgBrush";
            rateBrushKey = "RoseBrush";
        }
        else if (!_config.AnyRiskControlEnabled)
        {
            iconKey = "IconShieldOff";
            heroBgKey = "HeroCardOffBadgeBgBrush";
            heroFgKey = "HeroCardOffBadgeFgBrush";
            rateBrushKey = "RoseBrush";
        }
        else if (_config.EffectiveRecommendDiskCache &&
                 _config.EffectiveBrowsePacing &&
                 _config.EffectiveDownloadThrottle &&
                 _config.EffectiveCircuitBreaker)
        {
            iconKey = "IconShield";
            heroBgKey = "HeroCardBadgeBgBrush";
            heroFgKey = "HeroCardBadgeFgBrush";
            rateBrushKey = "AccentBrush";
        }
        else
        {
            iconKey = "IconShieldAlert";
            heroBgKey = "HeroCardPartialBadgeBgBrush";
            heroFgKey = "HeroCardPartialBadgeFgBrush";
            rateBrushKey = "TextMutedBrush";
        }

        SettingsAccountHeroIconPath?.SetResourceReference(System.Windows.Shapes.Path.DataProperty, iconKey);
        SettingsAccountHeroIconPath?.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, heroFgKey);
        SettingsAccountHeroIconBadge?.SetResourceReference(Border.BackgroundProperty, heroBgKey);

        RecommendRateBadgeIcon?.SetResourceReference(System.Windows.Shapes.Path.DataProperty, iconKey);
        RecommendRateBadgeIcon?.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, rateBrushKey);

        RecommendStatusIcon?.SetResourceReference(System.Windows.Shapes.Path.DataProperty, iconKey);
        SearchStatusIcon?.SetResourceReference(System.Windows.Shapes.Path.DataProperty, iconKey);
        StatusIconPath?.SetResourceReference(System.Windows.Shapes.Path.DataProperty, iconKey);
    }

    #endregion

    #region Favorites (Local-First 0-Request Manga Collection)

    private void ToggleFavoriteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not MangaCard card) return;
        ToggleFavorite(card);
    }

    private void DetailFavoriteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeMangaCard == null) return;
        ToggleFavorite(_activeMangaCard);
        UpdateDetailFavoriteButtonUi();
    }

    private static string ResolveNormalizedFavoriteSeriesKey(FavoriteManga fav)
    {
        var raw = !string.IsNullOrWhiteSpace(fav.Title) ? fav.Title : fav.SeriesKey;
        var key = MangaMetadataParser.ExtractSeriesKey(raw);
        if (!string.IsNullOrWhiteSpace(key)) return key;
        return MangaMetadataParser.ToSimplifiedChinese(fav.SeriesKey ?? "").Trim().ToLowerInvariant();
    }

    private FavoriteManga? FindMatchingFavorite(MangaCard card)
    {
        var byAid = _config.FavoriteMangas.FirstOrDefault(f => string.Equals(f.Aid, card.Aid, StringComparison.Ordinal));
        if (byAid != null) return byAid;

        if (card.IsKoreanManga)
        {
            var rawTitle = string.IsNullOrWhiteSpace(card.RawTitle) ? card.Title : card.RawTitle;
            var key = MangaMetadataParser.ExtractSeriesKey(rawTitle);
            if (string.IsNullOrEmpty(key) && !string.IsNullOrWhiteSpace(card.SeriesKey))
            {
                key = MangaMetadataParser.ToSimplifiedChinese(card.SeriesKey).ToLowerInvariant();
            }
            if (!string.IsNullOrEmpty(key))
            {
                return _config.FavoriteMangas.FirstOrDefault(f =>
                    f.IsKoreanManga && string.Equals(ResolveNormalizedFavoriteSeriesKey(f), key, StringComparison.Ordinal));
            }
        }
        return null;
    }

    private void DetailReadStatusCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingReadStatusUi || _activeMangaCard == null) return;
        var tag = (DetailReadStatusCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "reading";
        _activeMangaCard.ReadStatus = tag;
        var existing = FindMatchingFavorite(_activeMangaCard);
        if (existing != null)
        {
            existing.ReadStatus = _activeMangaCard.ReadStatus;
            _config = _configService.Save(_config);
            RefreshFavoritesCollection();
            ShowToast($"阅读状态已切换为「{_activeMangaCard.ReadStatusLabel}」");
        }
    }

    private void ToggleFavorite(MangaCard card)
    {
        var existing = FindMatchingFavorite(card);
        if (existing != null)
        {
            _config.FavoriteMangas.Remove(existing);
            card.IsFavorite = false;
            ShowToast($"已取消收藏：{existing.Title}");
        }
        else
        {
            var seriesKey = card.IsKoreanManga
                ? MangaMetadataParser.ExtractSeriesKey(string.IsNullOrWhiteSpace(card.RawTitle) ? card.Title : card.RawTitle)
                : "";

            // For Korean manga in search, bookmark the whole manga:
            // Prefer a real collection card for the same series if present; otherwise save clean title + all merged single chapters.
            var realCollection = card.IsKoreanManga && !string.IsNullOrEmpty(seriesKey)
                ? _lastRawSearchCards.Concat(_currentRecommendAllCards).FirstOrDefault(c =>
                    c.IsKoreanManga && c.IsCollection &&
                    string.Equals(MangaMetadataParser.ExtractSeriesKey(string.IsNullOrWhiteSpace(c.RawTitle) ? c.Title : c.RawTitle), seriesKey, StringComparison.Ordinal))
                : null;

            var targetCard = realCollection ?? card;
            var rawTitle = string.IsNullOrWhiteSpace(targetCard.RawTitle) ? targetCard.Title : targetCard.RawTitle;
            var favTitle = card.IsKoreanManga
                ? MangaMetadataParser.ExtractSeriesDisplayTitle(rawTitle)
                : targetCard.Title;
            if (string.IsNullOrWhiteSpace(favTitle)) favTitle = targetCard.Title;

            var savedChapters = new List<SavedChapterEntry>();
            if (card.IsKoreanManga && realCollection == null)
            {
                var cleanBase = _config.BaseUrl.TrimEnd('/');
                if (_activeDetail?.Aid == card.Aid && _rawDetailItems.Count > 1)
                {
                    foreach (var item in _rawDetailItems)
                    {
                        savedChapters.Add(new SavedChapterEntry
                        {
                            Aid = item.Aid,
                            Title = item.Title,
                            UploadDate = item.UploadDate,
                            DownloadPageUrl = item.DownloadPageUrl
                        });
                    }
                }
                else if (card.MergedSiblings.Count > 1)
                {
                    foreach (var sib in card.MergedSiblings)
                    {
                        savedChapters.Add(new SavedChapterEntry
                        {
                            Aid = sib.Aid,
                            Title = string.IsNullOrWhiteSpace(sib.RawTitle) ? sib.Title : sib.RawTitle,
                            UploadDate = MangaMetadataParser.ExtractUploadDate(sib.InfoText),
                            DownloadPageUrl = $"{cleanBase}/download-index-aid-{sib.Aid}.html"
                        });
                    }
                }
                else if (_activeDetail?.Aid == card.Aid && _activeDetail.Items.Count > 1)
                {
                    foreach (var item in _activeDetail.Items)
                    {
                        savedChapters.Add(new SavedChapterEntry
                        {
                            Aid = item.Aid,
                            Title = item.Title,
                            UploadDate = item.UploadDate,
                            DownloadPageUrl = item.DownloadPageUrl
                        });
                    }
                }
            }

            _config.FavoriteMangas.Insert(0, new FavoriteManga
            {
                Aid = targetCard.Aid,
                Title = favTitle,
                CoverUrl = !string.IsNullOrWhiteSpace(targetCard.CoverUrl) ? targetCard.CoverUrl : card.CoverUrl,
                PageUrl = targetCard.PageUrl,
                CategoryName = string.IsNullOrWhiteSpace(targetCard.CategoryName) ? _activeCategory.Name : targetCard.CategoryName,
                Author = targetCard.Author,
                IsCollection = targetCard.IsCollection || (_activeDetail?.Aid == targetCard.Aid && _activeDetail.IsCollection),
                IsKoreanManga = card.IsKoreanManga,
                SeriesKey = seriesKey,
                SavedChapters = savedChapters,
                UpdateText = realCollection != null
                    ? realCollection.InfoText
                    : (savedChapters.Count > 1 ? $"已收藏 {savedChapters.Count} 个单集" : targetCard.InfoText),
                ReadStatus = "reading",
                AddedAtUtc = DateTime.UtcNow
            });
            card.IsFavorite = true;
            card.ReadStatus = "reading";
            ShowToast(realCollection != null
                ? $"已收藏整部漫画（合集）：{favTitle}"
                : $"已收藏漫画：{favTitle}");
        }

        _config = _configService.Save(_config);
        SyncCardsWithFavorites(_recommendCards);
        SyncCardsWithFavorites(_searchCards);
        RefreshFavoritesCollection();
        RefreshSettingsDashboard();
        UpdateDetailFavoriteButtonUi();
    }

    private void SyncCardsWithFavorites(IEnumerable<MangaCard> cards)
    {
        var favByAid = _config.FavoriteMangas.ToDictionary(f => f.Aid, StringComparer.Ordinal);
        var favByKoreanKey = _config.FavoriteMangas
            .Where(f => f.IsKoreanManga && !string.IsNullOrEmpty(ResolveNormalizedFavoriteSeriesKey(f)))
            .GroupBy(ResolveNormalizedFavoriteSeriesKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var card in cards)
        {
            FavoriteManga? fav = null;
            if (!favByAid.TryGetValue(card.Aid, out fav) && card.IsKoreanManga)
            {
                var rawTitle = string.IsNullOrWhiteSpace(card.RawTitle) ? card.Title : card.RawTitle;
                var key = MangaMetadataParser.ExtractSeriesKey(rawTitle);
                if (string.IsNullOrEmpty(key) && !string.IsNullOrWhiteSpace(card.SeriesKey))
                {
                    key = MangaMetadataParser.ToSimplifiedChinese(card.SeriesKey).ToLowerInvariant();
                }
                if (!string.IsNullOrEmpty(key)) favByKoreanKey.TryGetValue(key, out fav);
            }

            if (fav != null)
            {
                card.IsFavorite = true;
                card.ReadStatus = fav.ReadStatus;
            }
            else
            {
                card.IsFavorite = false;
            }
        }
    }

    private void UpdateDetailFavoriteButtonUi()
    {
        if (_activeMangaCard == null) return;
        var fav = FindMatchingFavorite(_activeMangaCard);
        var isFav = fav != null;
        _activeMangaCard.IsFavorite = isFav;
        DetailFavIconPath.Data = (Geometry)FindResource(isFav ? "IconHeartFilled" : "IconHeartOutline");
        DetailFavIconPath.Fill = isFav
            ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"))
            : (Brush)FindResource("AccentTextBrush");
        DetailFavText.Text = isFav ? "已收藏" : "收藏漫画";
        DetailReadStatusCombo.Visibility = isFav ? Visibility.Visible : Visibility.Collapsed;

        if (fav != null)
        {
            _isUpdatingReadStatusUi = true;
            foreach (ComboBoxItem item in DetailReadStatusCombo.Items)
            {
                if (string.Equals(item.Tag as string, MangaCard.NormalizeReadStatus(fav.ReadStatus), StringComparison.Ordinal))
                {
                    DetailReadStatusCombo.SelectedItem = item;
                    break;
                }
            }
            _isUpdatingReadStatusUi = false;
        }
    }

    private void RefreshFavoritesCollection()
    {
        var kw = (FavoritesFilterBox.Text ?? "").Trim();
        IEnumerable<FavoriteManga> q = _config.FavoriteMangas;
        if (_selectedFavCategory != "all")
        {
            q = q.Where(f => string.Equals(MangaCard.NormalizeReadStatus(f.ReadStatus), _selectedFavCategory, StringComparison.Ordinal));
        }
        if (!string.IsNullOrEmpty(kw))
        {
            q = q.Where(f => f.Title.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                             f.CategoryName.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }

        q = _favSortByTitle
            ? q.OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase)
            : q.OrderByDescending(f => f.AddedAtUtc);

        _favoriteCards.Clear();
        foreach (var fav in q)
        {
            var card = new MangaCard
            {
                Aid = fav.Aid,
                Title = fav.Title,
                RawTitle = fav.Title,
                CoverUrl = fav.CoverUrl,
                PageUrl = fav.PageUrl,
                CategoryName = fav.CategoryName,
                Author = fav.Author,
                InfoText = fav.UpdateText,
                IsCollection = fav.IsCollection,
                IsKoreanManga = fav.IsKoreanManga,
                SeriesKey = fav.SeriesKey,
                MergedCount = fav.SavedChapters.Count > 1 ? fav.SavedChapters.Count : 1,
                SavedChapters = fav.SavedChapters.Select(c => c.Clone()).ToList(),
                IsFavorite = true,
                ReadStatus = fav.ReadStatus,
                IsCoverLoading = !string.IsNullOrWhiteSpace(fav.CoverUrl)
            };
            if (!string.IsNullOrWhiteSpace(card.CoverUrl) &&
                _cacheService.TryReadCoverBytes(card.CoverUrl, out var bytes))
            {
                SetCardCoverFromBytes(card, bytes);
            }
            _favoriteCards.Add(card);
        }

        FavoritesCountText.Text = $"{_favoriteCards.Count} 部";
        FavoritesEmptyPanel.Visibility = _favoriteCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TriggerMissingCoversFallback(_favoriteCards);
    }

    private void FavCategoryTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is RadioButton rb && rb.Tag is string tag) _selectedFavCategory = tag;
        RefreshFavoritesCollection();
    }

    private void FavoritesFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FavoritesFilterPlaceholder.Visibility = string.IsNullOrEmpty(FavoritesFilterBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RefreshFavoritesCollection();
    }

    private void FavoritesSortBtn_Click(object sender, RoutedEventArgs e)
    {
        _favSortByTitle = !_favSortByTitle;
        FavoritesSortLabel.Text = _favSortByTitle ? "按名称" : "最近收藏";
        RefreshFavoritesCollection();
    }

    private void FavViewMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        var isList = FavViewListRadio.IsChecked == true;
        FavoritesCardsList.Visibility = isList ? Visibility.Collapsed : Visibility.Visible;
        FavoritesListItems.Visibility = isList ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FavoritesAddByUrlBtn_Click(object sender, RoutedEventArgs e)
    {
        FavoritesImportBoxBorder.Visibility = FavoritesImportBoxBorder.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (FavoritesImportBoxBorder.Visibility == Visibility.Visible) FavoritesImportInputBox.Focus();
    }

    private void FavoritesImportCancelBtn_Click(object sender, RoutedEventArgs e)
    {
        FavoritesImportBoxBorder.Visibility = Visibility.Collapsed;
        FavoritesImportInputBox.Text = "";
    }

    private async void FavoritesImportConfirmBtn_Click(object sender, RoutedEventArgs e)
    {
        var raw = (FavoritesImportInputBox.Text ?? "").Trim();
        var aid = WnacgHtmlParser.ExtractAidFromUrl(raw);
        if (string.IsNullOrEmpty(aid))
        {
            ShowToast("请输入有效的漫画链接或数字 AID");
            return;
        }

        try
        {
            var detail = await _browserService.LoadMangaDetailAsync(aid, CancellationToken.None);
            var isKorean = detail.Category.Contains("韓漫", StringComparison.Ordinal) ||
                           detail.Category.Contains("韩漫", StringComparison.Ordinal) ||
                           detail.Tags.Any(t => t.Contains("韓漫", StringComparison.Ordinal) || t.Contains("韩漫", StringComparison.Ordinal));
            var cardTitle = string.IsNullOrWhiteSpace(detail.Title) ? $"漫画 #{aid}" : detail.Title;
            var card = new MangaCard
            {
                Aid = aid,
                Title = cardTitle,
                RawTitle = cardTitle,
                CoverUrl = detail.CoverUrl,
                PageUrl = $"{_config.BaseUrl.TrimEnd('/')}/photos-index-aid-{aid}.html",
                CategoryName = string.IsNullOrWhiteSpace(detail.Category) ? "韩漫" : detail.Category,
                Author = detail.Author,
                InfoText = detail.StatusText,
                IsKoreanManga = isKorean,
                IsCollection = detail.IsCollection,
                SeriesKey = isKorean ? MangaMetadataParser.ExtractSeriesKey(cardTitle) : ""
            };
            if (FindMatchingFavorite(card) == null)
            {
                ToggleFavorite(card);
            }
            FavoritesImportBoxBorder.Visibility = Visibility.Collapsed;
            FavoritesImportInputBox.Text = "";
            ShowToast($"已导入收藏：《{card.Title}》");
        }
        catch (Exception ex)
        {
            ShowToast($"导入失败：{ex.Message}");
        }
    }

    #endregion

    #region Login & Browser Events

    private async void OpenLoginPopupBtn_Click(object sender, RoutedEventArgs e)
    {
        await _browserService.OpenLoginPopupAsync();
    }

    private async void OpenBrowserWindowBtn_Click(object sender, RoutedEventArgs e)
    {
        await _browserService.ShowBrowserWindowAsync(
            "内置浏览器",
            "您可以在此查看页面、处理滑块或 Cloudflare 验证，完成后点击「我已完成，返回主界面」。",
            null);
    }

    private void OnBrowserLoginStateChanged(bool loggedIn, string username, List<MangaCategoryOption> discoveredCats)
    {
        Dispatcher.Invoke(() =>
        {
            if (discoveredCats.Count > 0)
            {
                _categories = discoveredCats;
                if (!_categories.Any(c => c.Id == _activeCategory.Id))
                {
                    _activeCategory = _categories[0];
                }
                _config.DiscoveredKoreanCategories = discoveredCats.Select(c => c.Clone()).ToList();
                _config = _configService.Save(_config);
                RenderCategoryPills();
            }

            var newlyLoggedIn = loggedIn && !_uiLoggedIn;
            _uiLoggedIn = loggedIn;

            RecommendLoginStatusText.Text = loggedIn
                ? $"已登录 · {(string.IsNullOrWhiteSpace(username) ? "有效会话" : username)}"
                : "未登录 · 点击登录";

            if (newlyLoggedIn)
            {
                ShowToast($"登录成功（{(string.IsNullOrWhiteSpace(username) ? "会话已保存" : username)}），现在可以浏览和下载韩漫了");
                if (_currentRecommendAllCards.Count == 0 && _currentView == "recommend")
                {
                    _ = LoadRecommendPageAsync(1, forceRefresh: true);
                }
            }
            RefreshSettingsDashboard();
        });
    }

    private void OnBrowserChallengeDetected(string message)
    {
        Dispatcher.Invoke(() =>
        {
            UpdateRateBadgeUi();
            ShowToast(message);
        });
    }

    #endregion

    #region Sticky Right Panel Helpers

    private void MainPageScroller_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateRightStickyPosition();

    private void MainPageScroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (MainPageScroller.ViewportHeight > 100)
        {
            RightStickyHost.MaxHeight = Math.Max(320.0, MainPageScroller.ViewportHeight - 16.0);
        }
        UpdateRightStickyPosition();
    }

    private void StickyLayoutAnchor_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateRightStickyPosition();

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject? ancestor)
    {
        if (ancestor == null) return false;
        while (node != null)
        {
            if (ReferenceEquals(node, ancestor)) return true;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private void RightStickyHost_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DownloadQueueBox != null && IsDescendantOf(e.OriginalSource as DependencyObject, DownloadQueueBox))
        {
            if (DownloadQueueScroller != null && DownloadQueueScroller.ScrollableHeight > 0.5)
            {
                var targetQueueOffset = Math.Clamp(
                    DownloadQueueScroller.VerticalOffset - e.Delta * 0.65,
                    0,
                    DownloadQueueScroller.ScrollableHeight);
                DownloadQueueScroller.ScrollToVerticalOffset(targetQueueOffset);
            }
            // Isolate download queue wheel scrolling so it never leaks to the outer page.
            e.Handled = true;
            return;
        }

        var canScrollDown = e.Delta < 0 && RightStickyHost.VerticalOffset < RightStickyHost.ScrollableHeight - 0.5;
        var canScrollUp = e.Delta > 0 && RightStickyHost.VerticalOffset > 0.5;
        if (canScrollDown || canScrollUp) return;

        e.Handled = true;
        var targetOffset = Math.Clamp(MainPageScroller.VerticalOffset - e.Delta * 0.85, 0, MainPageScroller.ScrollableHeight);
        MainPageScroller.ScrollToVerticalOffset(targetOffset);
    }

    private void UpdateRightStickyPosition()
    {
        if (RightStickyHost == null || RightStickyTransform == null || MainPageScroller == null || MainPageContent == null)
        {
            return;
        }
        var scrollOffset = MainPageScroller.VerticalOffset;
        var viewportH = MainPageScroller.ViewportHeight;
        if (viewportH <= 0) return;

        var topOrigin = 0.0;
        if (StatusBanner != null && StatusBanner.Visibility == Visibility.Visible)
        {
            topOrigin = StatusBanner.ActualHeight + StatusBanner.Margin.Bottom;
        }
        var panelH = RightStickyHost.ActualHeight;
        var maxContainerH = WorkspaceGrid.ActualHeight;
        var maxShift = Math.Max(0.0, maxContainerH - panelH);
        var desiredTopInScroller = scrollOffset + Math.Max(0.0, (viewportH - panelH) / 2.0) - MainPageContent.Margin.Top;
        var targetY = Math.Clamp(desiredTopInScroller - topOrigin, 0.0, maxShift);
        RightStickyTransform.Y = targetY;
    }

    #endregion
}
