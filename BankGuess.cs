using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace MoneyAppDesktop;

public sealed record DateStyle(string Text, string[] Formats, char Order)
{
    /// <summary>The order of day and month matters only if both are numbers.</summary>
    public static readonly IReadOnlyList<DateStyle> All =
    [
        new("31.12.2026", ["d.M.yyyy", "d.M.yy"], 'd'), new("2026-12-31", ["yyyy-M-d"], ' '), new("31/12/2026 (day first)", ["d/M/yyyy", "d/M/yy"], 'd'), new("12/31/2026 (month first)", ["M/d/yyyy", "M/d/yy"], 'm'),
        new("31-12-2026 (day first)", ["d-M-yyyy", "d-M-yy"], 'd'), new("12-31-2026 (month first)", ["M-d-yyyy", "M-d-yy"], 'm'), new("2026/12/31", ["yyyy/M/d"], ' '), new("2026.12.31", ["yyyy.M.d"], ' '), new("20261231", ["yyyyMMdd"], ' '),
        new("31 Dec 2026", ["d MMM yyyy", "d MMMM yyyy", "d-MMM-yyyy", "d-MMM-yy", "d MMM yy"], ' '), new("Dec 31, 2026", ["MMM d, yyyy", "MMMM d, yyyy", "MMM d yyyy"], ' '),
    ];
}

/// <summary>Guesses how to read an export that no rule knows: from the names of the columns in several languages, and from what is in them.</summary>
public static partial class BankGuess
{
    // in order of preference
    private static readonly string[] DateNames = ["buchungstag", "buchungsdatum", "booking date", "booked", "posting date", "post date", "posted", "completed date", "datum", "date", "fecha", "data", "дата"],
        BoughtNames = ["transaction date", "trans. date", "purchase date", "kaufdatum", "belegdatum", "umsatztag", "started date"],
        NotDate = ["valut", "wertstellung", "value date", "valeur", "valor"],
        AmountNames = ["betrag", "amount", "umsatz", "importe", "montant", "importo", "kwota", "bedrag", "beløb", "belopp", "сумма", "valor"],
        NotAmount = ["saldo", "balance", "kontostand", "solde", "остаток", "fee", "gebühr", "rate", "kurs", "original", "fremd", "foreign", "ursprung", "points", "punkte"],
        OutNames = ["soll", "belastung", "debit", "paid out", "money out", "withdrawal", "ausgang", "ausgabe", "lastschrift", "débit", "cargo", "debito", "addebit", "расход"],
        InNames = ["haben", "gutschrift", "credit", "paid in", "money in", "deposit", "eingang", "einnahme", "crédit", "abono", "credito", "accredit", "приход"],
        PayeeNames = ["empfänger", "begünstigter", "beguenstigter", "zahlungsbeteiligter", "payee", "merchant", "counterparty", "beneficiary", "partner", "händler", "bénéficiaire", "beneficiario", "получатель", "name", "beschreibung", "description",
            "descripción", "descrizione", "omschrijving", "libellé", "concepto", "opis", "описание"],
        PayerNames = ["sender", "zahlungspflichtig", "auftraggeber", "payer", "absender"],
        PurposeNames = ["verwendungszweck", "purpose", "reference", "memo", "mitteilung", "details", "notiz", "buchungstext", "referencia", "motif", "causale", "tytuł", "назначение", "beschreibung", "description"],
        BalanceNames = ["saldo", "balance", "kontostand", "solde", "остаток"], CurrencyNames = ["währung", "waehrung", "currency", "devise", "moneda", "valuta", "waluta", "валюта"],
        AccountNames = ["iban kontoinhaber", "iban auftragskonto", "auftragskonto", "account number", "account no", "kontonummer", "card number", "card no", "kartennummer", "account", "konto"],
        OutWords = ["S", "Soll", "D", "DR", "Debit", "DBIT", "Out", "Debet", "Af", "Lastschrift", "Belastung", "Ausgang", "-"], InWords = ["H", "Haben", "C", "CR", "Credit", "CRDT", "In", "Bij", "Gutschrift", "Eingang", "+"];

