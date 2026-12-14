using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace WnacgMangaApp;

public partial class App : Application
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                var logPath = Path.Combine(Services.ConfigService.ResolveDataDirectory(), "crash.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] UI Exception: {args.Exception}\r\n\r\n");
            }
            catch
            {
                // Ignore logging errors
            }

            try
            {
                MessageBox.Show(
                    $"发生未预期错误，已拦截防止闪退：\n{args.Exception.Message}",
                    "韩漫下载助手",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch
            {
                // Ignore UI dialog errors
            }

            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
        };
    }

    public static void ApplyTheme(string themeName)
    {
        var isLight = string.Equals(themeName, "Light", StringComparison.OrdinalIgnoreCase);
        var dicts = Current.Resources.MergedDictionaries;
        if (dicts.Count > 0)
        {
            dicts[0] = new ResourceDictionary
            {
                Source = new Uri(isLight ? "Resources/LightTheme.xaml" : "Resources/DarkTheme.xaml", UriKind.Relative)
            };
        }

        foreach (Window win in Current.Windows)
        {
            ApplyWindowTitleBarTheme(win, !isLight);
        }
    }

    public static void ApplyWindowTitleBarTheme(Window window, bool isDark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var useDark = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
            var cornerPref = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows versions
        }
    }
}
