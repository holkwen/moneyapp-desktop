using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace MoneyAppDesktop;

/// <summary>Sets the rate a currency has from a day on, or removes it (no After). A currency the file does not have yet is added.</summary>
public sealed record RateChange(string Code, string Name, DateOnly Date, decimal? Before, decimal? After);

/// <summary>Sets an account's currency; empty is the main currency.</summary>
public sealed record AccountChange(string Account, string Before, string After);

/// <summary>A currency besides the main one. Rates say what one unit is worth in the main currency.</summary>
public sealed record CurrencyInfo(string Name, int Decimals, IReadOnlyDictionary<DateOnly, decimal> Rates);

/// <summary>What leaves one account and arrives in the other, the value in the main currency, and a rate to remember.</summary>
public sealed record Deal(decimal? Sent, decimal? Got, decimal? Value, decimal? Rate, (string Code, decimal Rate)? Note);

/// <summary>
/// Accounts in other currencies and the rates the user entered. An empty code is the main currency. MoneyApp\FORMAT.md describes the
/// data, and MoneyApp\core.js and app.js have the same rules. Nothing is ever looked up online.
/// </summary>
public sealed class CurrencyBook(IReadOnlyDictionary<string, string> accounts, IReadOnlyDictionary<string, CurrencyInfo> currencies)
{
    public static readonly CurrencyBook Empty = new(new Dictionary<string, string>(), new Dictionary<string, CurrencyInfo>());
    public static readonly IReadOnlyDictionary<string, string> Coins = new Dictionary<string, string>
    {
        ["BTC"] = "Bitcoin", ["ETH"] = "Ether", ["USDT"] = "Tether", ["USDC"] = "USD Coin", ["BNB"] = "BNB", ["XRP"] = "XRP", ["SOL"] = "Solana", ["ADA"] = "Cardano",
        ["DOGE"] = "Dogecoin", ["TRX"] = "TRON", ["LTC"] = "Litecoin",
    };
    public const decimal MaxUnits = 9007199254740991; // the phone's largest exact number
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public IReadOnlyDictionary<string, CurrencyInfo> Currencies => currencies;
    public static bool National(string code) => code.Length == 0 || NewFileWindow.Currencies.Contains(code);

    public string Of(string account) => accounts.GetValueOrDefault(account, "");
    public int Decimals(string code) => currencies.TryGetValue(code, out var c) ? c.Decimals : National(code) ? 2 : 8;
    public string NameOf(string code) => currencies.TryGetValue(code, out var c) && c.Name.Length > 0 ? c.Name : Coins.GetValueOrDefault(code, "");
    public string Title(string code) => NameOf(code) is { Length: > 0 } name && name != code ? $"{code} – {name}" : code;

    /// <summary>The last rate entered until that day, or else the first one after it.</summary>
    public (decimal Rate, DateOnly Date)? Rate(string code, DateOnly date)
    {
        if (!currencies.TryGetValue(code, out var c) || c.Rates.Count == 0) return null;
        var before = c.Rates.Keys.Where(d => d <= date).ToList();
        var day = before.Count > 0 ? before.Max() : c.Rates.Keys.Min();
        return (c.Rates[day], day);
    }

    private decimal? ValueOf(string code, DateOnly date) => code.Length == 0 ? 1 : Rate(code, date)?.Rate;

    /// <summary>In the main currency, rounded like on the phone.</summary>
    public static decimal ToMain(decimal amount, decimal rate) => Math.Floor(amount * rate * 100 + 0.5m) / 100;

    /// <summary>What an amount on an account is worth in the main currency on a day.</summary>
    public decimal Worth(string account, decimal amount, DateOnly date) => Of(account) is { Length: > 0 } code ? ToMain(amount, Rate(code, date)?.Rate ?? 0) : amount;

    /// <summary>For an entry whose amount in the account's currency is missing.</summary>
    public decimal? Convert(string account, decimal value, DateOnly date) =>
        Of(account) is { Length: > 0 } code ? Math.Round(value / (Rate(code, date)?.Rate ?? 1), Decimals(code), MidpointRounding.AwayFromZero) : null;

