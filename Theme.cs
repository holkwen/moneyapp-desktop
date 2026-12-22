using System.Globalization;
using System.Windows;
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
        Set("Page", "#f9f9f9", "#0b0b0b");
        Set("Surface", "#ffffff", "#191919");
        Set("Border", "#1A0b0b0b", "#1Affffff");
        Set("Ink", "#191919", "#efefef");
        Set("Ink2", "#666666", "#9c9c9c");
        Set("Grid", "#e7e7e7", "#303030");
        Set("Axis", "#c2c2c2", "#474747");
        Set("Income", "#257de0", "#338ced");
        Set("Expense", "#f47230", "#e76624");
        Set("Investment", "#00b894", "#00a888");
        Set("Good", "#006c10", "#53c556");
        Set("Bad", "#dc3c3d", "#eb6263");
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
