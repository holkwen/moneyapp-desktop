using System.Globalization;
using System.IO;
using System.Text;

namespace MoneyAppDesktop;

public enum Kind { Opening, Expense, Income, Refund, Investment, Transfer, Correction }

/// <summary>What a transaction counts towards. Refunds count as negative expenses.</summary>
public enum Flow { None, Expense, Income, Investment }

public sealed record Transaction(
    long Id, Kind Kind, string Currency, decimal Amount, string Category, string Subcategory,
    DateOnly Date, TimeOnly? Time, string From, string To, string Note, string Project, string Payee)
{
    /// <summary>The same on all devices; Id only gives the order.</summary>
    public string Uid { get; init; } = "";
    /// <summary>Category and subcategory as in the file, whatever names are shown.</summary>
    public string Key { get; init; } = "";
    // Amount is the value in the main currency. On an account in another one, this is what really moved there, as in the file.
    public decimal? FromAmount { get; init; }
    public decimal? ToAmount { get; init; }
    /// <summary>A line of the broker data that counts as investment or income. It is not an entry of the app.</summary>
    public bool AtBroker { get; init; }
    public string FromCode { get; init; } = "";
    public string ToCode { get; init; } = "";
    /// <summary>The change of an account's balance, in its own currency.</summary>
    public decimal In(string account) => (To == account ? ToAmount ?? Amount : 0) - (From == account ? FromAmount ?? Amount : 0);
    /// <summary>What moved on accounts in other currencies, for the list; empty if there are none.</summary>
    public string InAccounts
    {
        get
        {
            if (FromCode.Length + ToCode.Length == 0) return "";
            string from = Money.In(FromAmount ?? Amount, FromCode), to = Money.In(ToAmount ?? Amount, ToCode);
            return From.Length == 0 ? to : To.Length == 0 ? "-" + from : FromCode == ToCode ? from : $"{from} → {to}";
        }
    }
    public DateTime When => Date.ToDateTime(Time ?? TimeOnly.MinValue);
    public string TimeText => Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
    /// <summary>Negative when money leaves; transfers stay positive because they change no total.</summary>
    public decimal Signed => Kind is Kind.Expense or Kind.Investment || (Kind == Kind.Correction && From.Length > 0) ? -Amount : Amount;
    public Flow Flow => Kind switch
    {
        Kind.Expense or Kind.Refund => Flow.Expense,
        Kind.Income => Flow.Income,
        Kind.Investment => Flow.Investment,
        _ => Flow.None,
    };
    /// <summary>The amount this adds to its flow's total.</summary>
    public decimal FlowAmount => Kind == Kind.Refund ? -Amount : Amount;
    public string Account => Kind == Kind.Transfer ? $"{From} → {To}" : From.Length > 0 ? From : To;
    public bool Touches(string account) => From == account || To == account;
}

public sealed record Period(string Name, DateOnly From, DateOnly To)
{
    public bool Contains(DateOnly d) => d >= From && d <= To;
    public Period YearEarlier() => new(Name, From.AddYears(-1), To.AddYears(-1));
    public override string ToString() => Name;
}

public sealed record MonthRow(DateOnly Month, decimal Income, decimal Expense, decimal Invested, decimal NetWorth)
{
    public DateTime MonthDate => Month.ToDateTime(TimeOnly.MinValue);
    public decimal Saved => Income - Expense;
}

public sealed class Ledger
{
    public required IReadOnlyList<Transaction> All { get; init; }
    public required IReadOnlyList<Transaction> Entries { get; init; } // without opening balances
    public required int Skipped { get; init; }
    public CategoryBook Categories { get; init; } = CategoryBook.Empty;
    /// <summary>Accounts in other currencies, and the rates.</summary>
    public CurrencyBook Rates { get; init; } = CurrencyBook.Empty;
    /// <summary>The last prices saved in the file, as one record.</summary>
    public System.Text.Json.Nodes.JsonObject? Prices { get; init; }
    /// <summary>Broker data saved in the file, by id, without deleted records and prices. Empty for files that have none.</summary>
    public IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonObject> Records { get; init; } = new Dictionary<string, System.Text.Json.Nodes.JsonObject>();