    [GeneratedRegex(@"\p{L}{4}|\p{L}.*\d.*\p{L}")] private static partial Regex Wordy();
    [GeneratedRegex(@"card|karte(?!nzahl)|visa|mastercard|amex|american express", RegexOptions.IgnoreCase)] private static partial Regex CardWords();
    [GeneratedRegex(@"\p{L}{2,}")] private static partial Regex NameWords();

    private static DateStyle? StyleOf(string cell) => DateStyle.All.FirstOrDefault(s => BankReader.ReadDate(s.Formats, cell) != null);
    private static bool IsNumber(string cell, string? point = null) => cell.Length is > 0 and < 30 && !Wordy().IsMatch(cell) && (point != null ? BankReader.Plain(point, cell) : BankReader.Plain(",", cell) ?? BankReader.Plain(".", cell)) != null;

    /// <summary>Null if the text has no lines with a date and a number.</summary>
    public static (BankRule Rule, BankTable Table)? Run(string text, string fileName)
    {
        (char Separator, List<List<string>> Rows, List<int> Lines)? best = null;
        foreach (char separator in ";,\t|")
        {
            var rows = CsvImporter.Parse(text, separator);
            var lines = Enumerable.Range(0, rows.Count).Where(i => rows[i].FindIndex(c => StyleOf(c.Trim()) != null) is >= 0 and var d && rows[i].Where((c, n) => n != d && IsNumber(c.Trim()) && StyleOf(c.Trim()) == null).Any()).ToList();
            if (lines.Count > 0 && (best == null || (lines.Count, rows[lines[0]].Count).CompareTo((best.Value.Lines.Count, best.Value.Rows[best.Value.Lines[0]].Count)) > 0)) best = (separator, rows, lines);
        }
        if (best is not var (sep, all, found)) return null;

        int first = found[0], filled = all[first].Count(c => c.Trim().Length > 0);
        int header = first - 1;
        while (header >= 0 && all[header].All(string.IsNullOrWhiteSpace)) header--;
        if (header >= 0 && (all[header].Count(c => c.Trim().Length > 0) * 2 < filled || all[header].Any(c => StyleOf(c.Trim()) != null || (IsNumber(c.Trim()) && !c.Any(char.IsLetter))))) header = -1;
        var table = header >= 0 ? new BankTable(all[header], all.Skip(header + 1)) : new BankTable(null, all.Skip(first));
        var rule = new BankRule
        {
            Name = NameFor(fileName), Separator = sep.ToString(), Recognize = header >= 0 ? table.Columns.Where(c => c.Length > 0).Distinct().ToArray() : [], WithoutHeader = header >= 0 ? 0 : all[first].Count,
            Card = CardWords().IsMatch(Path.GetFileNameWithoutExtension(fileName) + " " + string.Join(" ", all.Take(Math.Max(header + 1, 0)).SelectMany(r => r))), Columns = Columns(table, header >= 0),
        };
        rule = WithFormats(rule, table);
        rule = FindSeparate(rule, table);
        if (header < 0) rule = FindBalance(rule, table);
        return (rule, table);
    }

    /// <summary>Only words from the file's name: numbers there are often account numbers.</summary>
    private static string NameFor(string fileName)
    {
        string name = string.Join(" ", NameWords().Matches(Path.GetFileNameWithoutExtension(fileName)).Select(m => m.Value));
        return name.Length > 2 ? name : "My bank";
    }

    private static List<string> Values(BankTable table, string column) => table.Rows.Select(r => table.Cell(r, column)).Where(x => x.Length > 0).ToList();
    private static bool Mostly(List<string> values, Func<string, bool> test) => values.Count > 0 && values.Count(test) * 10 >= values.Count * 8;

