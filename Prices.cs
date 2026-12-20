using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace MoneyAppDesktop;

/// <summary>The last known price, and when it was made at the exchange.</summary>
public sealed record Price(decimal Value, DateTime Time)
{
    public string Currency { get; init; } = "EUR";
    public string Source { get; init; } = "";
}

/// <summary>
/// Gets prices from a personal BYOK provider that the user sets up; none is enabled by default. This is the only part of the program
/// that uses the internet (Assistant.cs only talks to this PC), and only when the user clicks Update prices. A request contains only
/// the ISIN (or resolved ticker) of one security and the user's own API key: no amounts, no names, no cookies.
///
/// Supported lines in price-source.txt (first usable answer wins):
///   - eodhd:&lt;api_key&gt;       (EODHD personal key: ISIN search + quote, EU/ETF friendly, FX conversion)
///   - twelvedata:&lt;api_key&gt;  (OpenFIGI ISIN-&gt;ticker + Twelve Data personal key, FX conversion)
///   - finnhub:&lt;api_key&gt;     (OpenFIGI ISIN-&gt;ticker + Finnhub personal key, USD)
/// </summary>
public static class PriceService
{
    private static string SourceFile => MainWindow.SettingsFile("price-source.txt");
    private static string SymbolFile => MainWindow.SettingsFile("price-symbols.json");

    public static IReadOnlyList<string> Sources
    {
        get
        {
            try
            {
                return File.Exists(SourceFile)
                    ? File.ReadAllLines(SourceFile).Select(l => l.Trim()).Where(l => TryParseProvider(l, out _, out _)).ToList()
                    : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }
    }

    public static bool TryParseProvider(string line, out string provider, out string apiKey)
    {
        provider = apiKey = "";
        if (line.Length == 0 || line.StartsWith('#')) return false;
        int colon = line.IndexOf(':');
        if (colon <= 0) return false;
        string name = line[..colon].Trim().ToLowerInvariant();
        string key = line[(colon + 1)..].Trim();
        if (name is not ("eodhd" or "twelvedata" or "finnhub") || key.Length == 0 || key.Any(char.IsWhiteSpace)) return false;
        (provider, apiKey) = (name, key);
        return true;
    }

    public static string Host => string.Join(", ", Sources.SelectMany(HostsOf).Distinct());

    public static string ActiveName => string.Join(", ", Sources.Select(NameOf).Distinct());

    private static string NameOf(string source) =>
        TryParseProvider(source, out var provider, out _)
            ? provider switch { "eodhd" => "EODHD", "twelvedata" => "Twelve Data", "finnhub" => "Finnhub", _ => provider }
            : "";

    private static IEnumerable<string> HostsOf(string source) =>
        TryParseProvider(source, out var provider, out _)
            ? provider switch
            {
                "eodhd" => ["eodhd.com"],
                "twelvedata" => ["api.openfigi.com", "api.twelvedata.com"],
                "finnhub" => ["api.openfigi.com", "finnhub.io"],
                _ => [],
            }
            : [];

    public static void SaveSources(IEnumerable<string> lines)
    {
        var clean = lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (clean.Count == 0)
        {
            if (File.Exists(SourceFile)) File.Delete(SourceFile);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(SourceFile)!);
        File.WriteAllLines(SourceFile, clean);
    }

    /// <summary>Tests replace this so that they never use the internet.</summary>
    public static Func<HttpMessageHandler> Connection { get; set; } = () => new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false };

    /// <summary>Asks for one security after another. Those without a usable answer are missing in the result.</summary>
    public static async Task<Dictionary<string, Price>> Fetch(IReadOnlyList<string> isins, Action<int> progress)
    {
        using var client = new HttpClient(Connection()) { Timeout = TimeSpan.FromSeconds(15) };
        var (sources, result) = (Sources, new Dictionary<string, Price>());
        var symbols = LoadSymbols();
        var fx = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        bool symbolsChanged = false;
        for (int i = 0; i < isins.Count; i++)
        {
            progress(i + 1);
            foreach (string source in sources)
            {
                if (!TryParseProvider(source, out var provider, out var apiKey)) continue;
                var (price, updated) = await FetchFromProvider(client, provider, apiKey, isins[i], symbols, fx);
                symbolsChanged |= updated;
                if (price != null) { result[isins[i]] = price with { Source = NameOf(source) }; break; }
            }
            await Task.Delay(100); // be polite
        }
        if (symbolsChanged) SaveSymbols(symbols);
        return result;
    }

