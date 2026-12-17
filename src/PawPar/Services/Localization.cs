using System.Globalization;
using System.Windows;

namespace PawPar.Services;

/// <summary>
/// Lightweight localization: string resources live in Themes/Strings.zh.xaml and Strings.en.xaml.
/// XAML uses {DynamicResource L.*}; code-behind uses Loc.T("L.*").
/// </summary>
public static class Loc
{
    public const string Chinese = "zh";
    public const string English = "en";

    public static string Language { get; private set; } = Chinese;

    public static bool IsEnglish => Language == English;

    private static volatile IReadOnlyDictionary<string, string>? _strings;

    public static void Apply(string? language)
    {
        Language = string.Equals(language, English, StringComparison.OrdinalIgnoreCase) ? English : Chinese;

        // Load into a plain dictionary so background threads (for example par2 output
        // parsing) can translate phase names without touching WPF resources off the UI thread.
        var replacement = new ResourceDictionary
        {
            Source = new Uri($"/PawPar;component/Themes/Strings.{Language}.xaml", UriKind.Relative)
        };
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in replacement.Keys)
        {
            if (key is string name && replacement[name] is string value)
            {
                strings[name] = value;
            }
        }

        _strings = strings;

        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var dictionaries = app.Resources.MergedDictionaries;
        var index = -1;
        for (var i = 0; i < dictionaries.Count; i++)
        {
            var source = dictionaries[i].Source?.OriginalString ?? "";
            if (source.Contains("Themes/Strings.", StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        if (index >= 0)
        {
            dictionaries[index] = replacement;
        }
        else
        {
            dictionaries.Add(replacement);
        }
    }

    public static string T(string key)
    {
        var strings = _strings;
        if (strings is not null && strings.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var app = Application.Current;
        if (app is not null && app.Dispatcher.CheckAccess() && app.TryFindResource(key) is string value)
        {
            return value;
        }

        return key;
    }

    public static string T(string key, params object?[] args)
    {
        var format = T(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, format, args);
        }
        catch (FormatException)
        {
            return format;
        }
    }
}