    /// <summary>Changes the rate from a day on. Null if that rate already applies then.</summary>
    public Edit? RateEdit(string code, DateOnly date, decimal rate, string name = "")
    {
        rate = RateText.Round(rate, 10);
        if (Rate(code, date) is { } known && known.Date <= date && RateText.Round(known.Rate, 10) == rate) return null;
        decimal? before = currencies.TryGetValue(code, out var c) && c.Rates.TryGetValue(date, out var old) ? old : null;
        return new(null, null) { Rate = new(code, name.Length > 0 ? name : NameOf(code), date, before, rate) };
    }

    /// <summary>How many b one a is worth: as in the entry that is being changed, or by the rates of that day.</summary>
    public decimal? Known(string a, string b, DateOnly date, (decimal Sent, decimal Got, decimal Value)? before = null)
    {
        try
        {
            if (before is { Sent: > 0 } o && (a == b ? o.Value : o.Got) is > 0 and var got) return got / o.Sent;
            return ValueOf(a, date) / ValueOf(a == b ? "" : b, date);
        }
        catch (OverflowException) { return null; }
    }

    /// <summary>
    /// Works out an entry between accounts in a and b (the same if only one account is involved). The user typed what was sent, and
    /// possibly what arrived or the rate; the rest follows. Before is the entry that is being changed.
    /// </summary>
    public Deal Work(string a, string b, DateOnly date, decimal? sent, bool gotTyped, decimal? typedGot, bool rateTyped, decimal? typedRate, (decimal Sent, decimal Got, decimal Value)? before = null)
    {
        bool same = a == b;
        if (same && a.Length == 0) return new(sent, sent, sent, null, null);
        try
        {
            decimal? rate = rateTyped ? typedRate : Known(a, b, date, before), got = sent;
            if (!same && gotTyped) (got, rate) = (typedGot, typedGot > 0 && sent > 0 ? typedGot / sent : null);
            else if (!same) got = sent > 0 && rate != null ? Math.Round(sent.Value * rate.Value, Decimals(b), MidpointRounding.AwayFromZero) : null;

            bool untouched = !rateTyped && before is { } o && sent == o.Sent && got == o.Got;
            if (untouched) return new(sent, got, before!.Value.Value, rate, null);
            if (sent is not > 0 || got is not > 0 || rate == null) return new(sent, got, null, rate, null);
            // between two other currencies, the value comes from the national one, which moves less
            string anchor = National(a) || !National(b) ? a : b;
            decimal? value = same ? ToMain(sent.Value, rate.Value) : a.Length == 0 ? sent : b.Length == 0 ? got
                : ValueOf(anchor, date) is { } v ? ToMain(anchor == a ? sent.Value : got.Value, v) : null;
            if ((!gotTyped && !rateTyped) || value == null) return new(sent, got, value, rate, null);
            string code = same || b.Length == 0 ? a : a.Length == 0 ? b : anchor == a ? b : a;
            decimal each = rateTyped && (same || a.Length == 0 || b.Length == 0) ? (code == a ? rate.Value : 1 / rate.Value) : value.Value / (code == a ? sent : got).Value;
            return new(sent, got, value, rate, RateText.Round(each, 10) > 0 ? (code, each) : null);
        }
        catch (OverflowException) { return new(sent, null, null, null, null); }
    }

    /// <summary>An entry of which only the amount on one account is known. The rest follows from the last rates.</summary>
    public NewEntry Fill(NewEntry e, string account, decimal amount)
    {
        string code = Of(account);
        decimal value = Worth(account, amount, e.Date);
        decimal? Side(string name) => name == account || Of(name) == code ? (Of(name).Length > 0 ? amount : null) : Convert(name, value, e.Date);
        return e with { Amount = value, FromAmount = Side(e.From), ToAmount = Side(e.To) };
    }

    /// <summary>The entry with another amount on one account. What the other account shows stays, if it is in another currency.</summary>
    public NewEntry Correct(NewEntry e, string account, decimal amount)
    {
        string code = Of(account), other = e.From == account ? e.To : e.From;
        bool same = other.Length == 0 || Of(other) == code;
        if (code.Length == 0 && same) return e with { Amount = amount };
        decimal old = (e.From == account ? e.FromAmount : e.ToAmount) ?? e.Amount;
        decimal value = code.Length == 0 ? amount : !same && Of(other).Length == 0 || old == 0 ? e.Amount : Math.Round(e.Amount * amount / old, 2, MidpointRounding.AwayFromZero);
        decimal? own = code.Length > 0 ? amount : null;
        return e with { Amount = value, FromAmount = e.From == account || (same && other.Length > 0) ? own : e.FromAmount, ToAmount = e.To == account || (same && other.Length > 0) ? own : e.ToAmount };
    }

