using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MoneyAppDesktop;

/// <summary>One line of a bank export. Bought is the purchase day of a card payment, if the bank states it.</summary>
public sealed record Booking(DateOnly Date, DateOnly Bought, decimal Amount, string Payee, string Purpose, decimal Cash, string Details, string Raw)
{
    /// <summary>Cashback (positive) or a fee (negative) that the amount already contains, but the receipt does not.</summary>
    public decimal Included { get; init; }
    /// <summary>The other side's account number, or its name if the bank gives none. Tells apart several own accounts.</summary>
    public string Counterparty => BankImporter.AccountNumber().Match(Details) is { Success: true } m ? m.Value : Payee;
    public string Text => string.Join("  ·  ", new[] { Payee, Purpose }.Where(x => x.Length > 0));
}

/// <summary>An official balance printed in the export, valid at the end of that day.</summary>
public sealed record Statement(DateOnly Date, decimal Balance);

public sealed record BankData(IReadOnlyList<Booking> Bookings, IReadOnlyList<Statement> Statements, int Skipped)
{
    public DateOnly First => Bookings.Min(b => b.Date);
    public DateOnly Last => Until ?? Bookings.Max(b => b.Date);
    public DateOnly? Until { get; init; }
    /// <summary>Withdrawals can be missing from the file, so entries for them are not reported.</summary>
    public bool Partial { get; init; }
    /// <summary>The number of the account the file belongs to, if it says so.</summary>
    public string Iban { get; init; } = "";
    public bool IsCard { get; init; }
    /// <summary>The app's account, if the user chose it. Otherwise the entries show which one it is.</summary>
    public string Account { get; init; } = "";
    public decimal ForeignFee { get; init; }
    public decimal Cashback { get; init; }
    public IReadOnlyList<string> Files { get; init; } = [];
}

public static partial class BankImporter
{
    static BankImporter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [GeneratedRegex(@"End-to-End-Ref\.:\s*(\S+)")] internal static partial Regex Reference();
    [GeneratedRegex(@"DE\d{20}|GB\d\d[A-Z]{4}\d{14}|\b[A-Z]{4}DE[A-Z0-9]{2}XXX")] internal static partial Regex AccountNumber();

    /// <summary>One result for each account the files belong to. Chosen gives the app's account for a file and its account number, if the user said so.</summary>
    public static List<BankData> LoadAccounts(IEnumerable<string> paths, Func<string, string, string?>? chosen = null) =>
        paths.Select(p => (Path: p, File: Read(p))).Select(x => (x.Path, x.File, Account: chosen?.Invoke(x.Path, x.File.Number) ?? ""))
            .GroupBy(x => x.Account.Length > 0 ? "account " + x.Account : x.File.Number.Length > 0 ? x.File.Number : "rule " + x.File.Rule.Name)
            .Select(g => Merge(g.Select(x => (x.Path, x.File)).ToList()) with { Account = g.First().Account }).ToList();

    /// <summary>Files of the same account.</summary>
    public static BankData Load(IEnumerable<string> paths) => Merge(paths.Select(p => (p, Read(p))).ToList());

    public static BankData From(string path, BankFile file) => Merge([(path, file)]);

    private static BankData Merge(List<(string Path, BankFile File)> files)
    {
        // Exports may overlap. Equal lines within one file are separate bookings; across files they are the same ones.
        var lines = new Dictionary<string, (Booking Booking, int Count)>();
        var statements = new Dictionary<DateOnly, Statement>();
        string iban = "";
        int skipped = 0;
        foreach (var (_, file) in files)
        {
            foreach (var group in file.Bookings.GroupBy(b => b.Raw))
                lines[group.Key] = (group.First(), Math.Max(group.Count(), lines.GetValueOrDefault(group.Key).Count));
            foreach (var (day, statement) in file.Statements) statements[day] = statement;
            if (file.Number.Length > 0 && !file.Rule.Card) iban = file.Number; // a card's own number is not the one in transfers
            skipped += file.Skipped;
        }
        var bookings = lines.Values.SelectMany(x => Enumerable.Repeat(x.Booking, x.Count)).OrderBy(b => b.Date).ToList();
        if (bookings.Count == 0) throw new InvalidDataException("The file contains no bookings.");
        return new(bookings, statements.Values.OrderBy(s => s.Date).ToList(), skipped)
        {
            Iban = iban, IsCard = files.Any(f => f.File.Rule.Card), ForeignFee = files.Max(f => f.File.Rule.ForeignFee) / 100, Cashback = files.Max(f => f.File.Rule.Cashback) / 100, Files = files.Select(f => f.Path).ToList(),
        };
    }

