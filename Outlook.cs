namespace MoneyAppDesktop;

/// <summary>A payment that is known to come, with the balance of its accounts after it, in their own currencies. Open: it waits for an answer. About: the amount may differ.</summary>
public sealed record Move(string Id, DateOnly Date, bool Open, bool About, decimal Amount, string Category, string Subcategory, string From, string To, string Note, decimal Out, decimal In)
{
    public decimal? FromAfter { get; set; }
    public decimal? ToAfter { get; set; }
}

/// <summary>The lowest balance of an account that pays something. After is empty if it is today's; Below is the first day under zero, unless it is so already.</summary>
public sealed record Low(string Account, decimal Now, decimal Lowest, Move? After, bool About, DateOnly? Below);

/// <summary>
/// What the known payments of the next days do to each account: recurring ones, and entries with a later date. Everyday spending is not guessed.
/// What still waits for an answer counts today. On the same day, money leaves an account before any arrives, so the lowest balance is the worst case.
/// MoneyApp\recur.js has the same rules, and outlook-cases.json there tests both.
/// </summary>
public sealed record Outlook(IReadOnlyList<Move> Moves, IReadOnlyList<Low> Accounts)
{
    public static Outlook Of(Ledger ledger, DateOnly today, int days = 31)
    {
        var until = today.AddDays(days);
        var names = ledger.Categories;
        var moves = Recurring.Due(ledger, until).Select(p => new Move(p.Id, p.Date > today ? p.Date : today, p.Date <= today, p.Rule.Ask, p.Rule.Amount,
                names.Show(p.Rule.Category), names.Show(p.Rule.Category, p.Rule.Subcategory), p.Rule.From, p.Rule.To, p.Rule.Note, p.Rule.Amount, p.Rule.Amount))
            .Concat(ledger.Entries.Where(t => t.Date > today && t.Date <= until).Select(t => new Move(t.Uid, t.Date, false, false, t.Amount,
                t.Category, t.Subcategory, t.From, t.To, t.Note, t.FromAmount ?? t.Amount, t.ToAmount ?? t.Amount)))
            .OrderBy(m => m.Date).ThenBy(m => m.To.Length == 0 ? 0 : m.From.Length > 0 ? 1 : 2).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
        var start = ledger.Balances(today);
        var accounts = new List<Low>();
        foreach (string account in moves.SelectMany(m => new[] { m.From, m.To }).Where(a => a.Length > 0).Distinct().Order(StringComparer.Ordinal))
        {
            decimal now = start.GetValueOrDefault(account), balance = now;
            var low = new Low(account, now, now, null, false, null);
            bool about = false, pays = false;
            var steps = moves.SelectMany(m => new[] { (Move: m, In: false), (Move: m, In: true) }).Where(s => (s.In ? s.Move.To : s.Move.From) == account);
            foreach (var (move, comes) in steps.OrderBy(s => s.Move.Date).ThenBy(s => s.In))
            {
                balance += comes ? move.In : -move.Out;
                if (comes) move.ToAfter = balance; else (move.FromAfter, pays) = (balance, true);
                about |= move.About;
                if (balance < low.Lowest) low = low with { Lowest = balance, After = move, About = about };
                if (now >= 0 && balance < 0) low = low with { Below = low.Below ?? move.Date };
            }
            if (pays) accounts.Add(low);
        }
        return new(moves, accounts);
    }
}
