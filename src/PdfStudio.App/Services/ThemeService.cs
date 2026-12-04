using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using PdfStudio.Core.Models;

namespace PdfStudio.App.Services;

public static class ThemeService
{
    private const string LightThemePath = "Themes/Theme.Light.xaml";
    private const string DarkThemePath = "Themes/Theme.Dark.xaml";
    private const int DwmwaUseImmersiveDarkMode = 20;

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PdfStudio",
        "appearance.json");

    public static bool IsDarkMode { get; private set; }

    public static AppearanceSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppearanceSettings>(json);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch { }

        return new AppearanceSettings();
    }

    public static void SaveSettings(AppearanceSettings settings)
    {
        try
        {
            string? dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch { }
    }

    public static void ApplyTheme(bool isDark)
    {
        IsDarkMode = isDark;
        if (Application.Current is null) return;

        var merged = Application.Current.Resources.MergedDictionaries;
        var newDict = new ResourceDictionary
        {
            Source = new Uri(isDark ? DarkThemePath : LightThemePath, UriKind.Relative)
        };

        int existingIndex = -1;
        for (int i = 0; i < merged.Count; i++)
        {
            string? src = merged[i].Source?.OriginalString;
            if (src is not null
                && (src.Contains("Theme.Light.xaml", StringComparison.OrdinalIgnoreCase)
                    || src.Contains("Theme.Dark.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
            merged[existingIndex] = newDict;
        else
            merged.Insert(0, newDict);

        foreach (Window win in Application.Current.Windows)
            ApplyWindowDarkChrome(win, isDark);
    }

    public static void ApplyWindowDarkChrome(Window window, bool isDark)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int useDark = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}