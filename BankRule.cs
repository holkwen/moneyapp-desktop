using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace MoneyAppDesktop;

/// <summary>Which column of the export holds what. Of several names, the first one present is used.</summary>
public sealed record BankColumns
{
    public string[] Date { get; init; } = [];
    /// <summary>The day of a purchase, if it differs from the day of booking.</summary>
    public string[] Bought { get; init; } = [];
    public string[] Amount { get; init; } = [];
    /// <summary>Instead of Amount, if money out and money in have columns of their own.</summary>
    public string[] MoneyOut { get; init; } = [];
    public string[] MoneyIn { get; init; } = [];
    /// <summary>Says whether money came or went, if the amount has no sign. See BankRule.OutWords.</summary>
    public string[] Direction { get; init; } = [];
    public string[] Payee { get; init; } = [];
    /// <summary>Used if the payee is empty, for banks with separate columns for sender and recipient.</summary>
    public string[] Payer { get; init; } = [];
    public string[] Purpose { get; init; } = [];
    /// <summary>The text the patterns are applied to; without one, the purpose.</summary>
    public string[] Details { get; init; } = [];
    public string[] Balance { get; init; } = [];
    /// <summary>The number of the own account.</summary>
    public string[] Account { get; init; } = [];
}

/// <summary>How to read the CSV export of one bank. Contains no bookings, so it can be passed on.</summary>
public sealed record BankRule
{
    public string Name { get; init; } = "";
    /// <summary>The columns a file must have. Without them, those for date and amount are enough.</summary>
    public string[] Recognize { get; init; } = [];
    /// <summary>For files without column names: how many columns there are. They are then called "Column 1" and so on.</summary>
    public int WithoutHeader { get; init; }
    /// <summary>Patterns that columns must match in every line, to tell apart files with the same columns.</summary>
    public Dictionary<string, string> Requires { get; init; } = [];
    /// <summary>Patterns for the lines to read; others are left out.</summary>
    public Dictionary<string, string> Only { get; init; } = [];
    public string Separator { get; init; } = ";";
    public string Decimal { get; init; } = ",";
    public string[] Dates { get; init; } = ["d.M.yyyy"];
    /// <summary>Amounts are whole cents.</summary>
    public bool Cents { get; init; }
    /// <summary>Payments are positive and money received negative.</summary>
    public bool Reversed { get; init; }
    public string[] OutWords { get; init; } = [];
    public BankColumns Columns { get; init; } = new();
    public bool Card { get; init; }
    /// <summary>In percent: what the card adds to payments in other currencies.</summary>
    public decimal ForeignFee { get; init; }
    /// <summary>In percent: what the card deducts from purchases without always saying so.</summary>
    public decimal Cashback { get; init; }
    /// <summary>
    /// Regular expressions for what is hidden in the text. The names of their groups say what was found: payee, purpose, bought
    /// (a day as 2026-12-31), cash (withdrawn at the checkout), included (cashback or a fee that the amount contains), balance
    /// (at the end of that day), opening (the line is the balance to begin with). A group called sign belongs to included or balance.
    /// </summary>
    public string[] Patterns { get; init; } = [];
    /// <summary>What makes a line the same in the next export: {date}, {amount} and column names. Without it, the whole line.</summary>
    public string Identity { get; init; } = "";

