using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MoneyAppDesktop;

public enum MoveType { Buy, Sell, Dividend, Interest, Transfer, Internal, Fee, Tax, SharesOut, SharesIn, Unknown }

/// <summary>One line of a broker export. Cash is what it changed in the cash balance, after fee and tax.</summary>
public sealed record BrokerMove(string Broker, DateTime When, MoveType Type, string Isin, string Name, decimal Shares, decimal Cash, decimal Fee, decimal Tax,
    decimal Price, decimal Value, string Partner, string PartnerAccount, string Text, string Key)
{
    /// <summary>Start of the key of moves that the user typed.</summary>
    public const string Own = "own|";
    public bool IsOwn => Key.StartsWith(Own, StringComparison.Ordinal);
    /// <summary>A purchase made by a savings plan.</summary>
    public bool Planned { get; init; }
    /// <summary>The rule that read it, and the line it came from by column name.</summary>
    public string Source { get; init; } = "";
    public IReadOnlyDictionary<string, string> Original { get; init; } = new Dictionary<string, string>();
    public DateOnly Date => DateOnly.FromDateTime(When);
    /// <summary>A savings plan collected from the bank account. The app books these as an investment, not as a transfer.</summary>
    public bool IsPlan => Type == MoveType.Transfer && Text.Contains("Sparplan", StringComparison.OrdinalIgnoreCase);
}

public static class BrokerImporter
{
    /// <summary>All moves that were understood, oldest first. Overlapping exports of the same broker are counted once.</summary>
    public static (List<BrokerMove> Moves, int Skipped) Load(IEnumerable<string> paths) => Sort(ReadAll(paths));

    public static (List<BrokerMove> Moves, int Skipped) Sort(IReadOnlyCollection<BrokerMove> all) =>
        // shares must leave one place before they arrive in another
        (all.Where(m => m.Type != MoveType.Unknown).OrderBy(m => m.When).ThenBy(m => m.Type != MoveType.SharesOut).ToList(), all.Count(m => m.Type == MoveType.Unknown));

    /// <summary>Every line, including those not understood, in the order of the files.</summary>
    public static List<BrokerMove> ReadAll(IEnumerable<string> paths)
    {
        var moves = new Dictionary<string, BrokerMove>();
        foreach (var path in paths)
            foreach (var m in Read(path)) moves[m.Key] = m;
        return moves.Values.ToList();
    }

    public static bool IsExport(string path)
    {
        try { return Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase) && Load([path]).Moves.Count > 0; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    private static IEnumerable<BrokerMove> Read(string path)
    {
        string text;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8)) text = reader.ReadToEnd();
        string first = text.Split('\n', 2)[0];
        List<string> Columns(char separator) => CsvImporter.Parse(first, separator).FirstOrDefault()?.Select(c => c.Trim()).ToList() ?? [];
        var importer = BrokerRules.All.FirstOrDefault(i => i.Recognizes(Columns(i.Separator[0]).ToHashSet()))
            ?? throw new InvalidDataException($"{Path.GetFileName(path)} is not from a broker the app knows. The README explains how to add one.");
        var columns = Columns(importer.Separator[0]);
        return CsvImporter.Parse(text, importer.Separator[0]).Skip(1).Where(r => !r.All(string.IsNullOrWhiteSpace))
            .Select(row => Read(importer, columns.Zip(row).Where(c => c.Second.Trim().Length > 0).DistinctBy(c => c.First).ToDictionary(c => c.First, c => c.Second.Trim())))
            .OfType<BrokerMove>().ToList();
    }

    /// <summary>One line, by column name. A line that is not understood becomes Unknown, so that it can be saved and read again later.</summary>
    public static BrokerMove? Read(BrokerRule importer, IReadOnlyDictionary<string, string> line)
    {
        BrokerMove? move;
        try { move = importer.Read(name => line.GetValueOrDefault(name, "")); }
        catch (Exception ex) when (ex is FormatException or OverflowException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            string key = "unknown-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", line.Select(c => $"{c.Key}={c.Value}")))))[..24];
            move = new(importer.Broker, DateTime.MinValue, MoveType.Unknown, "", "", 0, 0, 0, 0, 0, 0, "", "", "", key);
        }
        return move == null ? null : move with { Source = importer.Id, Original = line };
    }
}