    public static bool IsExport(string path)
    {
        try { return Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase) && Load([path]).Bookings.Count > 0; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    public static string Text(string path)
    {
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var memory = new MemoryStream()) { stream.CopyTo(memory); bytes = memory.ToArray(); }
        if (bytes is [0x50, 0x4B, 3, 4, ..] or [0xD0, 0xCF, 0x11, 0xE0, ..]) throw new InvalidDataException($"{Path.GetFileName(path)} is an Excel file. Open it in Excel and save it as CSV, then open that file here.");
        if (bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..]) return (bytes[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(bytes).TrimStart('\uFEFF');
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1252).GetString(bytes); } // older exports, and Excel in western Europe
    }

    private static BankFile Read(string path) => BankRules.For(Text(path)) is var (rule, table) ? BankReader.Read(rule, table)
        : throw new InvalidDataException($"{Path.GetFileName(path)} is not from a bank the app knows yet.");
}

public enum Issue { Missing, NotAtBank, Amount, Fee, Account, Date, Twice, Category, Pending, Combined, Returned }

/// <summary>One line of the result. Bookings or Entries is empty if that side is missing.</summary>
public sealed record Finding(Issue Issue, IReadOnlyList<Booking> Bookings, IReadOnlyList<Transaction> Entries, string Hint, string Account, decimal? Part = null)
{
    /// <summary>The account on the other side, if another bank or broker file proves it.</summary>
    public string? Other { get; init; }
    public bool IsPlan { get; init; }
    public bool NeedsAttention => Issue is not (Issue.Pending or Issue.Combined or Issue.Returned);
    public DateTime When => (Bookings.Count > 0 ? Bookings[0].Bought : Entries[0].Date).ToDateTime(TimeOnly.MinValue);
    public decimal? BankAmount => Part ?? (Bookings.Count > 0 ? Bookings.Sum(b => b.Amount) : null);
    public decimal? AppAmount => Entries.Count > 0 && Part == null ? Entries.Sum(e => BankCheck.AmountIn(e, Account)) : null;
    public string BankText => string.Join("  +  ", Bookings.Select(b => b.Text).Distinct());
    public string AppText => string.Join("  +  ", Entries.Select(BankCheck.Describe).Distinct());
    public string Title => Issue switch
    {
        Issue.Missing => L.T("Missing in app"), Issue.NotAtBank => L.T("Not at the bank"), Issue.Amount => L.T("Amount differs?"), Issue.Account => L.T("Wrong account?"), Issue.Fee => BankAmount > AppAmount ? L.T("Cashback") : L.T("Foreign fee"),
        Issue.Date => L.T("Date differs"), Issue.Twice => L.T("Entered twice?"), Issue.Category => L.T("Unusual category?"), Issue.Pending => L.T("Not booked yet"), Issue.Returned => L.T("Returned payment"), _ => L.T("Combined"),
    };
    /// <summary>Identifies the finding between runs without storing its contents.</summary>
    public string Key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
        Bookings.Select(b => b.Raw).Append(Issue.ToString()).Append(Part?.ToString(CultureInfo.InvariantCulture) ?? "")
            .Concat(Entries.Select(e => $"{e.Date:O}|{e.Amount}|{(e.Key.Length > 0 ? e.Key : $"{e.Category}|{e.Subcategory}")}|{e.Account}"))))));
}

public sealed record Checkpoint(DateOnly Date, decimal Bank, decimal App, bool Official)
{
    public DateTime When => Date.ToDateTime(TimeOnly.MinValue);
    public decimal Difference => App - Bank;
    public string Source => Official ? L.T("Bank statement") : L.T("Calculated");
}