    private static void CheckRateLimit(HttpStatusCode code)
    {
        if (code is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden or HttpStatusCode.PaymentRequired)
            throw new HttpRequestException("The service refuses more requests at the moment. Please try again later.");
    }

    private static async Task<(Price? Price, bool SymbolsChanged)> FetchFromProvider(
        HttpClient client, string provider, string apiKey, string isin, Dictionary<string, string> symbols, Dictionary<string, decimal> fx)
    {
        bool changed = false;
        string cacheKey = $"{provider}|{Money.Code}|{isin}";
        if (provider == "eodhd")
        {
            List<(string Symbol, string Currency)> candidates;
            bool fromCache = symbols.TryGetValue(cacheKey, out var cached);
            if (fromCache)
            {
                var parts = cached!.Split('|');
                candidates = [(parts[0], parts.Length > 1 ? parts[1] : Money.Code)];
            }
            else
            {
                using var search = await client.GetAsync($"https://eodhd.com/api/search/{Uri.EscapeDataString(isin)}?api_token={Uri.EscapeDataString(apiKey)}&fmt=json");
                CheckRateLimit(search.StatusCode);
                if (!search.IsSuccessStatusCode) return (null, false);
                candidates = ReadEodhdSymbols(await search.Content.ReadAsStringAsync(), isin, Money.Code);
            }
            foreach (var (symbol, quoteCurrency) in candidates.Take(3))
            {
                using var quote = await client.GetAsync($"https://eodhd.com/api/real-time/{Uri.EscapeDataString(symbol)}?api_token={Uri.EscapeDataString(apiKey)}&fmt=json");
                CheckRateLimit(quote.StatusCode);
                Price? price = quote.IsSuccessStatusCode ? ReadEodhdQuote(await quote.Content.ReadAsStringAsync(), quoteCurrency) : null;
                if (price == null)
                {
                    using var eod = await client.GetAsync($"https://eodhd.com/api/eod/{Uri.EscapeDataString(symbol)}?api_token={Uri.EscapeDataString(apiKey)}&order=d&limit=1&fmt=json");
                    CheckRateLimit(eod.StatusCode);
                    price = eod.IsSuccessStatusCode ? ReadEodhdEod(await eod.Content.ReadAsStringAsync(), quoteCurrency) : null;
                }
                if (price != null)
                {
                    if (!quoteCurrency.Equals(Money.Code, StringComparison.OrdinalIgnoreCase))
                    {
                        decimal? rate = await EodhdRate(client, apiKey, quoteCurrency, Money.Code, fx);
                        if (rate is not > 0) continue;
                        price = new(Math.Round(price.Value * rate.Value, 4), price.Time) { Currency = Money.Code };
                    }
                    if (!fromCache) { symbols[cacheKey] = $"{symbol}|{quoteCurrency}"; changed = true; }
                    return (price, changed);
                }
            }
            return (null, false);
        }

        // OpenFIGI (public domain) maps ISIN -> ticker for Twelve Data and Finnhub
        string figiKey = $"figi|{isin}";
        if (!symbols.TryGetValue(figiKey, out var ticker))
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openfigi.com/v3/mapping")
            {
                Content = new StringContent(JsonSerializer.Serialize(new[] { new { idType = "ID_ISIN", idValue = isin } }), Encoding.UTF8, "application/json"),
            };
            using var res = await client.SendAsync(req);
            CheckRateLimit(res.StatusCode);
            if (!res.IsSuccessStatusCode) return (null, false);
            ticker = ReadOpenFigiTicker(await res.Content.ReadAsStringAsync());
            if (ticker == null) return (null, false);
            symbols[figiKey] = ticker;
            changed = true;
        }