    /// <summary>Recurring payments, by key, without deleted ones.</summary>
    public IReadOnlyDictionary<string, Rule> Rules { get; init; } = new Dictionary<string, Rule>();
    /// <summary>The ids of all entries and of deleted ones. A skipped recurring payment counts as deleted.</summary>
    public IReadOnlySet<string> Known { get; init; } = new HashSet<string>();
    public string Main => All.Count > 0 ? All[0].Currency : "";

    public static Ledger Create(List<Transaction> all, int skipped, CategoryBook? categories = null, Dictionary<string, System.Text.Json.Nodes.JsonObject>? records = null, CurrencyBook? rates = null,
        Dictionary<string, Rule>? rules = null, HashSet<string>? known = null)
    {
        var entries = all.Where(t => t.Kind != Kind.Opening).OrderBy(t => t.When).ThenBy(t => t.Id).ToList();
        return new Ledger { All = all, Entries = entries, Skipped = skipped, Categories = categories ?? CategoryBook.Empty, Rates = rates ?? CurrencyBook.Empty, Rules = rules ?? [], Known = known ?? [], Records = records?.Where(r => r.Key != BrokerRecords.PricesId).ToDictionary() ?? [], Prices = records?.GetValueOrDefault(BrokerRecords.PricesId) };
    }

    // a new file has only opening balances
    public DateOnly First => Entries.Count > 0 ? Entries[0].Date : DateOnly.FromDateTime(DateTime.Today);
    public DateOnly Last => Entries.Count > 0 ? Entries[^1].Date : DateOnly.FromDateTime(DateTime.Today);
    public IReadOnlyList<string> Currencies => All.Select(t => t.Currency).Distinct().ToList();

    public IReadOnlyList<Period> Periods()
    {
        var month = new DateOnly(Last.Year, Last.Month, 1);
        var list = new List<Period>
        {
            new(L.T("Last 12 months"), month.AddMonths(-11), Last),
            new(L.T("This month"), month, Last),
            new(L.T("All time"), First, Last),
        };
        for (int y = Last.Year; y >= First.Year; y--)
            list.Add(new(y.ToString(CultureInfo.InvariantCulture), new(y, 1, 1), y == Last.Year ? Last : new(y, 12, 31)));
        return list;
    }

    /// <summary>The same dates one year earlier, or null when the data does not fully cover them.</summary>
    public Period? Comparison(Period p) => p.YearEarlier() is var e && e.From >= First ? e : null;

    public IEnumerable<Transaction> In(Period p) => Entries.Where(t => p.Contains(t.Date));

    public decimal Sum(Period p, Flow flow) => Total(In(p), flow);

    public static decimal Total(IEnumerable<Transaction> items, Flow flow) => items.Where(t => t.Flow == flow).Sum(t => t.FlowAmount);

