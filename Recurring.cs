using System.Globalization;
using System.Text.Json.Nodes;

namespace MoneyAppDesktop;

/// <summary>A recurring payment as in the file, which MoneyApp\FORMAT.md describes. Category and Subcategory are the names used in the file. Owed: it pays all that To owes, so Amount is 0 until Recurring.Priced works it out.</summary>
public sealed record Rule(DateOnly Start, int Every, string Unit, bool Last, string Shift, DateOnly Since, DateOnly? End, bool Ask, bool Paused,
    decimal Amount, string Category, string Subcategory, string From, string To, string Note, bool Owed = false)
{
    public const string Week = "week", Month = "month", Year = "year", Next = "next", Previous = "previous", Keep = "keep";
    private const string Day = "yyyy-MM-dd";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Throws FormatException if it is damaged.</summary>
    public static Rule Read(JsonObject o)
    {
        string Get(string name) => (string?)o[name] ?? throw new FormatException($"A recurring payment has no {name}.");
        bool Flag(string name) => (bool?)o[name] ?? throw new FormatException($"A recurring payment has no {name}.");
        DateOnly Date(string text) => DateOnly.ParseExact(text, Day, Inv);
        var rule = new Rule(Date(Get("start")), (int?)o["every"] ?? 0, Get("unit"), Flag("last"), Get("shift"), Date(Get("since")), Get("end") is { Length: > 0 } end ? Date(end) : null, Flag("ask"), Flag("paused"),
            ((long?)o["cents"] ?? 0) / 100m, Get("category"), Get("subcategory"), Get("from"), Get("to"), Get("note"), (bool?)o["owed"] ?? false);
        bool amount = rule.Owed ? rule is { Amount: 0, Ask: true, From.Length: > 0, To.Length: > 0 } : rule.Amount > 0;
        return amount && rule is { Every: >= 1 and <= 99, Unit: Week or Month or Year, Shift: Next or Previous or Keep } && rule.From.Length + rule.To.Length > 0 ? rule : throw new FormatException("A recurring payment is damaged.");
    }

    /// <summary>Other fields of the object are kept.</summary>
    public void Write(JsonObject o)
    {
        o.Remove("deleted");
        foreach (var (name, value) in new[] { ("start", Start.ToString(Day, Inv)), ("unit", Unit), ("shift", Shift), ("since", Since.ToString(Day, Inv)), ("end", End?.ToString(Day, Inv) ?? ""),
            ("category", Category), ("subcategory", Subcategory), ("from", From), ("to", To), ("note", Note) }) o[name] = value;
        (o["every"], o["last"], o["ask"], o["paused"], o["cents"]) = (Every, Last, Ask, Paused, (long)(Amount * 100));
        if (Owed) o["owed"] = true; else o.Remove("owed");
    }

    public bool SameSchedule(Rule other) => (Start, Every, Unit, Last) == (other.Start, other.Every, other.Unit, other.Last);
}

/// <summary>Adds a recurring payment (no Before), changes it, or deletes it (no After).</summary>
public sealed record RuleChange(string Key, Rule? Before, Rule? After);

/// <summary>One payment of a rule. Planned only depends on the schedule; Date is when it happens, after skipping closed days.</summary>
public sealed record Payment(string Id, string Key, Rule Rule, DateOnly Planned, DateOnly Date);

/// <summary>Works out the dates of recurring payments and what is due. MoneyApp\recur.js has the same rules, and recurring-cases.json there tests both.</summary>
public static class Recurring
{
    private const int Spare = 10; // more days than any payment is moved

    private static DateOnly Easter(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100, h = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30;
        int l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7, m = (a + 11 * h + 22 * l) / 451, n = h + l - 7 * m + 114;
        return new(year, n / 31, n % 31 + 1);
    }

    /// <summary>Weekends are closed everywhere. In euros, so are the days on which banks do not settle payments between each other.</summary>
    private static bool Open(DateOnly d, string currency)
    {
        if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;
        if (currency != "EUR") return true;
        return (d.Month, d.Day) is not ((1, 1) or (5, 1) or (12, 25) or (12, 26)) && d.DayNumber - Easter(d.Year).DayNumber is not (-2 or 1);
    }