        if (provider == "twelvedata")
        {
            using var quote = await client.GetAsync($"https://api.twelvedata.com/quote?symbol={Uri.EscapeDataString(ticker)}&apikey={Uri.EscapeDataString(apiKey)}");
            CheckRateLimit(quote.StatusCode);
            if (!quote.IsSuccessStatusCode) return (null, changed);
            var raw = ReadTwelveDataQuote(await quote.Content.ReadAsStringAsync());
            if (raw == null) return (null, changed);
            if (!raw.Currency.Equals(Money.Code, StringComparison.OrdinalIgnoreCase))
            {
                decimal? rate = await TwelveDataRate(client, apiKey, raw.Currency, Money.Code, fx);
                if (rate is not > 0) return (null, changed);
                raw = new(Math.Round(raw.Value * rate.Value, 4), raw.Time) { Currency = Money.Code };
            }
            return (raw, changed);
        }

        if (provider == "finnhub")
        {
            if (Money.Code != "USD") return (null, changed); // Finnhub free tier quotes are USD
            using var quote = await client.GetAsync($"https://finnhub.io/api/v1/quote?symbol={Uri.EscapeDataString(ticker)}&token={Uri.EscapeDataString(apiKey)}");
            CheckRateLimit(quote.StatusCode);
            return (quote.IsSuccessStatusCode ? ReadFinnhubQuote(await quote.Content.ReadAsStringAsync(), Money.Code) : null, changed);
        }