/// <summary>One security at one broker. Cost includes fees.</summary>
public sealed class Holding(string broker, string isin)
{
    public string Broker { get; } = broker;
    public string Isin { get; } = isin;
    public string Name { get; set; } = "";
    public decimal Shares { get; set; }
    public decimal Cost { get; set; }
    public decimal Dividends { get; set; }
    public decimal Realised { get; set; }
    /// <summary>Shares came from elsewhere, so their value on arrival stands in for the unknown cost.</summary>
    public bool Estimated { get; set; }
    public bool IsOpen => Math.Abs(Shares) > 0.000001m;
    public decimal? Average => IsOpen ? Cost / Shares : null;
    public Price? Now { get; set; }
    public decimal? PriceNow => Now?.Value;
    public DateTime? PriceTime => Now?.Time;
    public string PriceSource => Now?.Source ?? "";
    /// <summary>Value at the last known price; null without one.</summary>
    public decimal? Worth => Now == null ? null : Shares * Now.Value;
    public decimal? Gain => Worth - Cost;
    public decimal? GainShare => Cost > 0 ? Gain / Cost : null;
    public string PriceNote => Now == null ? L.T("No price yet") : Now.Source.Length > 0 ? L.F("Price of {0:g} ({1})", Now.Time, Now.Source) : L.F("Price of {0:g}", Now.Time);
    public string CostNote => Estimated ? L.T("Estimated: some shares came from another broker, and their value on arrival was used") : L.T("What you paid, including fees");
    public string CostText => (Estimated ? "≈ " : "") + Cost.ToString("N2", CultureInfo.CurrentCulture);
}

/// <summary>Securities are at current prices, or at cost where there is none. Savings is a cash account at the broker that its export leaves out.</summary>
public sealed record BrokerSummary(string Broker, string? Account, decimal PaidIn, decimal Plans, decimal Withdrawn, decimal Cash, decimal Cost, decimal Elsewhere, decimal? InApp, decimal Securities, decimal Later)
{
    public decimal Net => PaidIn - Withdrawn;
    /// <summary>
    /// What the broker moved there, plus everything that only the app knows: interest, and payments made directly from or to it.
    /// Savings plans are left out because the app books them as investments, not as transfers.
    /// </summary>
    public decimal Savings => Elsewhere > 0 && InApp is { } app ? Elsewhere + app - (PaidIn - Plans - Withdrawn) : 0;
    /// <summary>Later are entries made after the export. Those of a broker with savings are part of Savings already.</summary>
    public decimal Total => Securities + Cash + Savings + (Savings == 0 ? Later : 0);
}

public sealed class Portfolio
{
    public required IReadOnlyList<BrokerMove> Moves { get; init; }
    public required IReadOnlyList<Holding> Holdings { get; init; }
    public required int Skipped { get; init; }
    /// <summary>The last move in each broker's export. Trades typed by the user count only after it.</summary>
    public required IReadOnlyDictionary<string, DateTime> LastExported { get; init; }
    public required IReadOnlyList<TradeLine> Trades { get; init; }
    /// <summary>Set if a typed sale has more shares than were there at the time.</summary>
    public required string? Oversold { get; init; }
    public IReadOnlyDictionary<string, DateOnly> Until => LastExported.ToDictionary(x => x.Key, x => DateOnly.FromDateTime(x.Value));

    public IEnumerable<string> Brokers => Moves.Select(m => m.Broker).Distinct().Order();
    public decimal Sum(params MoveType[] types) => Moves.Where(m => types.Contains(m.Type)).Sum(m => m.Cash);