    private static DateOnly Moved(DateOnly d, Rule rule, string currency)
    {
        int step = rule.Last || rule.Shift == Rule.Previous ? -1 : rule.Shift == Rule.Next ? 1 : 0;
        while (step != 0 && !Open(d, currency)) d = d.AddDays(step);
        return d;
    }

    private static int Months(DateOnly d) => d.Year * 12 + d.Month - 1;

    /// <summary>The planned date number k. The 31st is the last day in shorter months. Null after the last year there is.</summary>
    private static DateOnly? Planned(Rule rule, int k)
    {
        if (rule.Unit == Rule.Week) return rule.Start.DayNumber + 7L * rule.Every * k is var n && n < DateOnly.MaxValue.DayNumber - 400 ? DateOnly.FromDayNumber((int)n) : null;
        long month = Months(rule.Start) + (long)k * rule.Every * (rule.Unit == Rule.Year ? 12 : 1);
        if (month / 12 > 9990) return null;
        int days = DateTime.DaysInMonth((int)(month / 12), (int)(month % 12) + 1);
        return new((int)(month / 12), (int)(month % 12) + 1, rule.Last ? days : Math.Min(rule.Start.Day, days));
    }

    private static IEnumerable<(DateOnly Planned, DateOnly Date)> Payments(Rule rule, string currency, DateOnly from)
    {
        double distance = rule.Unit == Rule.Week ? (from.DayNumber - rule.Start.DayNumber) / 7.0 : (Months(from) - Months(rule.Start)) / (rule.Unit == Rule.Year ? 12.0 : 1);
        for (int k = Math.Max(0, (int)Math.Floor(distance / rule.Every) - 1); Planned(rule, k) is { } p && !(p > rule.End); k++)
            if (p >= rule.Since && p >= from) yield return (p, Moved(p, rule, currency));
    }

    /// <summary>The same on every device, so that a payment two devices add is one entry after merging.</summary>
    public static string IdOf(string key, DateOnly planned) => $"r|{key}|{planned.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
    public static bool IsFromRule(string uid) => uid.StartsWith("r|", StringComparison.Ordinal);

    /// <summary>Payments up to that day that are neither in the entries nor deleted (or skipped, which is the same).</summary>
    public static List<Payment> Due(IReadOnlyDictionary<string, Rule> rules, IReadOnlySet<string> known, DateOnly today, string currency) =>
        rules.Where(r => !r.Value.Paused).SelectMany(r => Payments(r.Value, currency, r.Value.Since).TakeWhile(p => p.Planned <= today.AddDays(Spare))
                .Where(p => p.Date <= today).Select(p => new Payment(IdOf(r.Key, p.Planned), r.Key, r.Value, p.Planned, p.Date)))
            .Where(p => !known.Contains(p.Id)).OrderBy(p => p.Date).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();

    public static List<Payment> Due(Ledger ledger, DateOnly today) => ledger.Rules.Count == 0 ? [] : Due(ledger.Rules, ledger.Known, today, ledger.Main);

    /// <summary>What leaves an account comes first on a day, then transfers, last of them those that pay what is owed, then income.</summary>
    public static int Rank(string from, string to, bool owed) => to.Length == 0 ? 0 : from.Length == 0 ? 3 : owed ? 2 : 1;

    private sealed record Known(DateOnly Date, string From, string To, decimal Out, decimal In);
    private static List<Known> KnownOf(Ledger ledger) => ledger.All.Select(t => new Known(t.Kind == Kind.Opening ? DateOnly.MinValue : t.Date, t.From, t.To, t.FromAmount ?? t.Amount, t.ToAmount ?? t.Amount)).ToList();

    /// <summary>What an account owes at the end of a day, such as a credit card. What was transferred to it since, up to today, is already paid.</summary>
    private static decimal Owed(string account, DateOnly date, List<Known> known, DateOnly today) => Math.Max(0,
        known.Where(k => k.From == account && k.Date <= date).Sum(k => k.Out) - known.Where(k => k.To == account && (k.Date <= date || k.From.Length > 0 && k.Date <= today)).Sum(k => k.In));