        return (null, changed);
    }

    private static async Task<decimal?> EodhdRate(HttpClient client, string apiKey, string from, string to, Dictionary<string, decimal> fx)
    {
        if (from.Length == 0 || to.Length == 0) return null;
        string pair = $"{from.ToUpperInvariant()}{to.ToUpperInvariant()}";
        if (fx.TryGetValue(pair, out var cached)) return cached;
        using var quote = await client.GetAsync($"https://eodhd.com/api/real-time/{pair}.FOREX?api_token={Uri.EscapeDataString(apiKey)}&fmt=json");
        CheckRateLimit(quote.StatusCode);
        Price? p = quote.IsSuccessStatusCode ? ReadEodhdQuote(await quote.Content.ReadAsStringAsync(), to) : null;
        if (p == null)
        {
            using var eod = await client.GetAsync($"https://eodhd.com/api/eod/{pair}.FOREX?api_token={Uri.EscapeDataString(apiKey)}&order=d&limit=1&fmt=json");
            CheckRateLimit(eod.StatusCode);
            p = eod.IsSuccessStatusCode ? ReadEodhdEod(await eod.Content.ReadAsStringAsync(), to) : null;
        }
        if (p is not { Value: > 0 }) return null;
        fx[pair] = p.Value;
        return p.Value;
    }

    private static async Task<decimal?> TwelveDataRate(HttpClient client, string apiKey, string from, string to, Dictionary<string, decimal> fx)
    {
        if (from.Length == 0 || to.Length == 0) return null;
        string pair = $"{from.ToUpperInvariant()}{to.ToUpperInvariant()}";
        if (fx.TryGetValue(pair, out var cached)) return cached;
        using var res = await client.GetAsync($"https://api.twelvedata.com/exchange_rate?symbol={Uri.EscapeDataString(from)}/{Uri.EscapeDataString(to)}&apikey={Uri.EscapeDataString(apiKey)}");
        CheckRateLimit(res.StatusCode);
        if (!res.IsSuccessStatusCode) return null;
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            if (ReadDecimal(doc.RootElement, "rate") is > 0 and var rate) { fx[pair] = rate; return rate; }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return null;
    }

    private static readonly string[] PreferredExchanges = ["XETRA", "F", "PA", "AS", "MI", "VI", "BR", "MC", "SW", "LSE", "US", "STU", "MU", "DU", "BE", "HM"];

    public static List<(string Symbol, string Currency)> ReadEodhdSymbols(string json, string isin, string currency)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            var found = new List<(string Symbol, string Currency, int Rank)>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("Code", out var codeEl) || !item.TryGetProperty("Exchange", out var exEl)) continue;
                string? code = codeEl.GetString()?.Trim(), ex = exEl.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(ex)) continue;
                string? itemIsin = item.TryGetProperty("ISIN", out var iEl) ? iEl.GetString()?.Trim() : null;
                if (!string.IsNullOrWhiteSpace(itemIsin) && !itemIsin.Equals(isin, StringComparison.OrdinalIgnoreCase)) continue;
                string? cur = item.TryGetProperty("Currency", out var cEl) ? cEl.GetString()?.Trim().ToUpperInvariant() : null;
                if (string.IsNullOrWhiteSpace(cur)) continue;
                int exRank = Array.FindIndex(PreferredExchanges, p => p.Equals(ex, StringComparison.OrdinalIgnoreCase));
                int rank = (cur.Equals(currency, StringComparison.OrdinalIgnoreCase) ? 0 : 1000) + (exRank < 0 ? 100 : exRank);
                found.Add(($"{code}.{ex}", cur, rank));
            }
            return found.OrderBy(x => x.Rank).DistinctBy(x => x.Symbol, StringComparer.OrdinalIgnoreCase).Select(x => (x.Symbol, x.Currency)).ToList();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return []; }
    }

    public static Price? ReadEodhdEod(string json, string currency)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;
            var o = doc.RootElement[0];
            decimal value = ReadDecimal(o, "close") ?? ReadDecimal(o, "adjusted_close") ?? 0;
            if (value <= 0) return null;
            var time = o.TryGetProperty("date", out var dEl) && DateOnly.TryParseExact(dEl.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? day.ToDateTime(new(18, 0)) : DateTime.Now;
            return new(value, time) { Currency = currency };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    public static Price? ReadEodhdQuote(string json, string currency)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var o = doc.RootElement;
            decimal value = ReadDecimal(o, "close") ?? ReadDecimal(o, "previousClose") ?? 0;
            if (value <= 0) return null;
            long unix = o.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.Number ? ts.GetInt64() : 0;
            var time = unix > 0 ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime : DateTime.Now;
            return new(value, time) { Currency = currency };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentOutOfRangeException) { return null; }
    }

    public static string? ReadOpenFigiTicker(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;
            if (!doc.RootElement[0].TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
            string? fallback = null;
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("ticker", out var tEl) || tEl.GetString() is not { Length: > 0 } ticker) continue;
                string exch = item.TryGetProperty("exchCode", out var eEl) ? eEl.GetString() ?? "" : "";
                if (exch is "US" or "GY" or "GR" or "LN") return ticker;
                fallback ??= ticker;
            }
            return fallback;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    public static Price? ReadTwelveDataQuote(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var o = doc.RootElement;
            if (!o.TryGetProperty("currency", out var cEl) || cEl.GetString() is not { Length: > 0 } cur) return null;
            decimal value = ReadDecimal(o, "close") ?? ReadDecimal(o, "previous_close") ?? 0;
            if (value <= 0) return null;
            long unix = o.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.Number ? ts.GetInt64() : 0;
            var time = unix > 0 ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime : DateTime.Now;
            return new(value, time) { Currency = cur.Trim().ToUpperInvariant() };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentOutOfRangeException) { return null; }
    }

    public static Price? ReadFinnhubQuote(string json, string currency)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var o = doc.RootElement;
            decimal value = ReadDecimal(o, "c") ?? 0;
            if (value <= 0) return null;
            long unix = o.TryGetProperty("t", out var ts) && ts.ValueKind == JsonValueKind.Number ? ts.GetInt64() : 0;
            var time = unix > 0 ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime : DateTime.Now;
            return new(value, time) { Currency = currency };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentOutOfRangeException) { return null; }
    }

    private static decimal? ReadDecimal(JsonElement o, string name)
    {
        if (!o.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var d)) return d;
        if (el.ValueKind == JsonValueKind.String && decimal.TryParse(el.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    private static Dictionary<string, string> LoadSymbols()
    {
        try { return File.Exists(SymbolFile) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(SymbolFile)) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static void SaveSymbols(Dictionary<string, string> symbols)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(SymbolFile)!); File.WriteAllText(SymbolFile, JsonSerializer.Serialize(symbols)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static Dictionary<string, Price> Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Price>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static void Save(string path, Dictionary<string, Price> prices)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, JsonSerializer.Serialize(prices)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* they can be fetched again */ }
    }
}