    /// <summary>The app's account for a broker: the one that carries its name.</summary>
    public static string? AccountFor(string broker, IEnumerable<string> accounts) =>
        accounts.Where(a => a.Contains(broker, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Length).ThenBy(a => a, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>Adds the typed trades that the exports do not cover yet, and says what became of each one.</summary>
    private static List<TradeLine> AddTrades(List<BrokerMove> moves, IReadOnlyList<Trade> trades, Dictionary<string, DateTime> last)
    {
        var lines = new List<TradeLine>();
        var used = new HashSet<string>();
        var exported = moves.ToList();
        // savings plan money that was collected, but not spent yet when the export was made
        var waiting = exported.Where(m => m.IsPlan).ToList();
        bool Take(string broker, decimal amount, DateOnly date) => waiting.FirstOrDefault(d => d.Broker == broker && Math.Abs(d.Cash - amount) <= 0.02m
            && date.DayNumber - d.Date.DayNumber is >= 0 and <= 14) is { } deposit && waiting.Remove(deposit);
        foreach (var m in exported.Where(m => m.Planned)) Take(m.Broker, -m.Cash, m.Date);

        foreach (var (t, i) in trades.Select((t, i) => (t, i)).OrderBy(x => x.t.Date).ThenBy(x => x.t.Entered).ThenBy(x => x.i))
        {
            if (!last.TryGetValue(t.Broker, out var until)) { lines.Add(new(t, TradeState.NoExport)); continue; }
            // only lines that were not in the export yet when the trade was typed can be the same trade
            if (exported.FirstOrDefault(m => m.When > t.Known && !used.Contains(m.Key) && t.Matches(m)) is { } same)
            {
                used.Add(same.Key);
                lines.Add(new(t, TradeState.InExport));
            }
            else if (t.Date < DateOnly.FromDateTime(until)) lines.Add(new(t, TradeState.NotInExport));
            else
            {
                var move = t.ToMove(i);
                if (t.Plan && !Take(t.Broker, t.Amount, t.Date))
                    moves.Add(new(t.Broker, move.When, MoveType.Transfer, "", "", 0, t.Amount, 0, 0, 0, 0, "", "", "Sparplan", move.Key + "|paid"));
                moves.Add(move);
                lines.Add(new(t, TradeState.Counted));
            }
        }
        return lines;
    }

    /// <summary>Savings plans that were active lately, with the next purchase.</summary>
    public List<PlanDue> PlansDue(IReadOnlyDictionary<string, Price> prices) => Moves.Where(m => m.Planned && m.Type == MoveType.Buy).GroupBy(m => (m.Broker, m.Isin)).Select(g => g.Last())
        .Where(m => m.Date >= Until[m.Broker].AddDays(-45))
        .Select(m => new PlanDue(m.Broker, m.Isin, m.Name, Math.Round(-m.Cash, 2), m.Date.AddMonths(1), prices.GetValueOrDefault(m.Isin)?.Value ?? (m.Price > 0 ? m.Price : null)))
        .OrderBy(p => p.Due).ToList();

    public static Portfolio Load(IEnumerable<string> paths, IReadOnlyList<Trade>? trades = null)
    {
        var (moves, skipped) = BrokerImporter.Load(paths);
        return Create(moves, skipped, trades ?? []);
    }

    public static Portfolio Create(List<BrokerMove> moves, int skipped, IReadOnlyList<Trade> trades)
    {
        if (moves.Count == 0) throw new InvalidDataException("The file contains no transactions.");
        var last = moves.GroupBy(m => m.Broker).ToDictionary(g => g.Key, g => g.Max(m => m.When));
        var lines = AddTrades(moves, trades, last);
        moves = moves.OrderBy(m => m.When).ToList(); // keeps the order within the same moment
        string? oversold = null;
        var holdings = new Dictionary<(string, string), Holding>();
        var transit = new Dictionary<string, (decimal Shares, decimal Cost, bool Estimated)>(); // shares on their way between brokers
        (decimal Cost, bool Estimated)? exchanged = null; // an ISIN replaced by another one

        foreach (var m in moves.Where(m => m.Isin.Length > 0))
        {
            if (!holdings.TryGetValue((m.Broker, m.Isin), out var h)) holdings[(m.Broker, m.Isin)] = h = new(m.Broker, m.Isin);
            if (m.Name.Length > 0) h.Name = m.Name;
            switch (m.Type)
            {
                case MoveType.Buy:
                    h.Shares += m.Shares;
                    h.Cost -= m.Cash;
                    break;
                case MoveType.Sell:
                    // a merger pays the money and removes the shares in two separate lines
                    decimal sold = m.Shares == 0 ? h.Shares : -m.Shares, cost = h.Shares == 0 ? 0 : h.Cost * Math.Min(1, sold / h.Shares);
                    if (m.Shares == 0 && h.Shares == 0 && transit.Remove(m.Isin, out var gone)) cost = gone.Cost;
                    h.Realised += m.Cash + m.Tax - cost;
                    h.Cost -= cost;
                    h.Shares -= sold;
                    break;
                case MoveType.Dividend:
                    h.Dividends += m.Cash;
                    break;
                case MoveType.SharesOut:
                    if (h.Shares == 0) break; // already paid out in a merger
                    decimal left = h.Cost * Math.Min(1, -m.Shares / h.Shares);
                    h.Shares += m.Shares;
                    h.Cost -= left;
                    if (m.Text.StartsWith("EXCHANGE")) exchanged = (left, h.Estimated);
                    else
                    {
                        var t = transit.GetValueOrDefault(m.Isin);
                        transit[m.Isin] = (t.Shares - m.Shares, t.Cost + left, t.Estimated || h.Estimated);
                    }
                    break;
                case MoveType.SharesIn:
                    h.Shares += m.Shares;
                    if (m.Text == "Split") break;
                    if (m.Text.StartsWith("EXCHANGE") && exchanged is { } x) { h.Cost += x.Cost; h.Estimated |= x.Estimated; exchanged = null; }
                    else if (transit.TryGetValue(m.Isin, out var t) && t.Shares >= m.Shares)
                    {
                        decimal part = t.Cost * m.Shares / t.Shares;
                        h.Cost += part;
                        h.Estimated |= t.Estimated;
                        if (t.Shares == m.Shares) transit.Remove(m.Isin); else transit[m.Isin] = (t.Shares - m.Shares, t.Cost - part, t.Estimated);
                    }
                    else { h.Cost += m.Value; h.Estimated = true; }
                    break;
            }
            if (m.IsOwn && h.Shares < -0.000001m) oversold ??= h.Name;
            if (!h.IsOpen) (h.Shares, h.Cost) = (0, 0);
        }
        return new() { Moves = moves, Skipped = skipped, LastExported = last, Trades = lines, Oversold = oversold, Holdings = holdings.Values.OrderByDescending(h => h.Cost).ThenBy(h => h.Name).ToList() };
    }

    public void SetPrices(IReadOnlyDictionary<string, Price> prices)
    {
        foreach (var h in Holdings) h.Now = h.IsOpen ? prices.GetValueOrDefault(h.Isin) : null;
    }

    /// <summary>All accounts of the app, with the brokers' accounts replaced by what is really there.</summary>
    public (decimal Total, decimal Other, IReadOnlyList<BrokerSummary> Brokers) Wealth(Ledger ledger)
    {
        var brokers = Brokers.Select(b => Summary(b, ledger)).ToList();
        decimal other = ledger.Worth(DateOnly.MaxValue).Where(a => brokers.All(b => b.Account != a.Key)).Sum(a => a.Value);
        return (other + brokers.Sum(b => b.Total), other, brokers);
    }

    public BrokerSummary Summary(string broker, Ledger? ledger)
    {
        var own = Moves.Where(m => m.Broker == broker).ToList();
        var balances = ledger?.Worth(DateOnly.MaxValue) ?? [];
        string? account = AccountFor(broker, balances.Keys);
        decimal later = account == null ? 0 : ledger!.Entries.Where(t => t.Date > Until[broker]).Sum(t => (t.To == account ? t.Amount : 0) - (t.From == account ? t.Amount : 0));
        decimal cash = own.Sum(m => m.Cash), elsewhere = -own.Where(m => m.Type == MoveType.Internal).Sum(m => m.Cash);
        // a typed purchase can cost more than the cash there: the money must have come from the savings
        if (cash < 0 && elsewhere > 0) (cash, elsewhere) = (0, elsewhere + cash);
        return new(broker, account, own.Where(m => m.Type == MoveType.Transfer && m.Cash > 0).Sum(m => m.Cash), own.Where(m => m.IsPlan).Sum(m => m.Cash), -own.Where(m => m.Type == MoveType.Transfer && m.Cash < 0).Sum(m => m.Cash),
            cash, Holdings.Where(h => h.Broker == broker).Sum(h => h.Cost), elsewhere, account == null ? null : balances[account],
            Holdings.Where(h => h.Broker == broker).Sum(h => h.Worth ?? h.Cost), later);
    }

    /// <summary>The broker's transfers in the form the bank check understands. Savings plans are left out: the app books them as investments of the bank account.</summary>
    public BankData? TransfersOf(string broker)
    {
        var own = Moves.Where(m => m.Broker == broker).ToList();
        var bookings = own.Where(m => m.Type == MoveType.Transfer && !m.IsPlan)
            .Select(m => new Booking(m.Date, m.Date, m.Cash, m.Partner.Length > 0 ? m.Partner : "Own account", m.Text, 0, $"{m.Text} {m.PartnerAccount}", m.Key)).ToList();
        return bookings.Count == 0 ? null : new(bookings, [], 0) { Partial = own.Any(m => m.Type == MoveType.Internal), Until = Until[broker] };
    }
}
