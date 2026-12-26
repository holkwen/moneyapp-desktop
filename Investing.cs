namespace MoneyAppDesktop;

/// <summary>
/// What was invested: purchases less sales from the broker data, and the user's own investment entries that are not about the same money.
/// Trades are not entries of the app; as Transactions they can be added up in the same way, with the broker as category.
/// The phone app's invest.js uses the same rules.
/// </summary>
public sealed record Investing(IReadOnlyList<Transaction> Trades, IReadOnlyList<Transaction> Own)
{
    private const int Days = 14; // a savings plan is collected first and buys later, and an entry may have either day

    public IEnumerable<Transaction> All => Trades.Concat(Own);
    public decimal Sum(Period p) => All.Where(t => p.Contains(t.Date)).Sum(t => t.Amount);

    public static Investing Of(Ledger ledger, Portfolio? portfolio)
    {
        var own = ledger.Entries.Where(t => t.Flow == Flow.Investment).ToList();
        if (portfolio == null) return new([], own);
        var trades = portfolio.Moves.Where(m => m.Type is MoveType.Buy or MoveType.Sell)
            .Select(m => new Transaction(-1, Kind.Investment, ledger.Main, -m.Cash, m.Broker, m.Name, m.Date, null, "", "", "", "", "") { AtBroker = true }).ToList();

        var accounts = ledger.Balances(DateOnly.MaxValue).Keys.ToList();
        var brokers = portfolio.Brokers.Select(b => (Broker: b, Account: Portfolio.AccountFor(b, accounts))).Where(b => b.Account != null).ToLookup(b => b.Account!, b => b.Broker);
        var paidIn = portfolio.Moves.Where(m => m.Type == MoveType.Transfer && m.Cash > 0).ToList();
        var bought = portfolio.Moves.Where(m => m.Type == MoveType.Buy).ToList();

        static bool Same(decimal a, decimal b) => Math.Abs(a - b) <= 0.02m;
        static int Apart(DateOnly a, DateOnly b) => Math.Abs(a.DayNumber - b.DayNumber);
        static bool Take(List<BrokerMove> moves, Transaction t, IEnumerable<string>? of = null) =>
            moves.Where(m => Same(Math.Abs(m.Cash), t.Amount) && Apart(m.Date, t.Date) <= Days && (of == null || of.Contains(m.Broker))).MinBy(m => Apart(m.Date, t.Date)) is { } same && moves.Remove(same);

        // money that the user entered as a transfer to the broker explains a payment there, so no investment entry can be about it
        foreach (var t in ledger.Entries.Where(t => t.Kind == Kind.Transfer && brokers.Contains(t.To))) Take(paidIn, t, brokers[t.To]);
        // entered as paid from the account at the broker: the purchase itself. From another account: the payment to the broker, as for savings plans
        var left = own.Where(t => !(brokers.Contains(t.From) ? Take(bought, t, brokers[t.From]) : Take(paidIn, t))).ToList();

        // one payment entered in several parts, or several payments entered as one
        foreach (var m in paidIn.ToList())
            if (left.Where(t => !brokers.Contains(t.From) && Apart(t.Date, m.Date) <= Days).GroupBy(t => t.Date).Where(g => Same(g.Sum(t => t.Amount), m.Cash)).MinBy(g => Apart(g.Key, m.Date)) is { } parts)
            {
                paidIn.Remove(m);
                left = left.Except(parts.ToList()).ToList();
            }
        foreach (var t in left.Where(t => !brokers.Contains(t.From)).ToList())
            if (paidIn.Where(m => Apart(m.Date, t.Date) <= Days).GroupBy(m => (m.Broker, m.Date)).Where(g => Same(g.Sum(m => m.Cash), t.Amount)).MinBy(g => Apart(g.Key.Date, t.Date)) is { } several)
            {
                foreach (var m in several.ToList()) paidIn.Remove(m);
                left.Remove(t);
            }
        return new(trades, left);
    }