public sealed record BankResult(string Account, int Matched, IReadOnlyList<Finding> Findings, IReadOnlyList<Checkpoint> Checkpoints, bool BankComplete,
    IReadOnlyDictionary<(string, bool), Transaction> Habits)
{
    /// <summary>An earlier entry for the same counterparty and direction, if most of them were entered alike.</summary>
    public Transaction? Example(Booking b) => Habits.GetValueOrDefault((b.Counterparty, b.Amount < 0));
    /// <summary>The balance just before the files begin. Its difference has older causes that the files cannot show.</summary>
    public Checkpoint? Start => Checkpoints.Count > 0 ? Checkpoints[^1] : null;
}

/// <summary>A transfer seen in the file of another own account. Amount is the change there.</summary>
public sealed record Proof(string Account, DateOnly Date, decimal Amount, bool IsPlan, bool InFile = true)
{
    public string Reason => InFile ? ", as its file shows" : ", judging by the name or account number";
}

/// <summary>Compares one account of the app with the bank's bookings.</summary>
public static class BankCheck
{
    private const int Near = 3, Far = 10; // days

    public static decimal AmountIn(Transaction t, string account) => (t.To == account ? t.Amount : 0) - (t.From == account ? t.Amount : 0);
    public static string Describe(Transaction t) => string.Join(" / ", new[] { t.Category, t.Subcategory }.Where(x => x.Length > 0))
        + (t.Kind == Kind.Transfer ? $" ({t.Account})" : "") + (t.Note.Length > 0 ? $", {t.Note}" : "");
    private static string CategoryOf(Transaction t) => t.Kind == Kind.Transfer ? t.Account : $"{t.Category} / {t.Subcategory}";
    private static int Gap(Booking b, Transaction t) => Math.Min(Math.Abs(b.Date.DayNumber - t.Date.DayNumber), Math.Abs(b.Bought.DayNumber - t.Date.DayNumber));

    /// <summary>The account whose entries fit the bookings best.</summary>
    public static string BestAccount(Ledger ledger, BankData bank) => ledger.Balances(ledger.Last).Keys is var accounts && accounts.Contains(bank.Account) ? bank.Account : accounts.MaxBy(a => Fitting(ledger, bank, a))!;

    /// <summary>How many of the bookings were entered for this account.</summary>
    public static int Fitting(Ledger ledger, BankData bank, string account) => Pair(bank, Entries(ledger, bank, account), account, null).Count;

    private static List<Transaction> Entries(Ledger ledger, BankData bank, string account) => ledger.Entries
        .Where(t => t.Touches(account) && t.From != t.To && t.Amount != 0 && t.Date >= bank.First.AddDays(-Far) && t.Date <= bank.Last.AddDays(Far)).ToList();

    /// <summary>Entered as on the receipt, so without the card's fee for other currencies or its cashback.</summary>
    private static bool IsReceipt(BankData bank, Booking b, Transaction t, string account)
    {
        decimal entered = AmountIn(t, account);
        if (entered == 0 || t.Kind == Kind.Transfer || Math.Sign(entered) != Math.Sign(b.Amount) || entered == b.Amount) return false;
        if (b.Included != 0) return entered + b.Included == b.Amount;
        decimal Part(decimal rate) => Math.Round(entered * rate, 2, MidpointRounding.AwayFromZero);
        return entered < 0 && (bank.Cashback > 0 && entered - Part(bank.Cashback) == b.Amount
            || bank.ForeignFee > 0 && Math.Round(entered * (1 + bank.ForeignFee), 2, MidpointRounding.AwayFromZero) == b.Amount && Gap(b, t) <= Near);
    }