/// <summary>Lets the user pick a personal BYOK price provider (EODHD, Twelve Data, Finnhub).</summary>
public sealed class PriceSourceWindow : FormWindow
{
    private readonly ComboBox _provider = new();
    private readonly TextBox _key = new();
    private readonly TextBlock _keyLabel, _hint, _linkBlock;
    private readonly Hyperlink _link = new();
    private string _linkUrl = "";

    public PriceSourceWindow(Window owner) : base(owner, L.T("Price source"), 520)
    {
        Intro.Children.Add(Quiet(L.T("Choose where Update prices fetches quotes from. Nothing is sent until you click Update prices. Use your own free personal API key.")));
        Intro.Margin = new(0, 0, 0, 8);

        _provider.ItemsSource = new[]
        {
            L.T("None (offline)"),
            "EODHD (EU & ETFs, ISIN)",
            "Twelve Data + OpenFIGI",
            "Finnhub + OpenFIGI (USD)",
        };
        Row(L.T("Source"), _provider);
        _keyLabel = Row(L.T("API key"), _key);
        _hint = Quiet("");
        Row("", _hint);
        _link.Click += (_, _) =>
        {
            if (_linkUrl.Length == 0) return;
            try { Process.Start(new ProcessStartInfo(_linkUrl) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        };
        _linkBlock = new TextBlock(_link) { Margin = new(0, 2, 0, 4) };
        Row("", _linkBlock);

        var current = PriceService.Sources;
        if (current.Count > 0 && PriceService.TryParseProvider(current[0], out var p, out var k))
        {
            _provider.SelectedIndex = p switch { "eodhd" => 1, "twelvedata" => 2, "finnhub" => 3, _ => 0 };
            _key.Text = k;
        }
        else _provider.SelectedIndex = 0;

        void Arrange()
        {
            ClearProblem();
            int i = _provider.SelectedIndex;
            _keyLabel.Visibility = _key.Visibility = i is 1 or 2 or 3 ? Visibility.Visible : Visibility.Collapsed;
            _hint.Text = i switch
            {
                1 => L.T("Free personal key at eodhd.com (20 requests/day, supports ISIN and European exchanges)."),
                2 => L.T("Free personal key at twelvedata.com (800 requests/day; OpenFIGI maps ISIN to ticker)."),
                3 => L.T("Free personal key at finnhub.io (60 requests/min, USD stocks; OpenFIGI maps ISIN to ticker)."),
                _ => "",
            };
            (string host, string url) = i switch
            {
                1 => ("eodhd.com", "https://eodhd.com/register"),
                2 => ("twelvedata.com", "https://twelvedata.com/"),
                3 => ("finnhub.io", "https://finnhub.io/register"),
                _ => ("", ""),
            };
            _linkUrl = url;
            _link.Inlines.Clear();
            if (url.Length > 0) _link.Inlines.Add(L.F("Get a free API key at {0}", host));
            _linkBlock.Visibility = url.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        _provider.SelectionChanged += (_, _) => Arrange();
        Arrange();

        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Save"), Dock.Right, (_, _) =>
        {
            int i = _provider.SelectedIndex;
            if (i == 0) { PriceService.SaveSources([]); DialogResult = true; return; }
            string key = _key.Text.Trim();
            if (key.Length == 0 || key.Any(char.IsWhiteSpace)) { Fail(L.T("Enter your API key.")); return; }
            string prefix = i switch { 1 => "eodhd", 2 => "twelvedata", _ => "finnhub" };
            PriceService.SaveSources([$"{prefix}:{key}"]);
            DialogResult = true;
        }).IsDefault = true;
    }
}
