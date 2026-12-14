using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WnacgMangaApp.Services;

namespace WnacgMangaApp;

public partial class MainWindow
{
    private DispatcherTimer? _bentoFeedbackTimer;

    private void RefreshSettingsDashboard()
    {
        SettingsFavCountText.Text = _config.FavoriteMangas.Count.ToString();
        SettingsQueueCountText.Text = _downloadQueue.Count.ToString();

        var hasCreds = !string.IsNullOrWhiteSpace(_config.LoginUsername) &&
                       !string.IsNullOrWhiteSpace(_config.LoginPasswordProtected);
        var loginLabel = _browserService.IsLoggedIn ? "已登录" : (hasCreds ? "已保存加密凭据" : "未配置凭据");
        var riskSummary = !_config.RiskControlEnabled
            ? "防风控已关闭 (极速模式)"
            : (!_config.AnyRiskControlEnabled
                ? "极速模式"
                : $"防风控开启 · {_config.MaxRequestsPerMinute}/min · 下载 {_rateGuard.GetRecentHourlyDownloadCount()}/{_config.MaxDownloadsPerHour}/h");
        SettingsAccountSummaryText.Text = $"{loginLabel} · {riskSummary}";

        SettingsDownloadDirSummaryText.Text = _config.DownloadPresets.Count > 0
            ? $"{_config.DownloadDirectory}（含 {_config.DownloadPresets.Count} 个自定义配置）"
            : _config.DownloadDirectory;
        SettingsHistorySummaryText.Text = $"共 {_config.SearchHistory.Count} 条记录 · 点击清空";
        SettingsBackupSummaryText.Text = $"已收藏 {_config.FavoriteMangas.Count} 部 · 已下载记录 {_config.DownloadedChapterAids.Count} 项";
        SettingsBackupStatsText.Text =
            $"收藏漫画 {_config.FavoriteMangas.Count} 部 · 搜索记录 {_config.SearchHistory.Count} 条 · 下载位置与防风控配置（备份自动剔除加密密码）";
        SettingsBackupPathText.Text = $"配置文件位置：{_configService.ConfigPath}";

        UpdateCacheSummaryAsync();
        SetLoginUserBox.Text = _config.LoginUsername;

        _isUpdatingRiskUi = true;
        SetRiskControlEnabledCheck.IsChecked = _config.RiskControlEnabled;
        SetRiskRecommendDiskCacheCheck.IsChecked = _config.RiskControlRecommendDiskCache;
        SetRiskBrowsePacingCheck.IsChecked = _config.RiskControlBrowsePacing;
        SetRiskDownloadThrottleCheck.IsChecked = _config.RiskControlDownloadThrottle;
        SetRiskCircuitBreakerCheck.IsChecked = _config.RiskControlCircuitBreaker;
        _isUpdatingRiskUi = false;
        UpdateRiskControlToggleVisualState();
        UpdateRiskControlIcons();

        SetMinBrowseDelayBox.Text = _config.MinBrowseDelayMs.ToString();
        SetMaxBrowseDelayBox.Text = _config.MaxBrowseDelayMs.ToString();
        SetMinDownloadDelayBox.Text = _config.MinDownloadDelayMs.ToString();
        SetMaxDownloadDelayBox.Text = _config.MaxDownloadDelayMs.ToString();
        SetMaxReqPerMinBox.Text = _config.MaxRequestsPerMinute.ToString();
        SetMaxDownloadsPerHourBox.Text = _config.MaxDownloadsPerHour.ToString();

        SetDownloadDirBox.Text = _config.DownloadDirectory;
        SetCreateSubfolderCheck.IsChecked = _config.CreateMangaSubfolder;
        RenderSettingsDownloadPresetsList();

        SetBaseUrlBox.Text = _config.BaseUrl;
        SetProxyUrlBox.Text = _config.ProxyUrl;
        SetTimeoutBox.Text = _config.TimeoutSeconds.ToString();
        SetProxySystemRadio.IsChecked = _config.ProxyMode == "system";
        SetProxyCustomRadio.IsChecked = _config.ProxyMode == "custom";
        SetProxyDirectRadio.IsChecked = _config.ProxyMode == "direct";
        UpdateInlineProxyFieldState();

        SettingsLogPreviewBox.Text = _logger.ReadTail();
        SettingsLogPreviewBox.ScrollToEnd();
    }