    /// <summary>Pairs equal amounts, closest dates first. Knowing the usual category decides between equal candidates.</summary>
    private static Dictionary<int, int> Pair(BankData bank, List<Transaction> entries, string account, Dictionary<string, Usual>? usual, Proof?[]? proofs = null)
    {
        var bookings = bank.Bookings;
        var (splitBookings, splitEntries) = Splits(bookings, entries, account);
        foreach (var (first, back) in Returned(bookings, entries, account)) splitBookings.UnionWith([first, back]);
        var byAmount = Enumerable.Range(0, entries.Count).Where(i => !splitEntries.Contains(i)).ToLookup(i => AmountIn(entries[i], account));
        bool differs = bank.ForeignFee > 0 || bank.Cashback > 0 || bookings.Any(b => b.Included != 0);
        var receipts = differs ? Enumerable.Range(0, entries.Count).Where(i => !splitEntries.Contains(i)).ToList() : [];
        var candidates = from b in Enumerable.Range(0, bookings.Count)
                         where !splitBookings.Contains(b)
                         from e in byAmount[bookings[b].Amount].Concat(receipts.Where(i => IsReceipt(bank, bookings[b], entries[i], account)))
                         let gap = Gap(bookings[b], entries[e])
                         where gap <= Far
                         let fits = usual == null || (usual.TryGetValue(HabitOf(bookings[b]), out var u) && u.Category == CategoryOf(entries[e]))
                         let proven = proofs?[b] is { } p && Other(entries[e], account) == p.Account
                         orderby gap + (fits ? 0 : 1.5) - (proven ? 3 : 0), b, e
                         select (b, e);
        var result = new Dictionary<int, int>();
        var used = new HashSet<int>();
        foreach (var (b, e) in candidates)
            if (!result.ContainsKey(b) && used.Add(e)) result[b] = e;
        return result;
    }

    /// <summary>
    /// Payments that came back: the same reference and the opposite amount shortly after. Nobody has to enter these, so they are
    /// set aside, unless the app does contain the money coming back. A second attempt has a new reference and is compared as usual.
    /// </summary>
    private static List<(int First, int Back)> Returned(IReadOnlyList<Booking> bookings, List<Transaction> entries, string account)
    {
        var result = new List<(int, int)>();
        var byReference = Enumerable.Range(0, bookings.Count).Select(i => (i, Reference: BankImporter.Reference().Match(bookings[i].Details).Groups[1].Value))
            .Where(x => x.Reference.Length > 0 && x.Reference != "NOTPROVIDED").GroupBy(x => x.Reference, x => x.i);
        foreach (var g in byReference)
            if (g.ToList() is [var x, var y] && bookings[x].Amount == -bookings[y].Amount && Math.Abs(bookings[x].Date.DayNumber - bookings[y].Date.DayNumber) <= 60) // direct debits can be returned for eight weeks
            {
                // the return explains itself; on the same day the order in the file says nothing
                int back = bookings[x].Details.Contains("Rückgabegrund") ? x : bookings[y].Details.Contains("Rückgabegrund") || bookings[y].Date > bookings[x].Date ? y : x;
                if (!entries.Any(t => AmountIn(t, account) == bookings[back].Amount && Gap(bookings[back], t) <= Near)) result.Add((back == x ? y : x, back));
            }
        return result;
    }

    /// <summary>
    /// Card payments with cash whose purchase and cash were both entered. They are set aside before pairing, or another booking
    /// of the same round amount some days away could take the cash entry. The combined bookings are reported later.
    /// </summary>
    private static (HashSet<int> Bookings, HashSet<int> Entries) Splits(IReadOnlyList<Booking> bookings, List<Transaction> entries, string account)
    {
        var (b, e) = (new HashSet<int>(), new HashSet<int>());
        for (int i = 0; i < bookings.Count; i++)
        {
            if (bookings[i] is not { Cash: > 0 } booking) continue;
            int Closest(decimal amount) => Enumerable.Range(0, entries.Count).Where(x => !e.Contains(x) && AmountIn(entries[x], account) == amount && Gap(booking, entries[x]) <= Near)
                .OrderBy(x => Gap(booking, entries[x])).DefaultIfEmpty(-1).First();
            int cash = Closest(-booking.Cash), rest = Closest(booking.Amount + booking.Cash);
            if (cash < 0 || rest < 0 || cash == rest) continue;
            b.Add(i);
            e.UnionWith([cash, rest]);
        }
        return (b, e);
    }

    private sealed record Usual(string Category, int Count, int Total);

    private static string HabitOf(Booking b) => b.Counterparty + (b.Amount < 0 ? " out" : " in");

    /// <summary>The category each counterparty is normally entered with.</summary>
    private static Dictionary<string, Usual> Learn(IReadOnlyList<Booking> bookings, List<Transaction> entries, Dictionary<int, int> pairs) =>
        pairs.Where(p => bookings[p.Key].Counterparty.Length > 0).GroupBy(p => HabitOf(bookings[p.Key])).ToDictionary(g => g.Key, g =>
        {
            var top = g.GroupBy(p => CategoryOf(entries[p.Value])).MaxBy(c => c.Count())!;
            return new Usual(top.Key, top.Count(), g.Count());
        });

