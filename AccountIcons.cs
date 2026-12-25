using System.Text.RegularExpressions;
using System.Windows.Media;

namespace MoneyAppDesktop;

/// <summary>A picture for an account, guessed from its currency, its use, and its name in the languages of the app. MoneyApp\app.js has the same words.</summary>
public static class AccountIcons
{
    private const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Geometry Coin = Draw("M12 20a8 8 0 1 0 0-16a8 8 0 0 0 0 16z M12 8v8 M9.5 10h5 M9.5 14h5"), Card = Draw("M3 6h18v12H3z M3 10h18 M7 15h3"), Bank = Draw("M4 10h16 M5 10l7-5l7 5 M7 10v7 M12 10v7 M17 10v7 M4 19h16");
    private static readonly (Regex Words, Geometry Icon)[] Named =
    [
        (new("depot|broker|invest|aktien|portfolio|securit|wertpapier|titres|valores", Any), Draw("M4 17l5-5l4 3l7-8 M15 7h5v5")),
        (new("sav(e|ing)|spar|tagesgeld|festgeld|ahorro|épargne|livret|risparmi|poupan|oszcz|spoř|opspar|sääst|econom|megtakar|αποταμ|birikim|заощад", Any), Draw("M5 12a7 6 0 0 1 14 0v4h-2v3h-3v-2h-4v2H7v-3a6 6 0 0 1-2-4z M15 11h.01")),
        (new("card|karte|carte|tarjeta|carta|cartão|kaart|karta|kort|kortti|kártya|κάρτα|kart|картка|visa|master|amex", Any), Card),
        (new("cash|bargeld|geldb|wallet|efectivo|espèces|contant|dinheiro|gotówk|hotovost|kontant|käteinen|numerar|készpénz|μετρητ|nakit|готівк|portemon", Any), Draw("M3 7h18v10H3z M12 14a2 2 0 1 0 0-4a2 2 0 0 0 0 4z")),
    ];

    private static Geometry Draw(string path) { var g = Geometry.Parse(path); g.Freeze(); return g; }

    public static Geometry Of(string account, string code, bool paidOff) => code.Length > 0 && !CurrencyBook.National(code) ? Coin : paidOff ? Card : Named.FirstOrDefault(n => n.Words.IsMatch(account)).Icon ?? Bank;
}