    private async void UpdateCacheSummaryAsync()
    {
        var stats = await Task.Run(() => _cacheService.GetStats());
        if (!IsLoaded) return;
        SettingsCacheSummaryText.Text = stats.PageCount == 0 && stats.CoverCount == 0
            ? "暂无本地缓存 · 点击清理"
            : $"{stats.PageCount} 页列表 · {stats.CoverCount} 张海报 ({PosterCacheService.FormatBytes(stats.TotalBytes)})";
    }

    private void ShowSettingsSubPanel(StackPanel? target)
    {
        SettingsBentoHome.Visibility = target == null ? Visibility.Visible : Visibility.Collapsed;
        SettingsAccountPanel.Visibility = target == SettingsAccountPanel ? Visibility.Visible : Visibility.Collapsed;
        SettingsDownloadDirPanel.Visibility = target == SettingsDownloadDirPanel ? Visibility.Visible : Visibility.Collapsed;
        SettingsNetworkPanel.Visibility = target == SettingsNetworkPanel ? Visibility.Visible : Visibility.Collapsed;
        SettingsQueueLogPanel.Visibility = target == SettingsQueueLogPanel ? Visibility.Visible : Visibility.Collapsed;
        SettingsBackupPanel.Visibility = target == SettingsBackupPanel ? Visibility.Visible : Visibility.Collapsed;
        SettingsPageScroller.ScrollToTop();
    }

    private void SettingsSubBackBtn_Click(object sender, RoutedEventArgs e)
    {
        ShowSettingsSubPanel(null);
        RefreshSettingsDashboard();
    }