    private static BankColumns Columns(BankTable table, bool named)
    {
        var columns = table.Columns.Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Where(table.Has).ToList();
        var values = columns.ToDictionary(c => c, c => Values(table, c));
        bool Contains(string column, string[] names) => names.Any(n => column.Contains(n, StringComparison.OrdinalIgnoreCase));
        // equal names first, then those beginning with it, then those containing it
        string? Pick(IEnumerable<string> from, string[] names) => from.Select(c => (Column: c, Rank: names.Select((n, i) => c.Equals(n, StringComparison.OrdinalIgnoreCase) ? i : c.StartsWith(n, StringComparison.OrdinalIgnoreCase) ? 100 + i
            : c.Contains(n, StringComparison.OrdinalIgnoreCase) ? 200 + i : 999).Min())).Where(x => x.Rank < 999).OrderBy(x => x.Rank).FirstOrDefault().Column;
        static string[] One(string? column) => column == null ? [] : [column];

        var dates = columns.Where(c => Mostly(values[c], v => StyleOf(v) != null)).ToList();
        string? date = Pick(dates.Where(c => !Contains(c, NotDate) && !Contains(c, BoughtNames)), DateNames) ?? dates.FirstOrDefault(c => !Contains(c, NotDate)) ?? dates.FirstOrDefault();
        string? bought = Pick(dates.Where(c => c != date), BoughtNames);
        var numbers = columns.Where(c => !dates.Contains(c) && Mostly(values[c], v => IsNumber(v))).ToList();
        string? balance = Pick(numbers, BalanceNames);
        var money = numbers.Where(c => c != balance && !Contains(c, NotAmount)).ToList();
        string? moneyOut = Pick(money, OutNames), moneyIn = Pick(money.Where(c => c != moneyOut), InNames), amount = Pick(money, AmountNames);
        if (amount == null && (moneyOut == null || moneyIn == null))
            amount = money.Where(c => c != moneyOut && c != moneyIn).OrderByDescending(c => values[c].Count(v => v.Contains('-'))).ThenByDescending(c => values[c].Count(v => v.Contains(',') || v.Contains('.'))).FirstOrDefault();
        if (amount != null) moneyOut = moneyIn = null;

        var texts = columns.Where(c => !dates.Contains(c) && !numbers.Contains(c) && values[c].Count > 0).ToList();
        string? direction = amount != null && !values[amount].Any(v => v.Contains('-') || v.Contains('(')) ? texts.Concat(numbers).FirstOrDefault(c => values[c].All(v => OutWords.Concat(InWords).Contains(v, StringComparer.OrdinalIgnoreCase)) && values[c].Any(v => OutWords.Contains(v, StringComparer.OrdinalIgnoreCase))) : null;
        string? account = Pick(columns.Where(c => values[c].Count > 0 && values[c].Distinct().Count() == 1 && !Contains(c, CurrencyNames)), AccountNames);
        var free = texts.Where(c => c != direction && c != account && !Contains(c, CurrencyNames) && !c.Contains("IBAN", StringComparison.OrdinalIgnoreCase)).ToList();
        string? payer = Pick(free.Where(c => !Contains(c, ["empfänger"])), PayerNames), payee = Pick(free.Where(c => c != payer), PayeeNames), purpose = Pick(free.Where(c => c != payee && c != payer), PurposeNames);
        if (payee == null && purpose == null) payee = free.MaxBy(c => values[c].Distinct().Count() * 1000.0 + values[c].Average(v => v.Length)); // the one that says the most
        return new() { Date = One(date), Bought = One(bought), Amount = One(amount), MoneyOut = One(moneyOut), MoneyIn = One(moneyIn), Direction = One(direction), Payee = One(payee), Payer = One(payer), Purpose = One(purpose), Balance = One(balance), Account = One(account) };
    }

    /// <summary>Finds out from the contents how the chosen columns write days and numbers.</summary>
    public static BankRule WithFormats(BankRule rule, BankTable table)
    {
        var c = rule.Columns;
        if (c.Date.Length > 0 && Styles(table, c.Date[0]) is { Count: > 0 } styles) rule = rule with { Dates = styles[0].Formats };
        var money = c.Amount.Concat(c.MoneyOut).Concat(c.MoneyIn).SelectMany(n => Values(table, n)).ToList();
        if (money.Count > 0)
        {
            int comma = money.Count(v => IsNumber(v, ",")), point = money.Count(v => IsNumber(v, "."));
            rule = rule with { Decimal = comma != point ? comma > point ? "," : "." : CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == "," ? "," : "." };
        }
        rule = rule with { OutWords = c.Direction.Length == 0 ? [] : Values(table, c.Direction[0]).Distinct().Where(v => OutWords.Contains(v, StringComparer.OrdinalIgnoreCase)).ToArray() };
        // amounts in several currencies cannot be added up, so only the usual one is read
        var currency = table.Columns.FirstOrDefault(n => CurrencyNames.Any(x => n.Equals(x, StringComparison.OrdinalIgnoreCase)) && Values(table, n).All(v => v.Length == 3 && v.All(char.IsLetter)));
        if (currency != null && Values(table, currency) is { } used && used.Distinct().Count() > 1) rule = rule with { Only = new() { [currency] = $"^{Regex.Escape(used.GroupBy(x => x).MaxBy(g => g.Count())!.Key)}$" } };
        rule = rule with { Reversed = false };
        if (c.Amount.Length > 0 && c.Direction.Length == 0)
        {
            var amounts = BankReader.Read(rule, table).Bookings;
            rule = rule with { Reversed = amounts.Count(b => b.Amount > 0) * 10 > amounts.Count * (rule.Card ? 5 : 8) }; // a card has few refunds
        }
        return rule;
    }

