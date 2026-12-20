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
/// Gets prices from one or more personal BYOK providers that the user sets up; none is enabled by default.
/// This is the only part of the program that uses the internet (Assistant.cs only talks to this PC), and only when the user clicks Update prices.
/// A request contains only the ISIN (or resolved ticker) of one security and the user's own API key: no amounts, no names, no cookies.
///
/// Supported lines in price-source.txt (tried in order; first usable answer wins):
///   - finnhub:&lt;api_key&gt;               (OpenFIGI US ticker + Finnhub 60/min + free ECB/Frankfurter FX)
///   - twelvedata:&lt;api_key&gt;            (OpenFIGI ticker + Twelve Data 800/day, paced at 8/min, FX conversion)
///   - eodhd:&lt;api_key&gt;[|limit=20]      (EODHD ISIN search + quote, EU/ETF friendly, optional daily call cap)
/// </summary>
public static class PriceService
{
    public const int DefaultEodhdLimit = 20;
    private static string SourceFile => MainWindow.SettingsFile("price-source.txt");
    private static string SymbolFile => MainWindow.SettingsFile("price-symbols.json");
    private static string UsageFile => MainWindow.SettingsFile("price-usage.json");

    public static IReadOnlyList<string> Sources
    {
        get
        {
            try
            {
                return File.Exists(SourceFile)
                    ? File.ReadAllLines(SourceFile).Select(l => l.Trim()).Where(l => TryParseProvider(l, out _, out _, out _)).ToList()
                    : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }
    }

    public static bool TryParseProvider(string line, out string provider, out string apiKey) =>
        TryParseProvider(line, out provider, out apiKey, out _);

    public static bool TryParseProvider(string line, out string provider, out string apiKey, out int? dailyLimit)
    {
        provider = apiKey = "";
        dailyLimit = null;
        if (line.Length == 0 || line.StartsWith('#')) return false;
        int colon = line.IndexOf(':');
        if (colon <= 0) return false;
        string name = line[..colon].Trim().ToLowerInvariant();
        string rest = line[(colon + 1)..].Trim();
        var parts = rest.Split('|', StringSplitOptions.TrimEntries);
        string key = parts[0];
        if (name is not ("eodhd" or "twelvedata" or "finnhub") || key.Length == 0 || key.Any(char.IsWhiteSpace)) return false;
        foreach (string opt in parts.Skip(1))
        {
            if (opt.StartsWith("limit=", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(opt[6..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int lim) && lim > 0)
                dailyLimit = lim;
        }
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
                "finnhub" => Money.Code == "USD" ? ["api.openfigi.com", "finnhub.io"] : ["api.openfigi.com", "finnhub.io", "api.frankfurter.dev"],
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

    public static int UsedToday(string provider) => LoadUsage().Counts.GetValueOrDefault(provider, 0);

    /// <summary>Tests replace this so that they never use the internet.</summary>
    public static Func<HttpMessageHandler> Connection { get; set; } = () => new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false };

    /// <summary>Set to false in tests to skip real-time pacing waits.</summary>
    public static bool PaceRequests { get; set; } = true;

    /// <summary>Asks for one security after another across configured providers. Those without a usable answer are missing in the result.</summary>
    public static async Task<Dictionary<string, Price>> Fetch(IReadOnlyList<string> isins, Action<int> progress)
    {
        using var client = new HttpClient(Connection()) { Timeout = TimeSpan.FromSeconds(30) };
        var (sources, result) = (Sources, new Dictionary<string, Price>());
        var symbols = LoadSymbols();
        var usage = LoadUsage();
        var fx = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var twelveDataWindow = new Queue<DateTime>();
        bool symbolsChanged = false, usageChanged = false;

        // Pre-fetch OpenFIGI mappings in batches of 10 (avoids OpenFIGI's 25 req/min unauthenticated cap)
        if (sources.Any(s => TryParseProvider(s, out var p, out _) && p is "finnhub" or "twelvedata"))
        {
            var needFigi = isins.Where(i => !symbols.ContainsKey($"figi2|{i}")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            for (int offset = 0; offset < needFigi.Count; offset += 10)
            {
                var batch = needFigi.Skip(offset).Take(10).ToList();
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openfigi.com/v3/mapping")
                {
                    Content = new StringContent(JsonSerializer.Serialize(batch.Select(id => new { idType = "ID_ISIN", idValue = id })), Encoding.UTF8, "application/json"),
                };
                using var res = await client.SendAsync(req);
                CheckRateLimit(res.StatusCode);
                if (!res.IsSuccessStatusCode) break;
                var mapped = ReadOpenFigiBatch(await res.Content.ReadAsStringAsync(), batch);
                foreach (var (isin, (ticker, exch)) in mapped)
                {
                    symbols[$"figi2|{isin}"] = $"{ticker}|{exch}";
                    symbolsChanged = true;
                }
                if (offset + 10 < needFigi.Count) await Task.Delay(250);
            }
        }

        for (int i = 0; i < isins.Count; i++)
        {
            progress(i + 1);
            foreach (string source in sources)
            {
                if (!TryParseProvider(source, out var provider, out var apiKey, out var dailyLimit)) continue;
                var (price, symMod, useMod) = await FetchFromProvider(client, provider, apiKey, dailyLimit, isins[i], symbols, usage, fx, twelveDataWindow);
                symbolsChanged |= symMod;
                usageChanged |= useMod;
                if (price != null) { result[isins[i]] = price with { Source = NameOf(source) }; break; }
            }
            await Task.Delay(100); // be polite
        }
        if (symbolsChanged) SaveSymbols(symbols);
        if (usageChanged) SaveUsage(usage);
        return result;
    }

    private static void CheckRateLimit(HttpStatusCode code)
    {
        if (code is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden or HttpStatusCode.PaymentRequired)
            throw new HttpRequestException("The service refuses more requests at the moment. Please try again later.");
    }

    private static bool TryConsumeCall(DailyUsage usage, string provider, int? limit)
    {
        int used = usage.Counts.GetValueOrDefault(provider, 0);
        if (limit is > 0 && used >= limit.Value) return false;
        usage.Counts[provider] = used + 1;
        return true;
    }

    private static async Task PaceTwelveData(Queue<DateTime> window)
    {
        if (!PaceRequests) return;
        var now = DateTime.UtcNow;
        while (window.Count > 0 && (now - window.Peek()).TotalSeconds >= 61) window.Dequeue();
        if (window.Count >= 8)
        {
            var wait = TimeSpan.FromSeconds(61) - (now - window.Peek());
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            window.Dequeue();
        }
        window.Enqueue(DateTime.UtcNow);
    }

    private static async Task<(Price? Price, bool SymbolsChanged, bool UsageChanged)> FetchFromProvider(
        HttpClient client, string provider, string apiKey, int? dailyLimit, string isin,
        Dictionary<string, string> symbols, DailyUsage usage, Dictionary<string, decimal> fx, Queue<DateTime> twelveDataWindow)
    {
        bool symChanged = false, useChanged = false;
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
                if (!TryConsumeCall(usage, "eodhd", dailyLimit)) return (null, false, false);
                useChanged = true;
                using var search = await client.GetAsync($"https://eodhd.com/api/search/{Uri.EscapeDataString(isin)}?api_token={Uri.EscapeDataString(apiKey)}&fmt=json");
                CheckRateLimit(search.StatusCode);
                if (!search.IsSuccessStatusCode) return (null, false, useChanged);
                candidates = ReadEodhdSymbols(await search.Content.ReadAsStringAsync(), isin, Money.Code);
            }
            foreach (var (symbol, quoteCurrency) in candidates.Take(3))
            {
                if (!TryConsumeCall(usage, "eodhd", dailyLimit)) return (null, symChanged, useChanged);
                useChanged = true;
                using var quote = await client.GetAsync($"https://eodhd.com/api/real-time/{Uri.EscapeDataString(symbol)}?api_token={Uri.EscapeDataString(apiKey)}&fmt=json");
                CheckRateLimit(quote.StatusCode);
                Price? price = quote.IsSuccessStatusCode ? ReadEodhdQuote(await quote.Content.ReadAsStringAsync(), quoteCurrency) : null;
                if (price == null)
                {
                    if (!TryConsumeCall(usage, "eodhd", dailyLimit)) return (null, symChanged, useChanged);
                    useChanged = true;
                    using var eod = await client.GetAsync($"https://eodhd.com/api/eod/{Uri.EscapeDataString(symbol)}?api_token={Uri.EscapeDataString(apiKey)}&order=d&limit=1&fmt=json");
                    CheckRateLimit(eod.StatusCode);
                    price = eod.IsSuccessStatusCode ? ReadEodhdEod(await eod.Content.ReadAsStringAsync(), quoteCurrency) : null;
                }
                if (price != null)
                {
                    if (!quoteCurrency.Equals(Money.Code, StringComparison.OrdinalIgnoreCase))
                    {
                        var (rate, fxUsed) = await EodhdRate(client, apiKey, dailyLimit, quoteCurrency, Money.Code, usage, fx);
                        useChanged |= fxUsed;
                        if (rate is not > 0) continue;
                        price = new(Math.Round(price.Value * rate.Value, 4), price.Time) { Currency = Money.Code };
                    }
                    if (!fromCache) { symbols[cacheKey] = $"{symbol}|{quoteCurrency}"; symChanged = true; }
                    return (price, symChanged, useChanged);
                }
            }
            return (null, symChanged, useChanged);
        }

        // OpenFIGI mapping was pre-fetched in batches of 10 above
        if (!symbols.TryGetValue($"figi2|{isin}", out var cachedFigi)) return (null, false, false);
        var figiParts = cachedFigi.Split('|');
        string ticker = figiParts[0], exch = figiParts.Length > 1 ? figiParts[1] : "";

        if (provider == "finnhub")
        {
            // Finnhub free tier covers US-listed stocks in USD; skip non-US listings so they fall through immediately
            if (exch is not ("US" or "")) return (null, symChanged, false);
            using var quote = await client.GetAsync($"https://finnhub.io/api/v1/quote?symbol={Uri.EscapeDataString(ticker)}&token={Uri.EscapeDataString(apiKey)}");
            CheckRateLimit(quote.StatusCode);
            if (!quote.IsSuccessStatusCode) return (null, symChanged, false);
            var raw = ReadFinnhubQuote(await quote.Content.ReadAsStringAsync(), "USD");
            if (raw == null) return (null, symChanged, false);
            if (!Money.Code.Equals("USD", StringComparison.OrdinalIgnoreCase))
            {
                decimal? rate = await FrankfurterRate(client, "USD", Money.Code, fx);
                if (rate is not > 0) return (null, symChanged, false);
                raw = new(Math.Round(raw.Value * rate.Value, 4), raw.Time) { Currency = Money.Code };
            }
            return (raw, symChanged, false);
        }

        if (provider == "twelvedata")
        {
            await PaceTwelveData(twelveDataWindow);
            using var quote = await client.GetAsync($"https://api.twelvedata.com/quote?symbol={Uri.EscapeDataString(ticker)}&apikey={Uri.EscapeDataString(apiKey)}");
            CheckRateLimit(quote.StatusCode);
            if (!quote.IsSuccessStatusCode) return (null, symChanged, false);
            var raw = ReadTwelveDataQuote(await quote.Content.ReadAsStringAsync());
            if (raw == null) return (null, symChanged, false);
            if (!raw.Currency.Equals(Money.Code, StringComparison.OrdinalIgnoreCase))
            {
                decimal? rate = await TwelveDataRate(client, apiKey, raw.Currency, Money.Code, fx, twelveDataWindow);
                if (rate is not > 0) return (null, symChanged, false);
                raw = new(Math.Round(raw.Value * rate.Value, 4), raw.Time) { Currency = Money.Code };
            }
            return (raw, symChanged, false);
        }

        return (null, symChanged, useChanged);
    }

    private static async Task<(decimal? Rate, bool UsageChanged)> EodhdRate(
        HttpClient client, string apiKey, int? dailyLimit, string from, string to, DailyUsage usage, Dictionary<string, decimal> fx)
    {
        if (from.Length == 0 || to.Length == 0) return (null, false);
        string pair = $"{from.ToUpperInvariant()}{to.ToUpperInvariant()}";
        if (fx.TryGetValue(pair, out var cached)) return (cached, false);
        if (!TryConsumeCall(usage, "eodhd", dailyLimit)) return (null, false);
        bool used = true;
        using var quote = await client.GetAsync($"https://eodhd.com/api/real-time/{pair}.FOREX?api_token={Uri.EscapeDataString(apiKey)}&fmt=json");
        CheckRateLimit(quote.StatusCode);
        Price? p = quote.IsSuccessStatusCode ? ReadEodhdQuote(await quote.Content.ReadAsStringAsync(), to) : null;
        if (p == null)
        {
            if (!TryConsumeCall(usage, "eodhd", dailyLimit)) return (null, used);
            using var eod = await client.GetAsync($"https://eodhd.com/api/eod/{pair}.FOREX?api_token={Uri.EscapeDataString(apiKey)}&order=d&limit=1&fmt=json");
            CheckRateLimit(eod.StatusCode);
            p = eod.IsSuccessStatusCode ? ReadEodhdEod(await eod.Content.ReadAsStringAsync(), to) : null;
        }
        if (p is not { Value: > 0 }) return (null, used);
        fx[pair] = p.Value;
        return (p.Value, used);
    }

    private static async Task<decimal?> FrankfurterRate(HttpClient client, string from, string to, Dictionary<string, decimal> fx)
    {
        if (from.Length == 0 || to.Length == 0) return null;
        string pair = $"{from.ToUpperInvariant()}{to.ToUpperInvariant()}";
        if (fx.TryGetValue(pair, out var cached)) return cached;
        using var res = await client.GetAsync($"https://api.frankfurter.dev/v1/latest?base={Uri.EscapeDataString(from)}&symbols={Uri.EscapeDataString(to)}");
        if (!res.IsSuccessStatusCode) return null;
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("rates", out var rates) && ReadDecimal(rates, to.ToUpperInvariant()) is > 0 and var rate)
            {
                fx[pair] = rate;
                return rate;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return null;
    }

    private static async Task<decimal?> TwelveDataRate(HttpClient client, string apiKey, string from, string to, Dictionary<string, decimal> fx, Queue<DateTime> window)
    {
        if (from.Length == 0 || to.Length == 0) return null;
        string pair = $"{from.ToUpperInvariant()}{to.ToUpperInvariant()}";
        if (fx.TryGetValue(pair, out var cached)) return cached;
        await PaceTwelveData(window);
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

    public static Dictionary<string, (string Ticker, string Exchange)> ReadOpenFigiBatch(string json, IReadOnlyList<string> isins)
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;
            int count = Math.Min(doc.RootElement.GetArrayLength(), isins.Count);
            for (int i = 0; i < count; i++)
            {
                if (ReadOpenFigiEntry(doc.RootElement[i], isins[i]) is { } hit) result[isins[i]] = hit;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return result;
    }

    private static (string Ticker, string Exchange)? ReadOpenFigiEntry(JsonElement entry, string isin)
    {
        if (!entry.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
        bool euIsin = isin.StartsWith("IE", StringComparison.OrdinalIgnoreCase)
            || isin.StartsWith("LU", StringComparison.OrdinalIgnoreCase)
            || isin.StartsWith("DE", StringComparison.OrdinalIgnoreCase);
        (string Ticker, string Exchange)? bestUs = null, bestEu = null, fallback = null;
        foreach (var item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("ticker", out var tEl) || tEl.GetString() is not { Length: > 0 } ticker) continue;
            if (ticker.Contains(' ') || ticker.Contains('/')) continue;
            string exch = item.TryGetProperty("exchCode", out var eEl) ? eEl.GetString() ?? "" : "";
            string sector = item.TryGetProperty("marketSector", out var mEl) ? mEl.GetString() ?? "" : "";
            string type = item.TryGetProperty("securityType", out var sEl) ? sEl.GetString() ?? "" : "";
            bool equity = sector.Length == 0 || sector.Equals("Equity", StringComparison.OrdinalIgnoreCase);
            bool primaryType = type.Length == 0 || type is "Common Stock" or "ETP" or "ADR" or "REIT";
            if (equity && primaryType)
            {
                if (exch == "US" && (!euIsin || ticker.Length <= 4)) bestUs ??= (ticker, exch);
                if (exch is "GY" or "GR" or "LN" or "FP" or "NA") bestEu ??= (ticker, exch);
            }
            fallback ??= (ticker, exch);
        }
        return euIsin ? (bestEu ?? bestUs ?? fallback) : (bestUs ?? bestEu ?? fallback);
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

    private sealed class DailyUsage
    {
        public string Date { get; set; } = "";
        public Dictionary<string, int> Counts { get; set; } = [];
    }

    private static DailyUsage LoadUsage()
    {
        string today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        try
        {
            if (File.Exists(UsageFile) && JsonSerializer.Deserialize<DailyUsage>(File.ReadAllText(UsageFile)) is { } u && u.Date == today)
                return u;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new DailyUsage { Date = today };
    }

    private static void SaveUsage(DailyUsage usage)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(UsageFile)!); File.WriteAllText(UsageFile, JsonSerializer.Serialize(usage)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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

/// <summary>Lets the user configure one or more personal BYOK price providers in fallback order.</summary>
public sealed class PriceSourceWindow : FormWindow
{
    private readonly TextBox _finnhub = new(), _twelvedata = new(), _eodhd = new(), _eodhdLimit = new() { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };

    public PriceSourceWindow(Window owner) : base(owner, L.T("Price source"), 560)
    {
        Intro.Children.Add(Quiet(L.T("Enter your free personal API key for one or more providers. Leave unused ones empty. Providers are tried from top to bottom until a price is found.")));
        Intro.Margin = new(0, 0, 0, 10);

        int? savedLimit = PriceService.DefaultEodhdLimit;
        foreach (string line in PriceService.Sources)
        {
            if (!PriceService.TryParseProvider(line, out var p, out var k, out var lim)) continue;
            if (p == "finnhub") _finnhub.Text = k;
            else if (p == "twelvedata") _twelvedata.Text = k;
            else if (p == "eodhd") { _eodhd.Text = k; savedLimit = lim; }
        }
        _eodhdLimit.Text = savedLimit?.ToString(CultureInfo.InvariantCulture) ?? "";

        TextBlock Link(string host, string url, string note)
        {
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Viz.Ink2");
            tb.Inlines.Add(note + " ");
            var hl = new Hyperlink(new Run(L.F("Get a free API key at {0}", host)));
            hl.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            };
            tb.Inlines.Add(hl);
            return tb;
        }

        Row("Finnhub", _finnhub);
        Row("", Link("finnhub.io", "https://finnhub.io/register", L.T("60 requests/min, US stocks (converted via ECB rates).")));

        Row("Twelve Data", _twelvedata);
        Row("", Link("twelvedata.com", "https://twelvedata.com/", L.T("800 requests/day, 8/min (auto-paced).")));

        Row("EODHD", _eodhd);
        int used = PriceService.UsedToday("eodhd");
        var limitPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        limitPanel.Children.Add(_eodhdLimit);
        var usedText = Quiet(L.F("calls/day (0 = unlimited, used today: {0})", used));
        usedText.Margin = new(8, 0, 0, 0);
        limitPanel.Children.Add(usedText);
        Row(L.T("Daily limit"), limitPanel);
        Row("", Link("eodhd.com", "https://eodhd.com/register", L.T("Supports ISIN and European ETFs/stocks (free tier: 20 calls/day).")));

        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Save"), Dock.Right, (_, _) =>
        {
            var lines = new List<string>();
            static bool BadKey(string s) => s.Length > 0 && s.Any(char.IsWhiteSpace);
            string fh = _finnhub.Text.Trim(), td = _twelvedata.Text.Trim(), eo = _eodhd.Text.Trim();
            if (BadKey(fh) || BadKey(td) || BadKey(eo)) { Fail(L.T("API keys cannot contain spaces.")); return; }
            if (fh.Length > 0) lines.Add($"finnhub:{fh}");
            if (td.Length > 0) lines.Add($"twelvedata:{td}");
            if (eo.Length > 0)
            {
                string limText = _eodhdLimit.Text.Trim();
                int limit = 0;
                if (limText.Length > 0 && (!int.TryParse(limText, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) || limit < 0))
                {
                    Fail(L.T("Enter a whole number for the daily limit, or 0 for unlimited."));
                    return;
                }
                lines.Add(limit > 0 ? $"eodhd:{eo}|limit={limit}" : $"eodhd:{eo}");
            }
            PriceService.SaveSources(lines);
            DialogResult = true;
        }).IsDefault = true;
    }
}