    private void OpenSettingsAccountBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshSettingsDashboard();
        SettingsAccountFeedbackBorder.Visibility = Visibility.Collapsed;
        ShowSettingsSubPanel(SettingsAccountPanel);
    }

    private void OpenSettingsDownloadDirBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshSettingsDashboard();
        SettingsDownloadDirFeedbackBorder.Visibility = Visibility.Collapsed;
        ShowSettingsSubPanel(SettingsDownloadDirPanel);
    }

    private void OpenSettingsNetworkBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshSettingsDashboard();
        SettingsNetworkFeedbackBorder.Visibility = Visibility.Collapsed;
        ShowSettingsSubPanel(SettingsNetworkPanel);
    }

    private void OpenSettingsQueueLogBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshSettingsDashboard();
        ShowSettingsSubPanel(SettingsQueueLogPanel);
    }

    private void OpenSettingsBackupBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshSettingsDashboard();
        SettingsBackupFeedbackBorder.Visibility = Visibility.Collapsed;
        ShowSettingsSubPanel(SettingsBackupPanel);
    }

    private void ThemeToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.Theme = string.Equals(_config.Theme, "Light", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";
        _config = _configService.Save(_config);
        ApplyCurrentTheme();
        ShowToast(_config.Theme == "Dark" ? "已切换为深色模式" : "已切换为浅色模式");
    }

    private void OpenDataDirBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.GetDirectoryName(_configService.ConfigPath) ?? ConfigService.ResolveDataDirectory();
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowBentoFeedback($"无法打开配置目录：{ex.Message}", isError: true);
        }
    }

    private void SettingsClearHistoryBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.SearchHistory.Clear();
        _config = _configService.Save(_config);
        RenderHistoryList();
        RefreshSettingsDashboard();
        ShowBentoFeedback("已清空全部搜索历史记录。", isError: false);
    }

    private async void ClearCacheBtn_Click(object sender, RoutedEventArgs e)
    {
        _browserService.ClearSearchCache();
        await Task.Run(() => _cacheService.ClearAll());
        RefreshSettingsDashboard();
        ShowBentoFeedback("已清理本地分页、搜索缓存与海报图片缓存。", isError: false);
    }

    private void ResetCircuitBreakerBtn_Click(object sender, RoutedEventArgs e)
    {
        _rateGuard.ResetCircuitBreaker();
        UpdateRateBadgeUi();
        SetFeedbackBanner(SettingsAccountFeedbackBorder, SettingsAccountFeedbackText, "已重置熔断冷却状态。", isError: false);
    }

    private void RiskControlToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isUpdatingRiskUi || _isInitializingUi) return;

        _config.RiskControlEnabled = SetRiskControlEnabledCheck.IsChecked == true;
        _config.RiskControlRecommendDiskCache = SetRiskRecommendDiskCacheCheck.IsChecked == true;
        _config.RiskControlBrowsePacing = SetRiskBrowsePacingCheck.IsChecked == true;
        _config.RiskControlDownloadThrottle = SetRiskDownloadThrottleCheck.IsChecked == true;
        _config.RiskControlCircuitBreaker = SetRiskCircuitBreakerCheck.IsChecked == true;

        SaveAndSyncConfig();
        if (!_config.EffectiveCircuitBreaker)
        {
            _rateGuard.ResetCircuitBreaker();
        }
        if (!_config.EffectiveRecommendDiskCache || !_config.EffectiveBrowsePacing)
        {
            _browserService.ClearSearchCache();
        }

        UpdateRiskControlToggleVisualState();
        UpdateRateBadgeUi();
        UpdateChapterPagesBarUi();

        var hasCreds = !string.IsNullOrWhiteSpace(_config.LoginUsername) &&
                       !string.IsNullOrWhiteSpace(_config.LoginPasswordProtected);
        var loginLabel = _browserService.IsLoggedIn ? "已登录" : (hasCreds ? "已保存加密凭据" : "未配置凭据");
        var riskSummary = !_config.RiskControlEnabled
            ? "防风控已关闭 (极速模式)"
            : (!_config.AnyRiskControlEnabled
                ? "极速模式"
                : $"防风控开启 · {_config.MaxRequestsPerMinute}/min · 下载 {_rateGuard.GetRecentHourlyDownloadCount()}/{_config.MaxDownloadsPerHour}/h");
        SettingsAccountSummaryText.Text = $"{loginLabel} · {riskSummary}";

        SetFeedbackBanner(
            SettingsAccountFeedbackBorder,
            SettingsAccountFeedbackText,
            _config.AnyRiskControlEnabled
                ? "防风控开关已立即生效并保存。"
                : "已立即切换为极速模式（防风控保护已关闭，下次重启推荐页将重新加载）。",
            isError: false);
    }

    private void UpdateRiskControlToggleVisualState()
    {
        if (SetRiskControlEnabledCheck == null || SetRiskControlSubPanel == null) return;
        var masterOn = SetRiskControlEnabledCheck.IsChecked == true;
        SetRiskControlSubPanel.IsEnabled = masterOn;
        SetRiskControlSubPanel.Opacity = masterOn ? 1.0 : 0.45;
        SetRiskControlOffWarning.Visibility = masterOn ? Visibility.Collapsed : Visibility.Visible;

        var anyPacingOn = masterOn && (SetRiskBrowsePacingCheck.IsChecked == true || SetRiskDownloadThrottleCheck.IsChecked == true);
        SetRiskParamsPanel.Opacity = anyPacingOn ? 1.0 : 0.5;
    }

    private void SaveAccountSettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(SetMinBrowseDelayBox.Text.Trim(), out var minBrowse) ||
            !int.TryParse(SetMaxBrowseDelayBox.Text.Trim(), out var maxBrowse) ||
            !int.TryParse(SetMinDownloadDelayBox.Text.Trim(), out var minDl) ||
            !int.TryParse(SetMaxDownloadDelayBox.Text.Trim(), out var maxDl) ||
            !int.TryParse(SetMaxReqPerMinBox.Text.Trim(), out var maxReq) ||
            !int.TryParse(SetMaxDownloadsPerHourBox.Text.Trim(), out var maxPerHour))
        {
            SetFeedbackBanner(SettingsAccountFeedbackBorder, SettingsAccountFeedbackText, "延时与请求/下载上限必须为整数。", isError: true);
            return;
        }

        _config.LoginUsername = SetLoginUserBox.Text.Trim();
        if (!string.IsNullOrEmpty(SetLoginPassBox.Password))
        {
            _config.LoginPasswordProtected = CredentialProtector.Protect(SetLoginPassBox.Password);
            SetLoginPassBox.Clear();
        }
        _config.RiskControlEnabled = SetRiskControlEnabledCheck.IsChecked == true;
        _config.RiskControlRecommendDiskCache = SetRiskRecommendDiskCacheCheck.IsChecked == true;
        _config.RiskControlBrowsePacing = SetRiskBrowsePacingCheck.IsChecked == true;
        _config.RiskControlDownloadThrottle = SetRiskDownloadThrottleCheck.IsChecked == true;
        _config.RiskControlCircuitBreaker = SetRiskCircuitBreakerCheck.IsChecked == true;

        _config.MinBrowseDelayMs = minBrowse;
        _config.MaxBrowseDelayMs = maxBrowse;
        _config.MinDownloadDelayMs = minDl;
        _config.MaxDownloadDelayMs = maxDl;
        _config.MaxRequestsPerMinute = maxReq;
        _config.MaxDownloadsPerHour = maxPerHour;

        SaveAndSyncConfig();
        if (!_config.EffectiveCircuitBreaker)
        {
            _rateGuard.ResetCircuitBreaker();
        }
        UpdateRateBadgeUi();
        RefreshSettingsDashboard();
        SetFeedbackBanner(
            SettingsAccountFeedbackBorder,
            SettingsAccountFeedbackText,
            _config.AnyRiskControlEnabled
                ? "账号与防风控配置已保存（密码已通过 DPAPI 加密）。"
                : "设置已保存：当前处于极速模式（防风控保护已关闭，下次启动推荐页将重新加载）。",
            isError: false);
    }

    private void InlineBrowseDownloadDirBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择默认漫画下载文件夹",
            InitialDirectory = Directory.Exists(SetDownloadDirBox.Text) ? SetDownloadDirBox.Text : ConfigService.GetDefaultDownloadDirectory()
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            SetDownloadDirBox.Text = dialog.FolderName;
        }
    }

    private void SaveDownloadDirSettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = ConfigService.NormalizeDownloadDirectory(SetDownloadDirBox.Text);
            Directory.CreateDirectory(dir);
            _config.DownloadDirectory = dir;
            _config.CreateMangaSubfolder = SetCreateSubfolderCheck.IsChecked == true;
            SaveAndSyncConfig();
            RefreshDetailSavePathUi();
            RefreshSettingsDashboard();
            SetFeedbackBanner(SettingsDownloadDirFeedbackBorder, SettingsDownloadDirFeedbackText, $"默认下载目录已保存：{dir}", isError: false);
        }
        catch (Exception ex)
        {
            SetFeedbackBanner(SettingsDownloadDirFeedbackBorder, SettingsDownloadDirFeedbackText, $"保存失败：{ex.Message}", isError: true);
        }
    }

    private void SettingsBrowseNewPresetDirBtn_Click(object sender, RoutedEventArgs e)
    {
        var initial = Directory.Exists(SetNewPresetDirBox.Text) ? SetNewPresetDirBox.Text : _config.DownloadDirectory;
        var dialog = new OpenFolderDialog
        {
            Title = "选择该配置对应的下载保存位置",
            InitialDirectory = Directory.Exists(initial) ? initial : ConfigService.GetDefaultDownloadDirectory()
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            SetNewPresetDirBox.Text = dialog.FolderName;
        }
    }

    private void SettingsAddPresetBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = (SetNewPresetNameBox.Text ?? "").Trim();
        var dir = (SetNewPresetDirBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(name))
        {
            SetFeedbackBanner(SettingsDownloadDirFeedbackBorder, SettingsDownloadDirFeedbackText, "请输入下载配置名称。", isError: true);
            return;
        }
        if (string.IsNullOrEmpty(dir))
        {
            SetFeedbackBanner(SettingsDownloadDirFeedbackBorder, SettingsDownloadDirFeedbackText, "请选择或填写下载保存位置。", isError: true);
            return;
        }

        try
        {
            var preset = CreateAndSaveDownloadPreset(name, dir, mapToMangaKey: null);
            SetNewPresetNameBox.Text = "";
            SetNewPresetDirBox.Text = "";
            RefreshDetailSavePathUi();
            RefreshSettingsDashboard();
            SetFeedbackBanner(SettingsDownloadDirFeedbackBorder, SettingsDownloadDirFeedbackText, $"已新增下载配置「{preset.Name}」-> {preset.Directory}", isError: false);
        }
        catch (Exception ex)
        {
            SetFeedbackBanner(SettingsDownloadDirFeedbackBorder, SettingsDownloadDirFeedbackText, $"新增配置失败：{ex.Message}", isError: true);
        }
    }

    private void RenderSettingsDownloadPresetsList()
    {
        if (SettingsPresetsListHost == null) return;
        SettingsPresetsListHost.Children.Clear();
        SettingsPresetsEmptyText.Visibility = _config.DownloadPresets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var preset in _config.DownloadPresets)
        {
            var row = new Border
            {
                Background = (Brush)FindResource("BgSoftBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushTheme"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            info.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextBrush")
            });
            info.Children.Add(new TextBlock
            {
                Text = preset.Directory,
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(info, 0);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var openBtn = new Button
            {
                Style = (Style)FindResource("SmallActionButtonStyle"),
                Content = "打开目录",
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 0)
            };
            var dirCopy = preset.Directory;
            openBtn.Click += (_, _) => _browserService.OpenDownloadDirectoryInExplorer(dirCopy);

            var delBtn = new Button
            {
                Style = (Style)FindResource("SmallActionButtonStyle"),
                Content = "删除",
                Padding = new Thickness(10, 5, 10, 5),
                Tag = preset.Id
            };
            var idCopy = preset.Id;
            var nameCopy = preset.Name;
            delBtn.Click += (_, _) =>
            {
                _config.DownloadPresets.RemoveAll(p => string.Equals(p.Id, idCopy, StringComparison.Ordinal));
                var staleKeys = _config.MangaDownloadPresetMap
                    .Where(kv => string.Equals(kv.Value, idCopy, StringComparison.Ordinal))
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var k in staleKeys) _config.MangaDownloadPresetMap.Remove(k);
                SaveAndSyncConfig();
                RefreshDetailSavePathUi();
                RefreshSettingsDashboard();
                SetFeedbackBanner(SettingsDownloadDirFeedbackBorder, SettingsDownloadDirFeedbackText, $"已删除下载配置「{nameCopy}」", isError: false);
            };

            actions.Children.Add(openBtn);
            actions.Children.Add(delBtn);
            Grid.SetColumn(actions, 1);

            grid.Children.Add(info);
            grid.Children.Add(actions);
            row.Child = grid;
            SettingsPresetsListHost.Children.Add(row);
        }
    }

    private void InlineMirrorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url) SetBaseUrlBox.Text = url;
    }

    private void InlineProxyPreset_Click(object sender, RoutedEventArgs e)
    {
        SetProxyCustomRadio.IsChecked = true;
        if (sender is Button btn && btn.Tag is string proxy) SetProxyUrlBox.Text = proxy;
        UpdateInlineProxyFieldState();
    }

    private void InlineProxyMode_Changed(object sender, RoutedEventArgs e) => UpdateInlineProxyFieldState();

    private void UpdateInlineProxyFieldState()
    {
        if (SetProxyUrlBox == null || SetProxyCustomRadio == null) return;
        var isCustom = SetProxyCustomRadio.IsChecked == true;
        SetProxyUrlBox.IsEnabled = isCustom;
        SetProxyPresetsPanel.Opacity = isCustom ? 1.0 : 0.5;
    }

    private void SaveNetworkSettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _config.BaseUrl = ConfigService.NormalizeBaseUrl(SetBaseUrlBox.Text);
            _config.ProxyMode = SetProxyCustomRadio.IsChecked == true ? "custom"
                : (SetProxyDirectRadio.IsChecked == true ? "direct" : "system");
            _config.ProxyUrl = _config.ProxyMode == "custom" ? ConfigService.NormalizeProxyUrl(SetProxyUrlBox.Text) : "";
            if (!int.TryParse(SetTimeoutBox.Text.Trim(), out var timeout) || timeout < 5 || timeout > 120)
            {
                throw new ArgumentException("超时时间需为 5 到 120 之间的整数");
            }
            _config.TimeoutSeconds = timeout;
            _config = _configService.Save(_config);
            RefreshSettingsDashboard();
            SetFeedbackBanner(SettingsNetworkFeedbackBorder, SettingsNetworkFeedbackText, "网络与镜像设置已保存。", isError: false);
        }
        catch (Exception ex)
        {
            SetFeedbackBanner(SettingsNetworkFeedbackBorder, SettingsNetworkFeedbackText, ex.Message, isError: true);
        }
    }

    private async void TestInlineConnectionBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ShowBentoFeedback("正在通过内置浏览器单次检测站点连通性...", isError: false);
            var (ok, logged, msg) = await _browserService.TestConnectionAsync(CancellationToken.None);
            ShowBentoFeedback(msg, isError: !ok);
            SetFeedbackBanner(SettingsNetworkFeedbackBorder, SettingsNetworkFeedbackText, msg, isError: !ok);
            UpdateRateBadgeUi();
        }
        catch (Exception ex)
        {
            ShowBentoFeedback(ex.Message, isError: true);
            SetFeedbackBanner(SettingsNetworkFeedbackBorder, SettingsNetworkFeedbackText, ex.Message, isError: true);
        }
    }

    private void ExportBackupBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出韩漫下载助手备份",
            Filter = "JSON 备份文件 (*.json)|*.json",
            FileName = $"wnacg-manga-backup-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            _configService.ExportBackup(dialog.FileName, _config, "1.0.0");
            ShowBentoFeedback($"备份已导出：{dialog.FileName}", isError: false);
            SetFeedbackBanner(SettingsBackupFeedbackBorder, SettingsBackupFeedbackText, $"备份已导出：{dialog.FileName}", isError: false);
        }
        catch (Exception ex)
        {
            ShowBentoFeedback($"导出失败：{ex.Message}", isError: true);
            SetFeedbackBanner(SettingsBackupFeedbackBorder, SettingsBackupFeedbackText, $"导出失败：{ex.Message}", isError: true);
        }
    }

    private void QuickRestoreBackupBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshSettingsDashboard();
        ShowSettingsSubPanel(SettingsBackupPanel);
        ImportBackupBtn_Click(sender, e);
    }

    private void ImportBackupBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择备份或配置文件恢复",
            Filter = "JSON 备份文件 (*.json)|*.json|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var pkg = ConfigService.ReadBackupFile(dialog.FileName);
            var mergeOnly = RestoreModeMergeRadio.IsChecked == true;
            var (restored, favCount, histCount, safetyPath) = _configService.RestoreFromBackup(pkg, _config, mergeOnly);
            _config = restored;
            _browserService.SyncConfig(_config);
            ApplyCurrentTheme();
            RefreshFavoritesCollection();
            RenderHistoryList();
            RefreshDetailSavePathUi();
            RefreshSettingsDashboard();

            var msg = mergeOnly
                ? $"合并完成：新增 {favCount} 部收藏、{histCount} 条搜索记录。安全快照：{safetyPath}"
                : $"完整恢复完成：共 {favCount} 部收藏、{histCount} 条搜索记录。安全快照：{safetyPath}";
            SetFeedbackBanner(SettingsBackupFeedbackBorder, SettingsBackupFeedbackText, msg, isError: false);
            ShowBentoFeedback(msg, isError: false);
        }
        catch (Exception ex)
        {
            SetFeedbackBanner(SettingsBackupFeedbackBorder, SettingsBackupFeedbackText, $"恢复失败：{ex.Message}", isError: true);
        }
    }

    private void ShowBentoFeedback(string text, bool isError)
    {
        SetFeedbackBanner(SettingsBentoFeedbackBorder, SettingsBentoFeedbackText, text, isError);
        _bentoFeedbackTimer?.Stop();
        _bentoFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _bentoFeedbackTimer.Tick += (_, _) =>
        {
            _bentoFeedbackTimer?.Stop();
            SettingsBentoFeedbackBorder.Visibility = Visibility.Collapsed;
        };
        _bentoFeedbackTimer.Start();
    }

    private void SetFeedbackBanner(Border border, TextBlock tb, string text, bool isError)
    {
        border.Visibility = Visibility.Visible;
        tb.Text = text;
        border.Background = (Brush)FindResource(isError ? "RoseSoftBrush" : "GreenSoftBrush");
        border.BorderBrush = (Brush)FindResource(isError ? "RoseBrush" : "AccentBorderBrush");
        tb.Foreground = (Brush)FindResource(isError ? "RoseBrush" : "AccentTextBrush");
    }
}