    private static string Other(Transaction t, string account) => t.Kind != Kind.Transfer ? "" : t.From == account ? t.To : t.From;

    /// <summary>Finds the other side of each booking: the same amount within a few days in another file.</summary>
    private static Proof?[] Prove(IReadOnlyList<Booking> bookings, IReadOnlyList<Proof> known, IReadOnlyDictionary<string, string> ibans, string account)
    {
        const int days = 4;
        var result = new Proof?[bookings.Count];
        var all = known.Where(p => p.Account != account).ToList();
        bool Fits(Booking b, Proof p) => p.Amount == -b.Amount && Math.Abs(p.Date.DayNumber - b.Date.DayNumber) <= days;
        string Number(Booking b) => BankImporter.AccountNumber().Match(b.Details).Value;

        // a bank or broker named in the booking decides; another account may have had the same amount that day
        var names = all.Select(p => p.Account).Distinct().ToList();
        string? Named(Booking b) => names.FirstOrDefault(n => b.Payee.Contains(n, StringComparison.OrdinalIgnoreCase));

        // which account a number belongs to: the one most of its bookings can be found in
        var owner = new Dictionary<string, string>(ibans);
        foreach (var g in bookings.Where(b => Number(b).Length > 0 && !owner.ContainsKey(Number(b))).GroupBy(Number))
        {
            var votes = g.Select(b => all.Where(p => Fits(b, p)).Select(p => p.Account).Distinct().ToList()).Where(v => v.Count == 1)
                .GroupBy(v => v[0]).OrderByDescending(v => v.Count()).ToList();
            if (votes.Count > 0 && votes[0].Count() * 2 > g.Count() && votes[0].Count() > votes.Skip(1).Sum(v => v.Count())) owner[g.Key] = votes[0].Key;
        }
        var pairs = from b in Enumerable.Range(0, bookings.Count)
                    from p in Enumerable.Range(0, all.Count)
                    let name = Named(bookings[b])
                    where Fits(bookings[b], all[p]) && (name == null || name == all[p].Account) && (name != null || Number(bookings[b]).Length == 0 || owner.GetValueOrDefault(Number(bookings[b])) == all[p].Account)
                    orderby Math.Abs(all[p].Date.DayNumber - bookings[b].Date.DayNumber), b, p
                    select (b, p);
        var used = new HashSet<int>();
        foreach (var (b, p) in pairs) if (result[b] == null && used.Add(p)) result[b] = all[p];
        for (int b = 0; b < bookings.Count; b++) // not in a file, but the number is known
            if (result[b] == null && (owner.GetValueOrDefault(Number(bookings[b])) ?? (bookings[b].Amount > 0 ? Named(bookings[b]) : null)) is { } o && o != account)
                result[b] = new(o, bookings[b].Date, -bookings[b].Amount, false, InFile: false);
        return result;
    }