    internal static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };
    public static BankRule Parse(string json)
    {
        try
        {
            var r = JsonSerializer.Deserialize<BankRule>(json, Json) ?? throw new InvalidDataException("The rule is empty.");
            if (r.Name.Length == 0 || r.Separator.Length != 1 || r.Decimal is not ("," or ".") || r.Dates.Length == 0 || r.Columns.Date.Length == 0 || !r.HasAmount) throw new InvalidDataException("The rule is incomplete.");
            foreach (string p in r.Patterns.Concat(r.Requires.Values).Concat(r.Only.Values)) _ = Expression(p);
            return r;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NullReferenceException or NotSupportedException) { throw new InvalidDataException("The rule could not be read. " + ex.Message); }
    }
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    [JsonIgnore] public bool HasAmount => Columns.Amount.Length > 0 || (Columns.MoneyOut.Length > 0 && Columns.MoneyIn.Length > 0);

    // Rules can come from other people, so a badly written pattern must not block the app.
    internal static Regex Expression(string pattern) => Expressions.GetOrAdd(pattern, p => new(p, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex> Expressions = [];
}

/// <summary>The lines of a CSV file below its column names.</summary>
public sealed class BankTable
{
    public const string Numbered = "Column ";
    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<List<string>> Rows { get; }
    private readonly Dictionary<string, int> _at = new(StringComparer.OrdinalIgnoreCase);

    public BankTable(List<string>? header, IEnumerable<List<string>> rows)
    {
        Rows = rows.Where(r => !r.All(string.IsNullOrWhiteSpace)).ToList();
        Columns = header?.Select(x => x.Trim()).ToList() ?? Enumerable.Range(1, Rows.Count > 0 ? Rows.Max(r => r.Count) : 0).Select(i => Numbered + i).ToList();
        for (int i = 0; i < Columns.Count; i++) if (Columns[i].Length > 0) _at.TryAdd(Columns[i], i);
    }

    public bool Has(string column) => _at.ContainsKey(column);
    /// <summary>The position of the first of these columns that exists, or -1.</summary>
    public int Find(string[] names) => names.Select(n => _at.GetValueOrDefault(n, -1)).FirstOrDefault(i => i >= 0, -1);
    public static string Cell(List<string> row, int column) => column >= 0 && column < row.Count ? row[column].Trim() : "";
    public string Cell(List<string> row, string column) => Cell(row, _at.GetValueOrDefault(column, -1));
}

/// <summary>What one bank file contains.</summary>
public sealed class BankFile
{
    public BankRule Rule { get; init; } = new();
    public List<Booking> Bookings { get; } = [];
    public Dictionary<DateOnly, Statement> Statements { get; } = [];
    /// <summary>The own account's number, as far as the file says it.</summary>
    public string Number { get; set; } = "";
    /// <summary>The first lines that could not be read.</summary>
    public List<string> Unreadable { get; } = [];
    public int Skipped { get; set; }
    public int LeftOut { get; set; }
    /// <summary>Whether the column with balances fits the amounts. Null if there is none.</summary>
    public bool? AddsUp { get; set; }
}

/// <summary>Reads a file as a rule says.</summary>
public static partial class BankReader
{
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"[^\d,.()+-]")] private static partial Regex NotNumber(); // currency signs, spaces between thousands

    /// <summary>The table if the rule is for this file, otherwise null.</summary>
    public static BankTable? Recognize(BankRule rule, string text)
    {
        var rows = CsvImporter.Parse(text, rule.Separator[0]);
        BankTable table;
        if (rule.WithoutHeader > 0)
        {
            table = new(null, rows);
            if (table.Rows.Count == 0 || table.Rows.Any(r => r.Count != rule.WithoutHeader)) return null;
            if (ReadDate(rule, BankTable.Cell(table.Rows[0], table.Find(rule.Columns.Date))) == null) return null; // column names, for example
        }
        else
        {
            int at = rows.FindIndex(r => { var t = new BankTable(r, []); return rule.Recognize.All(t.Has) && t.Find(rule.Columns.Date) >= 0 && (t.Find(rule.Columns.Amount) >= 0 || (t.Find(rule.Columns.MoneyOut) >= 0 && t.Find(rule.Columns.MoneyIn) >= 0)); });
            if (at < 0) return null;
            table = new(rows[at], rows.Skip(at + 1));
        }
        return Matches(table, rule.Requires, table.Rows) == table.Rows.Count ? table : null;
    }

    private static int Matches(BankTable table, Dictionary<string, string> patterns, IReadOnlyList<List<string>> rows)
    {
        if (patterns.Count == 0) return rows.Count;
        var all = patterns.Select(p => (p.Key, Is: BankRule.Expression(p.Value))).ToList();
        return rows.Count(r => all.All(p => p.Is.IsMatch(table.Cell(r, p.Key))));
    }

    public static BankFile Read(BankRule rule, BankTable table)
    {
        try { return ReadLines(rule, table); }
        catch (RegexMatchTimeoutException) { throw new InvalidDataException($"A pattern in the rule \"{rule.Name}\" takes too long."); }
    }

    private static BankFile ReadLines(BankRule rule, BankTable table)
    {
        var c = rule.Columns;
        int date = table.Find(c.Date), bought = table.Find(c.Bought), amount = table.Find(c.Amount), moneyOut = table.Find(c.MoneyOut), moneyIn = table.Find(c.MoneyIn), direction = table.Find(c.Direction),
            payee = table.Find(c.Payee), payer = table.Find(c.Payer), purpose = table.Find(c.Purpose), details = table.Find(c.Details.Length > 0 ? c.Details : c.Purpose), balance = table.Find(c.Balance), account = table.Find(c.Account);
        var patterns = rule.Patterns.Select(BankRule.Expression).ToList();
        var only = rule.Only.Select(p => (p.Key, Is: BankRule.Expression(p.Value))).ToList();
        var result = new BankFile { Rule = rule };
        var balances = new List<(DateOnly Day, decimal Amount, decimal Balance)>();
        (Booking Booking, DateOnly Day)? opening = null;
        static string Tidy(string s) => Spaces().Replace(s, " ").Trim();

        foreach (var r in table.Rows)
        {
            if (only.Any(p => !p.Is.IsMatch(table.Cell(r, p.Key)))) { result.LeftOut++; continue; }
            decimal? read = amount >= 0 ? Number(rule, BankTable.Cell(r, amount)) : Both(Number(rule, BankTable.Cell(r, moneyOut)), Number(rule, BankTable.Cell(r, moneyIn)));
            if (ReadDate(rule, BankTable.Cell(r, date)) is not { } day || read is not { } value)
            {
                result.Skipped++;
                if (result.Unreadable.Count < 3) result.Unreadable.Add(string.Join("  |  ", r.Where(x => x.Trim().Length > 0)));
                continue;
            }
            if (direction >= 0) value = rule.OutWords.Contains(BankTable.Cell(r, direction), StringComparer.OrdinalIgnoreCase) ? -Math.Abs(value) : Math.Abs(value);
            if (rule.Reversed) value = -value;
            string raw = BankTable.Cell(r, details), who = Tidy(BankTable.Cell(r, payee)), why = Tidy(BankTable.Cell(r, purpose));
            if (who.Length == 0) who = Tidy(BankTable.Cell(r, payer));
            if (account >= 0 && BankTable.Cell(r, account) is { Length: > 0 } number) result.Number = number.Replace(" ", "");

            var purchase = bought >= 0 && ReadDate(rule, BankTable.Cell(r, bought)) is { } b && b <= day ? b : day;
            decimal cash = 0, included = 0;
            bool isOpening = false, named = false;
            foreach (var pattern in patterns)
            {
                if (pattern.Match(raw) is not { Success: true } m) continue;
                string Group(string name) => m.Groups[name] is { Success: true } g ? Tidy(g.Value) : "";
                decimal Signed(string name) => (Plain(rule.Decimal, Group(name)) ?? 0) * (Group("sign") == "-" ? -1 : 1);
                if (!named && Group("payee").Length > 0) (who, why, named) = (Group("payee"), Group("purpose"), true);
                if (DateOnly.TryParseExact(Group("bought"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var on) && on <= day) purchase = on;
                if (Group("cash").Length > 0) cash = Signed("cash");
                if (Group("included").Length > 0) included = Signed("included");
                if (Group("balance").Length > 0) result.Statements[day] = new(day, Signed("balance"));
                isOpening |= Group("opening").Length > 0;
            }
            if (balance >= 0 && Number(rule, BankTable.Cell(r, balance)) is { } left) balances.Add((day, value, left));
            if (value == 0) continue; // redeemed points, or a line that only states the balance
            if (who.Length == 0 && why.Length == 0) why = Tidy(raw);
            var booking = new Booking(day, purchase, value, who, why, cash, Tidy(raw.Length > 0 ? raw : why), Identity(rule, table, r, day, value)) { Included = included };
            result.Bookings.Add(booking);
            if (isOpening) opening = (booking, day);
        }

        // a balance carried over from before, whose purchases are not in the file
        if (opening is { } o && result.Bookings.Min(b => b.Date) == o.Day)
        {
            result.Bookings.Remove(o.Booking);
            result.Statements[o.Day.AddDays(-1)] = new(o.Day.AddDays(-1), o.Booking.Amount);
        }
        if (balances.Count > 1) AddBalances(result, balances);
        return result;
    }

    private static decimal? Both(decimal? moneyOut, decimal? moneyIn) => moneyOut == null && moneyIn == null ? null : Math.Abs(moneyIn ?? 0) - Math.Abs(moneyOut ?? 0);

    /// <summary>Uses the balance after each booking only if it fits the amounts. Keeps one for each month.</summary>
    private static void AddBalances(BankFile file, List<(DateOnly Day, decimal Amount, decimal Balance)> lines)
    {
        int Fits(List<(DateOnly Day, decimal Amount, decimal Balance)> l) => Enumerable.Range(1, l.Count - 1).Count(i => l[i - 1].Balance + l[i].Amount == l[i].Balance);
        var reverse = lines.AsEnumerable().Reverse().ToList();
        if (Fits(reverse) > Fits(lines)) lines = reverse; // newest first
        file.AddsUp = Fits(lines) * 10 >= (lines.Count - 1) * 9;
        if (file.AddsUp != true) return;
        foreach (var month in lines.GroupBy(l => (l.Day.Year, l.Day.Month)))
        {
            var last = month.Last();
            file.Statements[last.Day] = new(last.Day, last.Balance);
        }
    }

    private static string Identity(BankRule rule, BankTable table, List<string> row, DateOnly day, decimal value) => rule.Identity.Length == 0 ? string.Join("|", row)
        : Placeholder().Replace(rule.Identity, m => m.Groups[1].Value switch { "date" => day.ToString("O", CultureInfo.InvariantCulture), "amount" => value.ToString(CultureInfo.InvariantCulture), var name => table.Cell(row, name) });
    [GeneratedRegex(@"\{([^}]+)\}")] private static partial Regex Placeholder();

    private static DateOnly? ReadDate(BankRule rule, string text) => ReadDate(rule.Dates, text);

    /// <summary>Reads a day. A time behind it does not matter.</summary>
    public static DateOnly? ReadDate(string[] formats, string text)
    {
        if (DateOnly.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return day;
        var m = WithTime().Match(text);
        return m.Success && DateOnly.TryParseExact(m.Groups[1].Value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out day) ? day : null;
    }
    [GeneratedRegex(@"^(\S.*?\d)[,T ]\s*\d{1,2}:\d\d.*$")] private static partial Regex WithTime();

    private static decimal? Number(BankRule rule, string text) => Plain(rule.Decimal, text) is not { } n ? null : rule.Cents ? n == Math.Truncate(n) ? n / 100 : null : decimal.Round(n, 2) == n ? n : null;

    /// <summary>Strict about where the separators are, so "12,50" is not taken for 1250 if the point is the decimal sign.</summary>
    public static decimal? Plain(string point, string text)
    {
        string s = NotNumber().Replace(text.Replace('\u2212', '-').Replace('\u2013', '-'), "").TrimEnd('.', ','); // "Fr." or "Kč."
        bool minus = s.Contains('-') || (s.StartsWith('(') && s.EndsWith(')'));
        s = s.Trim('-', '+', '(', ')');
        if (!(point == "," ? Comma() : Point()).IsMatch(s)) return null;
        s = point == "," ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");
        return decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? minus ? -n : n : null;
    }
    [GeneratedRegex(@"^(\d+|\d{1,3}(\.\d{3})+)?(,\d+)?(?<=\d)$")] private static partial Regex Comma();
    [GeneratedRegex(@"^(\d+|\d{1,3}(,\d{2,3})*,\d{3})?(\.\d+)?(?<=\d)$")] private static partial Regex Point(); // also 1,00,000.00 as in India
}

/// <summary>The rules in the settings folder. The app saves one for each kind of file it was shown, and more can be copied there.</summary>
public static class BankRules
{
    private static readonly string Folder = MainWindow.SettingsFile("bank-rules");
    private static IReadOnlyList<BankRule>? _own;

    /// <summary>Those asking for the most columns first. A file that cannot be read is left out.</summary>
    public static IReadOnlyList<BankRule> Own => _own ??= ReadOwn().OrderByDescending(r => r.Recognize.Length).ToList();

    private static List<BankRule> ReadOwn()
    {
        var list = new List<BankRule>();
        try
        {
            if (!Directory.Exists(Folder)) return list;
            foreach (string path in Directory.GetFiles(Folder, "*.json").Order())
                try { list.Add(BankRule.Parse(File.ReadAllText(path))); } catch (InvalidDataException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>Replaces the user's earlier rule for the same columns.</summary>
    public static void Save(BankRule rule)
    {
        Directory.CreateDirectory(Folder);
        foreach (string path in Directory.GetFiles(Folder, "*.json"))
            try
            {
                var old = BankRule.Parse(File.ReadAllText(path));
                if (IsForSame(old, rule)) File.Delete(path);
            }
            catch (InvalidDataException) { } // not one of ours
        string name = string.Concat(rule.Name.Select(c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-'), file = Path.Combine(Folder, (name.Length > 0 ? name : "bank") + ".json");
        for (int i = 2; File.Exists(file); i++) file = Path.Combine(Folder, $"{name}-{i}.json");
        File.WriteAllText(file, rule.ToJson());
        _own = null;
    }
    public static bool IsForSame(BankRule a, BankRule b) => a.WithoutHeader == b.WithoutHeader && a.Separator == b.Separator && a.Recognize.ToHashSet().SetEquals(b.Recognize) && Same(a.Requires, b.Requires);
    private static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && a.All(x => b.GetValueOrDefault(x.Key) == x.Value);

    /// <summary>Null if no rule fits.</summary>
    public static (BankRule Rule, BankTable Table)? For(string text)
    {
        foreach (var rule in Own) if (BankReader.Recognize(rule, text) is { } table) return (rule, table);
        return null;
    }
}