    /// <summary>The other currencies of accounts in use.</summary>
    public IReadOnlyList<string> OtherCurrencies => All.SelectMany(t => new[] { t.FromCode, t.ToCode }).Where(c => c.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>The balances in the main currency. The newest rates count for the end of the data, those of the time for earlier days.</summary>
    public Dictionary<string, decimal> Worth(DateOnly at) => Balances(at).ToDictionary(b => b.Key, b => Rates.Worth(b.Key, b.Value, at >= Last ? DateOnly.MaxValue : at));

    /// <summary>Each account in its own currency.</summary>
    public Dictionary<string, decimal> Balances(DateOnly at)
    {
        var result = new Dictionary<string, decimal>();
        foreach (var t in All)
        {
            if (t.From.Length > 0) result.TryAdd(t.From, 0);
            if (t.To.Length > 0) result.TryAdd(t.To, 0);
            if (t.Kind != Kind.Opening && t.Date > at) continue;
            if (t.From.Length > 0) result[t.From] -= t.FromAmount ?? t.Amount;
            if (t.To.Length > 0) result[t.To] += t.ToAmount ?? t.Amount;
        }
        return result;
    }

    public IReadOnlyList<MonthRow> Months(Period p)
    {
        var byMonth = In(p).ToLookup(t => new DateOnly(t.Date.Year, t.Date.Month, 1));
        bool others = OtherCurrencies.Count > 0; // then rates change the total, too
        decimal worth = others ? 0 : Balances(p.From.AddDays(-1)).Values.Sum();
        var rows = new List<MonthRow>();
        for (var m = new DateOnly(p.From.Year, p.From.Month, 1); m <= p.To; m = m.AddMonths(1))
        {
            decimal inc = Total(byMonth[m], Flow.Income);
            decimal exp = Total(byMonth[m], Flow.Expense);
            decimal invested = Total(byMonth[m], Flow.Investment);
            var end = m.AddMonths(1).AddDays(-1);
            if (others) worth = Worth(end < p.To ? end : p.To).Values.Sum();
            else worth += inc - exp - invested + byMonth[m].Where(t => t.Kind == Kind.Correction).Sum(t => t.Signed);
            rows.Add(new(m, inc, exp, invested, worth));
        }
        return rows;
    }
}

public static class CsvImporter
{
    // AndroMoney translates the column names, so columns are identified by position:
    // Id, Currency, Amount, Category, Subcategory, Date, Expense account, Income account,
    // Note, Periodic, Project, Payee, uid, Time[, status]
    private const int MinColumns = 14;

    public static Ledger Load(string path)
    {
        string text;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            text = reader.ReadToEnd();

        var rows = Parse(text);
        int header = rows.FindIndex(r => r.Count >= MinColumns && r[0].Trim() == "Id");
        if (header is < 0 or > 5)
            throw new InvalidDataException(L.T("This does not look like an AndroMoney CSV export."));

        var all = new List<Transaction>();
        int skipped = 0;
        foreach (var r in rows.Skip(header + 1))
        {
            if (r.All(string.IsNullOrWhiteSpace)) continue;
            if (ToTransaction(r) is { } t) all.Add(t); else skipped++;
        }
        return all.Any(t => t.Kind != Kind.Opening) ? Ledger.Create(all, skipped) : throw new InvalidDataException(L.T("The file contains no transactions."));
    }

    public static bool IsExport(string path)
    {
        try { return Load(path).All.Count > 0; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    private static Transaction? ToTransaction(List<string> r)
    {
        var inv = CultureInfo.InvariantCulture;
        if (r.Count < MinColumns) return null;
        if (!long.TryParse(r[0], NumberStyles.Integer, inv, out var id)) return null;
        if (!decimal.TryParse(r[2], NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, inv, out var amount)) return null;
        if (!DateOnly.TryParseExact(r[5], "yyyyMMdd", inv, DateTimeStyles.None, out var date)) return null;
        string from = r[6].Trim(), to = r[7].Trim();
        if (from.Length == 0 && to.Length == 0) return null;

        // "1715" is 17:15 and "710" is 07:10; "0" is what the app writes when no time was recorded
        TimeOnly? time = r[13] is not ("" or "0")
            && TimeOnly.TryParseExact(r[13].PadLeft(4, '0'), "HHmm", inv, DateTimeStyles.None, out var parsed) ? parsed : null;

        var kind = r[3] == "SYSTEM" && r[4] == "INIT_AMOUNT" ? Kind.Opening : CategoryBook.Empty.KindOf(r[3].Trim(), from, to);
        return new(id, kind, r[1], amount, r[3].Trim(), r[4].Trim(), date, time, from, to, r[8].Trim(), r[10].Trim(), r[11].Trim()) { Uid = r[12].Trim(), Key = kind == Kind.Opening ? "|" : $"{r[3].Trim()}|{r[4].Trim()}" };
    }

    /// <summary>RFC 4180 parser: handles quoted commas, doubled quotes and line breaks inside quotes.</summary>
    public static List<List<string>> Parse(string s, char separator = ',')
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        void EndField() { row.Add(field.ToString()); field.Clear(); }
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < s.Length && s[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == separator) EndField();
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < s.Length && s[i + 1] == '\n') i++;
                EndField(); rows.Add(row); row = [];
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { EndField(); rows.Add(row); }
        return rows;
    }
}