    public static BankResult Run(Ledger ledger, BankData bank, string account, IReadOnlyList<Proof>? known = null, IReadOnlyDictionary<string, string>? ibans = null)
    {
        var bookings = bank.Bookings;
        var proofs = Prove(bookings, known ?? [], ibans ?? new Dictionary<string, string>(), account);
        if (bank.IsCard) for (int b = 0; b < proofs.Length; b++) if (bookings[b].Amount < 0) proofs[b] = null; // purchases, not transfers
        var entries = Entries(ledger, bank, account);
        decimal Amount(int e) => AmountIn(entries[e], account);

        var usual = Learn(bookings, entries, Pair(bank, entries, account, null));
        var pairs = Pair(bank, entries, account, usual, proofs);
        usual = Learn(bookings, entries, pairs);
        string? UsualFor(Booking b) => usual.TryGetValue(HabitOf(b), out var u) && u.Count * 2 > u.Total ? u.Category : null;

        var findings = new List<Finding>();
        var bookedOn = new Dictionary<int, DateOnly>(); // when the bank counted an entry
        var openB = Enumerable.Range(0, bookings.Count).Where(b => !pairs.ContainsKey(b)).ToHashSet();
        var openE = Enumerable.Range(0, entries.Count).Except(pairs.Values).ToHashSet();
        void Add(Issue issue, IEnumerable<int> b, IEnumerable<int> e, string hint, decimal? part = null) =>
            findings.Add(new(issue, b.Select(i => bookings[i]).ToList(), e.Select(i => entries[i]).ToList(), hint, account, part));
        void Close(int[] b, int[] e)
        {
            openB.ExceptWith(b); openE.ExceptWith(e);
            foreach (int i in e) bookedOn[i] = b.Max(x => bookings[x].Date);
        }

        string Direction(int b) => bookings[b].Amount < 0 ? "Went to" : "Came from";
        int matched = pairs.Count(p => Amount(p.Value) == bookings[p.Key].Amount);
        foreach (var (b, e) in pairs)
        {
            bookedOn[e] = bookings[b].Date;
            int gap = Gap(bookings[b], entries[e]);
            if (Amount(e) != bookings[b].Amount)
            {
                decimal more = Amount(e) - bookings[b].Amount;
                Add(Issue.Fee, [b], [e], more < 0 ? $"{-more:N2} less: cashback, already deducted" : $"{more:N2} more: the card's fee for other currencies");
            }
            else if (proofs[b] is { IsPlan: false } p && entries[e].Kind != Kind.Investment && Other(entries[e], account) != p.Account)
                findings.Add(new(Issue.Account, [bookings[b]], [entries[e]], $"{Direction(b)} {p.Account}{p.Reason}", account) { Other = p.Account });
            else if (gap > Near) Add(Issue.Date, [b], [e], $"Entered for {entries[e].Date:d}, {gap} days away");
            else if (usual.TryGetValue(HabitOf(bookings[b]), out var u) && u.Count >= 5 && u.Count * 10 >= u.Total * 9 && u.Category != CategoryOf(entries[e]))
                Add(Issue.Category, [b], [e], $"Usually {u.Category} ({u.Count} of {u.Total} times)");
        }

        foreach (var (first, back) in Returned(bookings, entries, account))
        {
            Add(Issue.Returned, [first, back], [], "The bank sent this payment back; nothing to enter");
            Close([first, back], []);
            matched += 2;
        }
        // one booking entered in parts, such as groceries and cash from one card payment
        foreach (int b in openB.Order().ToList())
        {
            var near = openE.Where(e => Math.Sign(Amount(e)) == Math.Sign(bookings[b].Amount) && Math.Abs(Amount(e)) < Math.Abs(bookings[b].Amount) && Gap(bookings[b], entries[e]) <= Near);
            if (Subset(near.OrderBy(e => Gap(bookings[b], entries[e])), Amount, bookings[b].Amount) is not { } parts) continue;
            Add(Issue.Combined, [b], parts, $"One booking, {parts.Length} entries");
            Close([b], parts);
            matched++;
        }
        // several bookings entered as one sum
        foreach (int e in openE.Order().ToList())
        {
            var near = openB.Where(b => Math.Sign(Amount(e)) == Math.Sign(bookings[b].Amount) && Math.Abs(bookings[b].Amount) < Math.Abs(Amount(e)) && Gap(bookings[b], entries[e]) <= Near);
            if (Subset(near.OrderBy(b => Gap(bookings[b], entries[e])), b => bookings[b].Amount, Amount(e)) is not { } parts) continue;
            var different = parts.Where(b => proofs[b] is { IsPlan: false } p && entries[e].Kind == Kind.Transfer && Other(entries[e], account) != p.Account).ToList();
            if (different.Count == 0) Add(Issue.Combined, parts, [e], $"{parts.Length} bookings, one entry");
            else Add(Issue.Account, parts, [e], string.Join("; ", different.Select(b => $"{Math.Abs(bookings[b].Amount):N2} {Direction(b).ToLowerInvariant()} {proofs[b]!.Account}")) + ". Split this entry.");
            Close(parts, [e]);
            matched += parts.Length;
        }
        // money in and out on the same day entered as the difference
        foreach (int e in openE.Order().ToList())
        {
            var near = openB.Where(b => Gap(bookings[b], entries[e]) == 0).Order().ToList();
            var hit = (from x in near from y in near where x < y && bookings[x].Amount + bookings[y].Amount == Amount(e) select new[] { x, y }).FirstOrDefault();
            if (hit == null) continue;
            Add(Issue.Combined, hit, [e], "Entered as the difference of two bookings");
            Close(hit, [e]);
            matched += 2;
        }
        // a card payment with cash: one of the two parts was entered, the other is missing
        foreach (int b in openB.Where(b => bookings[b].Cash > 0).ToList())
        {
            decimal cash = -bookings[b].Cash, rest = bookings[b].Amount - cash;
            int e = openE.Where(i => (Amount(i) == cash || Amount(i) == rest) && Gap(bookings[b], entries[i]) <= Near).DefaultIfEmpty(-1).First();
            if (e < 0) continue;
            Add(Issue.Missing, [b], [e], Amount(e) == rest ? $"Cash withdrawn at the checkout; only the purchase of {-rest:N2} was entered" : $"The purchase; only the cash of {-cash:N2} was entered", Amount(e) == rest ? cash : rest);
            Close([b], [e]);
        }

        var elsewhere = ledger.Entries.Where(t => !t.Touches(account) && t.Kind != Kind.Transfer).ToList();
        var taken = new HashSet<Transaction>(ReferenceEqualityComparer.Instance);
        foreach (int b in openB.Order().ToList())
        {
            var booking = bookings[b];
            // same amount in another account, if the category fits or the amount is too odd to be a coincidence
            var other = elsewhere.Where(t => t.Signed == booking.Amount && Gap(booking, t) <= Near && !taken.Contains(t)
                && (UsualFor(booking) == CategoryOf(t) || (UsualFor(booking) == null && booking.Amount % 1 != 0))).MinBy(t => Gap(booking, t));
            if (other != null)
            {
                taken.Add(other);
                findings.Add(new(Issue.Account, [booking], [other], $"Entered under {other.Account}, but paid from {account}", other.Account));
                openB.Remove(b);
                continue;
            }
            int e = openE.Where(i => Math.Sign(Amount(i)) == Math.Sign(booking.Amount) && Gap(booking, entries[i]) <= Near
                && Similar(Amount(i), booking.Amount, UsualFor(booking) == CategoryOf(entries[i]))).OrderBy(i => Gap(booking, entries[i])).DefaultIfEmpty(-1).First();
            if (e < 0) continue;
            Add(Issue.Amount, [b], [e], $"Entry is {Math.Abs(Amount(e)) - Math.Abs(booking.Amount):+#,##0.00;-#,##0.00} compared with the bank");
            Close([b], [e]);
        }

        foreach (int b in openB)
            findings.Add(new(Issue.Missing, [bookings[b]], [], proofs[b] is { IsPlan: false } p ? $"{Direction(b)} {p.Account}{p.Reason}" : UsualFor(bookings[b]) is { } category ? $"Usually {category}" : "", account)
                { Other = proofs[b] is { IsPlan: false } q ? q.Account : null, IsPlan = proofs[b]?.IsPlan ?? false });
        foreach (int e in openE)
        {
            var t = entries[e];
            if (t.Date < bank.First || t.Date > bank.Last || (bank.IsCard && t.Date == bank.First) || (bank.Partial && Amount(e) < 0)) continue;
            bool twin = entries.Where((x, i) => i != e && !openE.Contains(i) && x.Amount == t.Amount && x.Account == t.Account && x.Category == t.Category
                && x.Subcategory == t.Subcategory && Math.Abs(x.Date.DayNumber - t.Date.DayNumber) <= Near).Any();
            if (twin) Add(Issue.Twice, [], [e], "An equal entry already matches a booking");
            else if (t.Date > bank.Last.AddDays(-Near)) Add(Issue.Pending, [], [e], "Too recent to be in the bank file");
            else Add(Issue.NotAtBank, [], [e], "No booking found; perhaps another account, or cash");
        }
        var (checkpoints, complete) = Checkpoints(ledger, bank, account, entries, bookedOn);
        var habits = pairs.GroupBy(p => (bookings[p.Key].Counterparty, bookings[p.Key].Amount < 0)).Where(g => g.Key.Counterparty.Length > 0)
            .Select(g => (g.Key, Total: g.Count(), Top: g.GroupBy(p => CategoryOf(entries[p.Value])).MaxBy(c => c.Count())!))
            .Where(x => x.Top.Count() * 2 > x.Total).ToDictionary(x => x.Key, x => entries[x.Top.First().Value]);
        return new(account, matched, findings.OrderByDescending(f => f.When).ToList(), checkpoints, complete, habits);
    }