    /// <summary>Throws FormatException if something is damaged.</summary>
    public static CurrencyBook Read(JsonNode? accounts, JsonNode? currencies)
    {
        if (accounts == null && currencies == null) return Empty;
        var known = new Dictionary<string, CurrencyInfo>();
        foreach (var (code, c) in currencies!.AsObject())
        {
            var rates = c!["rates"]!.AsObject().ToDictionary(r => DateOnly.ParseExact(r.Key, "yyyy-MM-dd", Inv), r => decimal.Parse((string)r.Value!, NumberStyles.AllowDecimalPoint, Inv));
            if ((int)c["decimals"]! is not (>= 0 and <= 8) || rates.Values.Any(r => r <= 0)) throw new FormatException($"The currency {code} is damaged.");
            known[code] = new((string)c["name"]!, (int)c["decimals"]!, rates);
        }
        return new(accounts!.AsObject().ToDictionary(a => a.Key, a => (string)a.Value!["currency"]!), known);
    }
}

public static partial class RateText
{
    [GeneratedRegex(@"^\d{1,3}[.,]\d{3}$")] private static partial Regex Unclear();
    [GeneratedRegex(@"^\d+([.,]\d+)?$")] private static partial Regex Plain();
    [GeneratedRegex(@"^\d{1,3}(\.\d{3})+(,\d+)?$")] private static partial Regex Points();
    [GeneratedRegex(@"^\d{1,3}(,\d{3})+(\.\d+)?$")] private static partial Regex Commas();

    /// <summary>88.000 can mean 88 or 88000: then the one closer to the known rate counts, or without one, the Windows region decides.</summary>
    public static decimal? Parse(string text, decimal? known = null, string? point = null)
    {
        string s = Regex.Replace(text, @"[\s'\p{Sc}]", "");
        string? number = null;
        if (Unclear().IsMatch(s))
        {
            string small = s.Replace(',', '.'), big = s.Replace(".", "").Replace(",", "");
            double Far(string x) => Math.Abs(Math.Log(double.Parse(x, CultureInfo.InvariantCulture) / (double)known!));
            bool zero = decimal.Parse(small, CultureInfo.InvariantCulture) == 0;
            number = zero ? big : known is > 0 ? (Far(small) <= Far(big) ? small : big) : s.Contains(point ?? CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator) ? small : big;
        }
        else if (Plain().IsMatch(s)) number = s.Replace(',', '.');
        else if (Points().IsMatch(s)) number = s.Replace(".", "").Replace(',', '.');
        else if (Commas().IsMatch(s)) number = s.Replace(",", "");
        return decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate) && rate is > 0 and < 1_000_000_000_000 ? rate : null;
    }

    /// <summary>Rounded to a number of digits that matter, whatever the size.</summary>
    public static decimal Round(decimal rate, int digits)
    {
        if (rate <= 0) return 0;
        int places = digits - 1 - (int)Math.Floor(Math.Log10((double)rate));
        if (places >= 0) return Math.Round(rate, Math.Min(places, 18), MidpointRounding.AwayFromZero);
        decimal step = (decimal)Math.Pow(10, -places);
        return Math.Round(rate / step, MidpointRounding.AwayFromZero) * step;
    }

    private const string Format = "0.##################";
    public static string ForFile(decimal rate) => Round(rate, 10).ToString(Format, CultureInfo.InvariantCulture);
    public static string Show(decimal rate) => Round(rate, 8).ToString(Format, CultureInfo.CurrentCulture);
}

/// <summary>"1 BTC = 88000 EUR". People know a rate from its more valuable side, so that one comes first; the button turns it round.</summary>
public sealed class RateField : DockPanel
{
    private readonly Button _swap = new() { Padding = new(8, 2, 8, 2), Margin = new(0, 0, 8, 0), ToolTip = L.T("Swap direction") };
    private readonly TextBox _text = new();
    private readonly TextBlock _other = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
    private string _a = "", _b = "";
    private bool? _flip;
    private bool _filling;
    private decimal? _known;