    // Names the user may have given these categories, in any language. The Dutch "Rente" is left out: in German it is a pension.
    private const string InterestWords = "Interest|Zinsen|Проценты|Процент|Intérêts|Intereses|Interessi|Juros|Odsetki|Відсотки|Úroky|Ränta|Räntor|Renter|Korko|Korot|Dobândă|Dobânzi|Kamat|Kamatok|Τόκοι|Faiz";
    private const string DividendWords = "Dividends|Dividend|Dividenden|Dividende|Дивиденды|Дивиденд|Dividendes|Dividendos|Dividendo|Dividendi|Dividenda|Dividendy|Дивіденди|Дивіденд|Dywidendy|Dywidenda|Utdelning|Utdelningar|Udbytte|Udbytter|Utbytte|Utbytter|Osinko|Osingot|Osztalék|Osztalékok|Μέρισμα|Μερίσματα|Temettü|Temettüler";

    /// <summary>
    /// Dividends and interest at the brokers, after tax, that the user did not enter. They get the category of those that were entered.
    /// </summary>
    public static List<Transaction> Income(Ledger ledger, Portfolio? portfolio)
    {
        if (portfolio == null) return [];
        var accounts = ledger.Balances(DateOnly.MaxValue).Keys.ToList();
        var brokers = portfolio.Brokers.Select(b => (Broker: b, Account: Portfolio.AccountFor(b, accounts))).Where(b => b.Account != null).ToLookup(b => b.Account!, b => b.Broker);
        var left = portfolio.Moves.Where(m => m.Type is MoveType.Dividend or MoveType.Interest && m.Cash != 0).ToList();
        var entered = ledger.Entries.Where(t => t.Kind == Kind.Income).ToList();
        var found = new List<(MoveType Type, Transaction Entry)>();

        static int Apart(BrokerMove m, Transaction t) => Math.Abs(m.Date.DayNumber - t.Date.DayNumber);
        bool Take(Transaction t, int days, IEnumerable<string>? of)
        {
            if (left.Where(m => Math.Abs(m.Cash - t.Amount) <= 0.02m && Apart(m, t) <= days && (of == null || of.Contains(m.Broker))).MinBy(m => Apart(m, t)) is not { } same) return false;
            found.Add((same.Type, t));
            return left.Remove(same);
        }
        var open = entered.Where(t => brokers.Contains(t.To) && !Take(t, Days, brokers[t.To])).ToList();
        foreach (var t in entered.Where(t => !brokers.Contains(t.To))) Take(t, 5, null); // paid out to another account
        // everything of a month entered as one sum
        foreach (var t in open)
            foreach (MoveType[] types in new MoveType[][] { [MoveType.Dividend], [MoveType.Interest], [MoveType.Dividend, MoveType.Interest] })
            {
                var month = left.Where(m => types.Contains(m.Type) && brokers[t.To].Contains(m.Broker) && m.Date.Year == t.Date.Year && m.Date.Month == t.Date.Month).ToList();
                if (month.Count < 2 || Math.Abs(month.Sum(m => m.Cash) - t.Amount) > 0.02m) continue;
                if (types.Length == 1) found.Add((types[0], t));
                left.RemoveAll(month.Contains);
                break;
            }

        (string, string) Place(MoveType type, string name, string words)
        {
            var names = words.Split('|').Append(name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            static (string, string)? Usual(IEnumerable<Transaction> of) => of.GroupBy(t => (t.Category, t.Subcategory)).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            bool Named(string s) => names.Contains(s.Trim());
            return Usual(found.Where(f => f.Type == type).Select(f => f.Entry)) ?? Usual(entered.Where(t => Named(t.Subcategory) || t.Subcategory.Length == 0 && Named(t.Category))) 
                ?? Usual(entered.Where(t => Named(t.Category)).Select(t => t with { Subcategory = "" })) ?? (L.T("Investments"), name);
        }
        var places = new Dictionary<MoveType, (string Category, string Subcategory)> { [MoveType.Dividend] = Place(MoveType.Dividend, L.T("Dividends"), DividendWords), [MoveType.Interest] = Place(MoveType.Interest, L.T("Interest"), InterestWords) };
        return left.Select(m => new Transaction(-1, Kind.Income, ledger.Main, Math.Round(m.Cash, 2, MidpointRounding.AwayFromZero), places[m.Type].Category, places[m.Type].Subcategory, m.Date, null, "", "", m.Name, "", m.Broker) { AtBroker = true }).ToList();
    }
}