    /// <summary>Entries count on the day the bank booked them, so purchases around the closing date cause no false difference.</summary>
    private static (List<Checkpoint>, bool) Checkpoints(Ledger ledger, BankData bank, string account, List<Transaction> entries, Dictionary<int, DateOnly> bookedOn)
    {
        if (bank.Statements.Count == 0) return ([], true);
        decimal Booked(DateOnly after, DateOnly until) => bank.Bookings.Where(b => b.Date > after && b.Date <= until).Sum(b => b.Amount);
        decimal App(DateOnly at)
        {
            decimal sum = ledger.Balances(at)[account];
            foreach (var (e, day) in bookedOn)
                sum += ((day <= at ? 1 : 0) - (entries[e].Date <= at ? 1 : 0)) * AmountIn(entries[e], account);
            return sum;
        }
        // A bank may print its closing balance before the day's last booking, usually its own fee.
        bool BookedOn(DateOnly day, decimal amount) => bank.Bookings.Any(b => b.Date == day && b.Amount == amount);
        bool complete = true;
        var ends = new List<Statement> { bank.Statements[0] };
        foreach (var s in bank.Statements.Skip(1))
        {
            decimal expected = ends[^1].Balance + Booked(ends[^1].Date, s.Date), gap = s.Balance - expected;
            if (gap == 0 || BookedOn(s.Date, -gap)) ends.Add(s with { Balance = expected });
            else if (ends.Count == 1 && BookedOn(ends[0].Date, gap)) { ends[0] = ends[0] with { Balance = ends[0].Balance + gap }; ends.Add(s); }
            else { complete = false; ends.Add(s); }
        }
        var list = ends.Select(s => new Checkpoint(s.Date, s.Balance, App(s.Date), true)).ToList();
        var start = bank.First.AddDays(-1);
        if (ends[0].Date >= bank.First) list.Insert(0, new(start, ends[0].Balance - Booked(start, ends[0].Date), App(start), false));
        var last = ends[^1];
        if (last.Date < bank.Last) list.Add(new(bank.Last, last.Balance + Booked(last.Date, bank.Last), App(bank.Last), false));
        return (list.OrderByDescending(c => c.Date).ToList(), complete);
    }

