using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;

namespace MoneyAppDesktop;

/// <summary>Follows the Windows light/dark setting at startup. Colours are a colour-blind-checked palette.</summary>
public static class Theme
{
    public static void Apply(Application app, bool? forceDark = null)
    {
        bool dark = forceDark ?? Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;

        void Set(string key, string light, string darkHex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkHex : light));
            brush.Freeze();
            app.Resources["Viz." + key] = brush;
        }
        Set("Page", "#f3f5f3", "#0f1312");
        Set("Surface", "#ffffff", "#1a201e");
        Set("Border", "#1418211e", "#14ffffff");
        Set("Ink", "#18211e", "#eef2f0");
        Set("Ink2", "#5a6662", "#a2aea9");
        Set("Grid", "#e6eae7", "#2a322f");
        Set("Axis", "#bcc6c1", "#46524d");
        Set("Accent", "#17594a", "#7ccdb3");
        Set("AccentInk", "#ffffff", "#0f1312");
        Set("Soft", "#dfece7", "#24332e");
        Set("Hero", "#17594a", "#1c4a3f");
        Set("HeroInk", "#ffffff", "#ffffff");
        Set("HeroInk2", "#cfe3dc", "#bfdbd1");
        Set("HeroLine", "#9fd0c0", "#7ccdb3");
        Set("Income", "#17594a", "#7ccdb3");
        Set("Expense", "#e0a37c", "#cf8f69");
        Set("Investment", "#5f86b8", "#86aede");
        Set("Good", "#17694f", "#7ccdb3");
        Set("Bad", "#a8432f", "#f0a08c");
        Set("Warn", "#b86e00", "#f2b84b");
        // selected rows, ticks and default buttons in the app's green instead of the Windows accent colour
        foreach (var (key, opacity) in new[] { ("Default", 1.0), ("Secondary", 0.9), ("Tertiary", 0.8) })
        {
            var brush = new SolidColorBrush(((SolidColorBrush)Get("Accent")).Color) { Opacity = opacity };
            brush.Freeze();
            app.Resources[$"AccentFillColor{key}Brush"] = brush;
            string state = key switch { "Default" => "", "Secondary" => "PointerOver", _ => "Pressed" };
            app.Resources[$"CheckBoxCheckBackgroundFillChecked{state}"] = app.Resources[$"CheckBoxCheckBackgroundStrokeChecked{state}"] = brush;
        }
        app.Resources["TextOnAccentFillColorPrimaryBrush"] = Get("AccentInk");
        // quiet table headers, without lines between them, in every window
        app.Resources.Remove(typeof(DataGridColumnHeader));
        var header = new Style(typeof(DataGridColumnHeader), app.TryFindResource(typeof(DataGridColumnHeader)) as Style);
        header.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        header.Setters.Add(new Setter(Control.ForegroundProperty, Get("Ink2")));
        header.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Normal));
        header.Setters.Add(new Setter(Control.BorderBrushProperty, Get("Grid")));
        header.Setters.Add(new Setter(DataGridColumnHeader.SeparatorBrushProperty, Brushes.Transparent));
        app.Resources[typeof(DataGridColumnHeader)] = header;
    }

    public static Brush Get(string key) => (Brush)Application.Current.Resources["Viz." + key];
}

public static class Money
{
    private static NumberFormatInfo _format = Format("EUR");

    /// <summary>The currency of the open file, such as USD; empty if it has several.</summary>
    public static string Code { get; private set; } = "EUR";

    public static void Use(string code) => (Code, _format) = (code, Format(code));

    /// <summary>Numbers and the place of the symbol follow the Windows region, as on the phone: $1,234.50 or 1.234,50 $.</summary>
    private static NumberFormatInfo Format(string code)
    {
        var f = (NumberFormatInfo)CultureInfo.CurrentCulture.NumberFormat.Clone();
        string symbol = SymbolOf(code);
        (f.CurrencySymbol, f.CurrencyDecimalDigits) = (symbol, 2);
        (f.CurrencyDecimalSeparator, f.CurrencyGroupSeparator, f.CurrencyGroupSizes) = (f.NumberDecimalSeparator, f.NumberGroupSeparator, f.NumberGroupSizes);
        // a minus sign instead of brackets, and a space after letters: CHF 5
        bool first = f.CurrencyPositivePattern is 0 or 2, space = f.CurrencyPositivePattern is 2 or 3 || symbol.Length > 0 && char.IsLetter(symbol[^1]);
        (f.CurrencyPositivePattern, f.CurrencyNegativePattern) = first ? (space ? 2 : 0, space ? 9 : 1) : (space ? 3 : 1, space ? 8 : 5);
        return f;
    }

    private static string SymbolOf(string code)
    {
        string? local = null;
        try { var here = new RegionInfo(CultureInfo.CurrentCulture.Name); if (here.ISOCurrencySymbol == code) return here.CurrencySymbol; local = here.CurrencySymbol; } // in Canada, $ means CAD
        catch (ArgumentException) { /* no region */ }
        return code switch
        {
            "EUR" => "€", "USD" => local == "$" ? "US$" : "$", "GBP" => "£", "JPY" => "¥", "CAD" => "CA$", "AUD" => "A$", "NZD" => "NZ$",
            "HKD" => "HK$", "MXN" => "MX$", "BRL" => "R$", "INR" => "₹", "ILS" => "₪", _ => code,
        };
    }

    public static string Full(decimal v) => Code.Length == 0 ? v.ToString("N2") : v.ToString("C2", _format);
    /// <summary>An amount in the currency of an account; an empty code is the main one.</summary>
    public static string In(decimal v, string code) => code.Length == 0 ? Full(v) : CurrencyBook.National(code) ? v.ToString("C2", Format(code)) : $"{v:#,##0.########} {code}";
    /// <summary>An amount as it is put into a field.</summary>
    public static string Plain(decimal v, string code) => v.ToString(CurrencyBook.National(code) ? "0.00" : "0.########", CultureInfo.CurrentCulture);
    public static string Whole(decimal v) => Code.Length == 0 ? Math.Round(v).ToString("N0") : Math.Round(v).ToString("C0", _format);
    public static string Axis(double v, bool compact) => compact ? (v / 1000).ToString("0.#") + "K" : v.ToString("N0");
}
