using System.Windows;

namespace Lim.Desktop.App.Localization;

public static class AppLocalization
{
    public static string CurrentLanguage { get; private set; } = "vi";
    public static bool IsEnglish => string.Equals(CurrentLanguage, "en", StringComparison.OrdinalIgnoreCase);
    public static string T(string vi, string en) => IsEnglish ? en : vi;

    public static void ApplyLanguage(string? language)
    {
        string normalized = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";
        CurrentLanguage = normalized;

        System.Windows.Application? app = System.Windows.Application.Current;
        if (app is null)
        {
            return;
        }

        Uri source = new($"pack://application:,,,/Resources/Strings.{normalized}.xaml", UriKind.Absolute);
        ResourceDictionary newDict = new() { Source = source };

        var merged = app.Resources.MergedDictionaries;
        ResourceDictionary? existing = merged.FirstOrDefault(d =>
            d.Source is not null &&
            d.Source.OriginalString.Contains("Resources/Strings.", StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            int idx = merged.IndexOf(existing);
            merged[idx] = newDict;
        }
        else
        {
            merged.Add(newDict);
        }
    }

    public static string Get(string key, string fallback = "")
    {
        System.Windows.Application? app = System.Windows.Application.Current;
        if (app is not null && app.TryFindResource(key) is string s)
        {
            return s;
        }
        return fallback;
    }
}
