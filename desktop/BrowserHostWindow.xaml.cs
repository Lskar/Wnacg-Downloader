using System;
using System.ComponentModel;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;

namespace WnacgMangaApp;

public partial class BrowserHostWindow : Window
{
    private bool _allowRealClose;

    public BrowserHostWindow()
    {
        InitializeComponent();
        Left = -32000;
        Top = -32000;
        ShowInTaskbar = false;
        Opacity = 0;
    }

    public WebView2 BrowserControl => WebView;

    public event EventHandler? AutoFillRequested;
    public event EventHandler? GoLoginRequested;
    public event EventHandler? OpenDownloadDirRequested;
    public event EventHandler? DoneRequested;

    public void PrepareOffscreenForInit()
    {
        if (!IsVisible)
        {
            ShowActivated = false;
            ShowInTaskbar = false;
            Opacity = 0;
            Left = -32000;
            Top = -32000;
            Show();
        }
    }

    public void ShowInteractive(Window? owner, string badge, string instruction)
    {
        ModeBadgeText.Text = string.IsNullOrWhiteSpace(badge) ? "内置浏览器" : badge;
        InstructionText.Text = string.IsNullOrWhiteSpace(instruction)
            ? "请在下方网页完成操作后点击「我已完成，返回主界面」。"
            : instruction;

        if (owner != null && owner.IsLoaded && owner.WindowState != WindowState.Minimized)
        {
            var centerX = owner.Left + (owner.ActualWidth - Width) / 2.0;
            var centerY = owner.Top + (owner.ActualHeight - Height) / 2.0;
            Left = Math.Max(SystemParameters.VirtualScreenLeft + 16, centerX);
            Top = Math.Max(SystemParameters.VirtualScreenTop + 16, centerY);
        }
        else
        {
            Left = (SystemParameters.WorkArea.Width - Width) / 2.0 + SystemParameters.WorkArea.Left;
            Top = (SystemParameters.WorkArea.Height - Height) / 2.0 + SystemParameters.WorkArea.Top;
        }

        ShowInTaskbar = true;
        Opacity = 1;
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void HideToBackground()
    {
        ShowInTaskbar = false;
        Opacity = 0;
        Left = -32000;
        Top = -32000;
    }

    public void UpdateUrlDisplay(string? url)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => CurrentUrlText.Text = string.IsNullOrWhiteSpace(url) ? "about:blank" : url);
            return;
        }
        CurrentUrlText.Text = string.IsNullOrWhiteSpace(url) ? "about:blank" : url;
    }

    public void AllowCloseAndDispose()
    {
        _allowRealClose = true;
        try { WebView.Dispose(); } catch { /* ignore */ }
        Close();
    }

    private void BrowserHostWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowRealClose)
        {
            e.Cancel = true;
            HideToBackground();
            DoneRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void AutoFillBtn_Click(object sender, RoutedEventArgs e) =>
        AutoFillRequested?.Invoke(this, EventArgs.Empty);

    private void GoLoginBtn_Click(object sender, RoutedEventArgs e) =>
        GoLoginRequested?.Invoke(this, EventArgs.Empty);

    private void OpenDownloadDirBtn_Click(object sender, RoutedEventArgs e) =>
        OpenDownloadDirRequested?.Invoke(this, EventArgs.Empty);

    private void DoneBtn_Click(object sender, RoutedEventArgs e) =>
        DoneRequested?.Invoke(this, EventArgs.Empty);
}