    /// <summary>The ways to read the days in this column, the likeliest first. More than one if day and month could be either way round.</summary>
    public static List<DateStyle> Styles(BankTable table, string column)
    {
        var values = Values(table, column);
        var fits = DateStyle.All.Select(s => (Style: s, Days: values.Select(v => BankReader.ReadDate(s.Formats, v)).OfType<DateOnly>().ToList())).Where(x => x.Days.Count * 10 >= values.Count * 8 && x.Days.Count > 0).ToList();
        // exports are sorted, and end today at the latest
        int Disorder(List<DateOnly> days) { int up = 0, down = 0; for (int i = 1; i < days.Count; i++) { if (days[i] > days[i - 1]) up++; if (days[i] < days[i - 1]) down++; } return Math.Min(up, down); }
        var today = DateOnly.FromDateTime(DateTime.Today).AddDays(7);
        bool dayFirst = !CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern.StartsWith("M", StringComparison.Ordinal);
        return fits.OrderByDescending(x => x.Days.Count).ThenBy(x => x.Days.Count(d => d > today)).ThenBy(x => Disorder(x.Days)).ThenBy(x => x.Style.Order == 'd' == dayFirst ? 0 : 1).Select(x => x.Style).ToList();
    }

    /// <summary>Two columns of which each line fills exactly one are money out and money in, whatever they are called. A balance proves which is which.</summary>
    private static BankRule FindSeparate(BankRule rule, BankTable table)
    {
        var c = rule.Columns;
        if (c.Date.Length == 0 || c.MoneyOut.Length > 0 || (c.Amount.Length > 0 && Values(table, c.Amount[0]).Any(v => v.Contains('-')))) return rule;
        var numbers = table.Columns.Where(n => n.Length > 0 && n != c.Date[0] && Mostly(Values(table, n), v => IsNumber(v))).Distinct().ToList();
        foreach (string a in numbers)
            foreach (string b in numbers.SkipWhile(x => x != a).Skip(1))
            {
                if (Values(table, a).Count == table.Rows.Count || Values(table, b).Count == table.Rows.Count || table.Rows.Any(r => table.Cell(r, a).Length > 0 == table.Cell(r, b).Length > 0)) continue;
                BankRule Try(string moneyOut, string moneyIn, string[] balance) => WithFormats(rule with { Columns = c with { Amount = [], Direction = [], MoneyOut = [moneyOut], MoneyIn = [moneyIn], Balance = balance } }, table);
                foreach (string left in numbers.Where(x => x != a && x != b))
                    foreach (var proved in new[] { Try(a, b, [left]), Try(b, a, [left]) }) if (BankReader.Read(proved, table).AddsUp == true) return proved;
                return Try(a, b, c.Balance);
            }
        return rule;
    }

    /// <summary>Without column names, the amounts prove which column is the balance.</summary>
    private static BankRule FindBalance(BankRule rule, BankTable table)
    {
        if (rule.Columns.Amount.Length == 0 || table.Rows.Count < 4) return rule;
        var numbers = table.Columns.Where(c => !rule.Columns.Date.Contains(c) && Mostly(Values(table, c), v => IsNumber(v, rule.Decimal))).Take(8).ToList();
        foreach (string a in numbers)
            foreach (string b in numbers.Where(x => x != a))
            {
                var pair = rule with { Reversed = false, Columns = rule.Columns with { Amount = [a], Balance = [b] } };
                if (BankReader.Read(pair, table).AddsUp == true) return pair;
            }
        return rule;
    }
}
