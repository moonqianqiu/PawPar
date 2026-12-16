using System.Windows;
using Microsoft.Win32;

namespace PawPar.Services;

public enum AppTheme
{
    System,
    Light,
    Dark
}

public static class ThemeManager
{
    private static ResourceDictionary? _palette;

    public static AppTheme Current { get; private set; } = AppTheme.System;

    public static bool IsDark { get; private set; }

    public static event Action<bool>? EffectiveThemeChanged;

    public static void Apply(AppTheme theme)
    {
        Current = theme;
        var app = Application.Current;
        if (app is not null)
        {
            app.ThemeMode = theme switch
            {
                AppTheme.Light => ThemeMode.Light,
                AppTheme.Dark => ThemeMode.Dark,
                _ => ThemeMode.System
            };
        }

        var dark = theme switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => IsSystemDark()
        };

        IsDark = dark;
        SwapPalette(dark);
        EffectiveThemeChanged?.Invoke(dark);
    }

    /// <summary>Re-checks the system light/dark setting when following the system theme.</summary>
    public static void Refresh()
    {
        if (Current != AppTheme.System)
        {
            return;
        }

        var dark = IsSystemDark();
        if (dark == IsDark)
        {
            return;
        }

        IsDark = dark;
        SwapPalette(dark);
        EffectiveThemeChanged?.Invoke(dark);
    }

    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
            {
                return value == 0;
            }
        }
        catch
        {
            // Fall through to the default.
        }

        return false;
    }

    private static void SwapPalette(bool dark)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        var source = new Uri(
            dark ? "Themes/Palette.Dark.xaml" : "Themes/Palette.Light.xaml",
            UriKind.Relative);
        var dictionary = new ResourceDictionary { Source = source };

        if (_palette is not null)
        {
            var index = merged.IndexOf(_palette);
            if (index >= 0)
            {
                merged[index] = dictionary;
            }
            else
            {
                merged.Insert(0, dictionary);
            }
        }
        else
        {
            merged.Insert(0, dictionary);
        }

        _palette = dictionary;
    }
}