    public static decimal Owed(Ledger ledger, string account, DateOnly today) => Owed(account, today, KnownOf(ledger), today);

    /// <summary>Due payments with their amounts: those that pay what is owed get it from the entries and the payments before them, and are left out if it is nothing.</summary>
    public static List<Payment> Priced(List<Payment> payments, Ledger ledger, DateOnly today)
    {
        if (!payments.Any(p => p.Rule.Owed)) return payments;
        var (known, result) = (KnownOf(ledger), new List<Payment>());
        foreach (var p in payments.OrderBy(p => p.Date).ThenBy(p => Rank(p.Rule.From, p.Rule.To, p.Rule.Owed)))
        {
            decimal amount = p.Rule.Owed ? Owed(p.Rule.To, p.Date, known, today) : p.Rule.Amount;
            if (amount == 0) continue;
            known.Add(new(p.Date, p.Rule.From, p.Rule.To, amount, amount));
            result.Add(p with { Rule = p.Rule with { Amount = amount } });
        }
        return result;
    }

    /// <summary>What waits for an answer, with the amounts to offer.</summary>
    public static List<Payment> ToConfirm(Ledger ledger, DateOnly today) => Priced(Due(ledger, today), ledger, today).Where(p => p.Rule.Ask).ToList();

    /// <summary>The next dates after a day.</summary>
    public static List<DateOnly> Next(Rule rule, DateOnly after, string currency, int count = 1) =>
        Payments(rule, currency, after.AddDays(-Spare) is var from && from > rule.Since ? from : rule.Since).Select(p => p.Date).Where(d => d > after).Take(count).ToList();

    /// <summary>Adds the payment as an entry. Its time of change is fixed, so that a correction or deletion on any device is always later.</summary>
    public static Edit Add(Payment p) => new(null, new(p.Date, p.Rule.Amount, p.Rule.Category, p.Rule.Subcategory, p.Rule.From, p.Rule.To, p.Rule.Note) { Uid = p.Id })
        { Stamp = p.Planned.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00.000Z" };

    /// <summary>A changed rule. With another schedule, after a pause or after its end, it counts from today on, so that no past payments appear.</summary>
    public static Rule Revise(Rule old, Rule rule, DateOnly today) => rule with { Since = old.SameSchedule(rule) && !(old.Paused && !rule.Paused) && !(old.End < today && rule.End != old.End) ? old.Since : today };

    /// <summary>Whether payments waiting for an answer have to be settled first, because the change would drop them or add them unasked.</summary>
    public static bool NeedsAnswers(Rule old, Rule rule) => rule.Since != old.Since || old.Ask && !rule.Ask;

    /// <summary>A new rule, and whether what was typed is itself an entry. The payments start after that entry.</summary>
    public static (Rule Rule, bool Entry) Plan(Rule typed, bool existing, DateOnly today)
    {
        bool entry = existing || !typed.Last && !typed.Owed && typed.Start <= today;
        var after = typed.Last ? new DateOnly(typed.Start.Year, typed.Start.Month, 1).AddMonths(1) : typed.Start.AddDays(1);
        return (typed with { Since = !entry ? typed.Start : existing && after < today ? today : after }, entry); // an old entry does not bring back all the months since
    }

    /// <summary>Such as "Every 3 months, until 31/12/2027".</summary>
    public static string Describe(Rule r)
    {
        var (one, many) = r.Unit switch { Rule.Week => ("Every week", "Every {0} weeks"), Rule.Month => ("Every month", "Every {0} months"), _ => ("Every year", "Every {0} years") };
        return string.Join(", ", new[] { r.Every == 1 ? L.T(one) : L.F(many, r.Every), r.Last ? L.T("on the last working day") : "", r.Owed ? L.T("all that is owed") : "", r.End is { } end ? L.F("until {0}", end.ToString("d")) : "" }.Where(x => x.Length > 0));
    }
}