    /// <summary>The user typed a rate, so it is not a suggestion.</summary>
    public bool Typed { get; private set; }
    public event Action? Changed;

    public RateField()
    {
        SetDock(_swap, Dock.Left);
        SetDock(_other, Dock.Right);
        foreach (var x in new UIElement[] { _swap, _other, _text }) Children.Add(x);
        _text.TextChanged += (_, _) =>
        {
            if (_filling) return;
            _flip = Flipped;
            Typed = _text.Text.Trim().Length > 0;
            Changed?.Invoke();
        };
        _text.LostKeyboardFocus += (_, _) => { if (!Typed) Changed?.Invoke(); };
        _swap.Click += (_, _) =>
        {
            decimal? rate = Typed ? Rate : null;
            _flip = !Flipped;
            if (rate != null) Fill(rate);
            ShowSides();
            Changed?.Invoke();
        };
    }

    private bool Flipped => _flip ?? (_known is { } k ? k < 1 : _a.Length > 0 ? CurrencyBook.National(_a) : !CurrencyBook.National(_b));

    /// <summary>How many b one a is worth, as typed. Null if that is not clear.</summary>
    public decimal? Rate => RateText.Parse(_text.Text, _known is > 0 and var k ? (Flipped ? 1 / k : k) : null) is { } rate ? (Flipped ? 1 / rate : rate) : null;

    /// <summary>For other currencies everything starts again.</summary>
    public void Use(string a, string b)
    {
        if ((a, b) == (_a, _b)) return;
        (_a, _b, _flip, Typed, _known) = (a, b, null, false, null);
        Suggest(null, null);
    }

    /// <summary>Shows a rate unless the user typed one. Known is the last rate, which also tells what 88.000 means.</summary>
    public void Suggest(decimal? known, decimal? rate)
    {
        _known = known;
        ShowSides();
        if (!Typed && !_text.IsKeyboardFocused) Fill(rate); // an emptied field stays empty while the user is in it
    }

    private void Fill(decimal? rate)
    {
        _filling = true;
        _text.Text = rate is > 0 and var r ? RateText.Show(Flipped ? 1 / r : r) : "";
        _filling = false;
    }

    private void ShowSides()
    {
        string a = _a.Length > 0 ? _a : Money.Code, b = _b.Length > 0 ? _b : Money.Code;
        (_swap.Content, _other.Text) = Flipped ? ($"1 {b} =", a) : ($"1 {a} =", b);
    }
}

/// <summary>The rate of each currency as it is today.</summary>
public sealed class RatesWindow : FormWindow
{
    public IReadOnlyList<Edit> Edits { get; private set; } = [];

    public RatesWindow(Window owner, CurrencyBook book, IEnumerable<string> codes) : base(owner, L.T("Exchange rates"), 520)
    {
        var intro = Quiet(L.T("Only you enter rates. The newest one values your balances; past entries keep the rate they were made with."));
        intro.Margin = new(0, 0, 0, 12);
        Intro.Children.Add(intro);
        var fields = codes.Select(code =>
        {
            var (field, last) = (new RateField(), book.Rate(code, DateOnly.MaxValue));
            field.Use(code, "");
            field.Suggest(last?.Rate, last?.Rate);
            Row(book.Title(code), field);
            if (last != null) Row("", Quiet(L.F("Your rate of {0:d}", last.Value.Date)));
            return (Code: code, Field: field, Last: last);
        }).ToList();
        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Save"), Dock.Right, (_, _) =>
        {
            var typed = fields.Where(f => f.Field.Typed).ToList();
            if (typed.Any(f => f.Field.Rate == null)) { Fail(L.T("Enter the exchange rate.")); return; }
            var today = DateOnly.FromDateTime(DateTime.Today);
            // a rate of a later day would hide the new one
            Edits = typed.Select(f => book.RateEdit(f.Code, f.Last is { } l && l.Date > today ? l.Date : today, f.Field.Rate!.Value)).OfType<Edit>().ToList();
            DialogResult = true;
        }).IsDefault = true;
    }
}
