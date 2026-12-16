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

    public static void Apply(string? language)
    {
        Language = string.Equals(language, English, StringComparison.OrdinalIgnoreCase) ? English : Chinese;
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

        var replacement = new ResourceDictionary
        {
            Source = new Uri($"Themes/Strings.{Language}.xaml", UriKind.Relative)
        };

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
        if (Application.Current?.TryFindResource(key) is string value)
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