    /// <summary>Two to four items that add up to the target, preferring those listed first.</summary>
    private static int[]? Subset(IEnumerable<int> items, Func<int, decimal> amount, decimal target)
    {
        var list = items.Take(12).ToArray();
        int[]? Search(int from, int left, decimal rest)
        {
            if (left == 0) return rest == 0 ? [] : null;
            for (int i = from; i <= list.Length - left; i++)
                if (Search(i + 1, left - 1, rest - amount(list[i])) is { } found) return [list[i], .. found];
            return null;
        }
        for (int size = 2; size <= 4; size++) if (Search(0, size, target) is { } hit) return hit;
        return null;
    }

    /// <summary>Looks like the same payment with a typing mistake: one digit wrong, two swapped, or nearly equal.</summary>
    public static bool Similar(decimal a, decimal b, bool sameCategory)
    {
        (a, b) = (Math.Abs(a), Math.Abs(b));
        if (Math.Abs(a - b) <= Math.Max(a, b) * (sameCategory ? 0.5m : 0.05m)) return true;
        string x = a.ToString("0.00", CultureInfo.InvariantCulture), y = b.ToString("0.00", CultureInfo.InvariantCulture);
        if (x.Length != y.Length) return a == b * 10 || b == a * 10 || a == b * 100 || b == a * 100; // misplaced decimal point
        var wrong = Enumerable.Range(0, x.Length).Where(i => x[i] != y[i]).ToList();
        return wrong.Count == 1 || (wrong.Count == 2 && x[wrong[0]] == y[wrong[1]] && x[wrong[1]] == y[wrong[0]]);
    }
}
