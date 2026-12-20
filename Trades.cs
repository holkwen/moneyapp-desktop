using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace MoneyAppDesktop;

/// <summary>
/// A purchase, sale or dividend typed by the user, for the time after the last broker export. Amount is what was paid or received in total.
/// Plan: collected from the bank account, not paid from the broker's cash. Known: the last move the export had when this was entered.
/// </summary>
public sealed record Trade(string Id, string Broker, DateOnly Date, MoveType Type, string Isin, string Name, decimal Shares, decimal Amount, decimal Tax, bool Plan, DateTime Known)
{
    /// <summary>When it was typed; keeps trades of the same day in order.</summary>
    public DateTime Entered { get; init; }

    /// <summary>Whether an export's line is this trade. The day may differ a little, as orders can take time.</summary>
    public bool Matches(BrokerMove m) => m.Broker == Broker && m.Isin == Isin && m.Type == Type && Math.Abs(m.Date.DayNumber - Date.DayNumber) <= 5
        && (Type == MoveType.Dividend ? Math.Abs(m.Cash - Amount) <= 0.02m : Math.Abs(Math.Abs(m.Shares) - Shares) <= Shares * 0.001m);

    public BrokerMove ToMove(int order) => new(Broker, Date.ToDateTime(new(23, 0)).AddSeconds(order), Type, Isin, Name,
        Type switch { MoveType.Buy => Shares, MoveType.Sell => -Shares, _ => 0 }, Type == MoveType.Buy ? -Amount : Amount, 0, Tax,
        Shares > 0 ? (Amount + Tax) / Shares : 0, 0, "", "", Name, BrokerMove.Own + Id) { Planned = Plan };
}

public enum TradeState { Counted, InExport, NotInExport, NoExport }

/// <summary>A row of the list of own trades.</summary>
public sealed record TradeLine(Trade Trade, TradeState State)
{
    public string What => Trade.Type switch { MoveType.Buy => Trade.Plan ? L.T("Savings plan") : L.T("Purchase"), MoveType.Sell => L.T("Sale"), _ => L.T("Dividend") };
    public decimal? Shares => Trade.Type == MoveType.Dividend ? null : Trade.Shares;
    public string Status => State switch
    {
        TradeState.Counted => L.T("Counted"),
        TradeState.InExport => L.T("In the export now"),
        TradeState.NotInExport => L.T("Not found in the export, not counted"),
        _ => L.T("Not counted: open the broker's export"),
    };
}

/// <summary>Keeps the trades in a readable file on this computer, next to the other settings.</summary>
public static class TradeFile
{
    /// <summary>Throws if the file exists but cannot be read, so that it is never overwritten by mistake.</summary>
    public static List<Trade> Load(string path)
    {
        if (!File.Exists(path)) return [];
        try
        {
            var list = JsonSerializer.Deserialize<List<Trade>>(File.ReadAllText(path));
            if (list == null || list.Any(t => t?.Id == null || t.Isin == null || t.Broker == null || t.Name == null)) throw new JsonException();
            return list;
        }
        catch (JsonException) { throw new InvalidDataException($"The file with your own trades is damaged:\n{path}\n\nThe version before the last change is in {Path.GetFileName(path)}.previous."); }
    }

    public static void Save(string path, List<Trade> trades)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(trades, new JsonSerializerOptions { WriteIndented = true }));
        if (File.Exists(path)) File.Copy(path, path + ".previous", true);
        File.Move(path + ".new", path, true);
    }
}

public static partial class SecurityText
{
    [GeneratedRegex("^[A-Z]{2}[A-Z0-9]{9}[0-9]$")] private static partial Regex Shape();
    [GeneratedRegex(@"^\d{1,9}(?:[.,]\d{1,10})?$")] private static partial Regex Plain();

    /// <summary>Checks the last digit too, which finds nearly every typing mistake.</summary>
    public static bool IsIsin(string s)
    {
        if (!Shape().IsMatch(s)) return false;
        string digits = string.Concat(s.Select(c => char.IsDigit(c) ? c.ToString() : (c - 'A' + 10).ToString(CultureInfo.InvariantCulture)));
        int sum = 0;
        for (int i = 0; i < digits.Length; i++)
        {
            int d = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1) d *= 2;
            sum += d > 9 ? d - 9 : d;
        }
        return sum % 10 == 0;
    }

    /// <summary>1,234567 or 1.234567. The only separator is always the decimal one.</summary>
    public static decimal? Shares(string text)
    {
        string s = text.Trim();
        return Plain().IsMatch(s) ? decimal.Parse(s.Replace(',', '.'), CultureInfo.InvariantCulture) : null;
    }
}

/// <summary>A savings plan seen in the export or in own trades, and when its next purchase should happen.</summary>
public sealed record PlanDue(string Broker, string Isin, string Name, decimal Amount, DateOnly Due, decimal? Price)
{
    public override string ToString() => L.F("Savings plan {0}, {1}, due about {2:d}", Name, Money.Full(Amount), Due);
}

/// <summary>Enters or changes one purchase, sale or dividend.</summary>
public sealed class TradeWindow : FormWindow
{
    private sealed record Security(string Isin, string Name) { public override string ToString() => Isin.Length == 0 ? L.T(Name) : Name; }
    private static readonly Security Another = new("", "Another security…");
    private static readonly MoveType[] Types = [MoveType.Buy, MoveType.Sell, MoveType.Dividend];

    private readonly Portfolio _portfolio;
    private readonly Trade? _old;
    private readonly IReadOnlyDictionary<string, Price> _prices;
    private readonly ComboBox _plans = new(), _type = new() { ItemsSource = new[] { L.T("Purchase"), L.T("Sale"), L.T("Dividend") } }, _broker = new(), _security = new();
    private readonly TextBox _isin = new(), _name = new(), _shares = new(), _amount = new(), _tax = new() { ToolTip = L.T("Optional. Only used to show the gain before tax.") };
    private readonly DatePicker _date = new();
    private readonly CheckBox _plan = new() { Content = L.T("Savings plan, collected from my bank account") };
    private readonly TextBlock _isinLabel, _nameLabel, _sharesLabel, _amountLabel, _taxLabel, _planLabel, _hint;
    private bool _filling = true, _estimated;
    private string _confirmed = "";

    public Trade? Result { get; private set; }
    public bool AddMore { get; private set; }

    public TradeWindow(Window owner, Portfolio portfolio, IReadOnlyDictionary<string, Price> prices, Trade? old = null) : base(owner, old == null ? L.T("New trade") : L.T("Change trade"), 560)
    {
        (_portfolio, _prices, _old) = (portfolio, prices, old);
        var until = string.Join(", ", portfolio.Until.OrderBy(u => u.Key).Select(u => $"{u.Key} {u.Value:d}"));
        var intro = Quiet(L.F("For trades that are not in your exports yet. They reach to: {0}. A newer export replaces what you enter here.", until));
        intro.Margin = new(0, 0, 0, 12);
        Intro.Children.Add(intro);

        var plans = old == null ? portfolio.PlansDue(prices) : [];
        if (plans.Count > 0)
        {
            _plans.ItemsSource = plans.Cast<object>().Prepend(L.T("Empty form")).ToList();
            _plans.SelectedIndex = 0;
            Row(L.T("Start with"), _plans);
        }
        Row(L.T("Type"), _type);
        Row(L.T("Broker"), _broker);
        Row(L.T("Security"), _security);
        _isinLabel = Row("ISIN", _isin);
        _nameLabel = Row(L.T("Name"), _name);
        Row(L.T("Date"), _date);
        _sharesLabel = Row(L.T("Shares"), _shares);
        _amountLabel = Row(L.T("Total paid"), _amount);
        _taxLabel = Row(L.T("Tax withheld"), _tax);
        _planLabel = Row("", _plan);
        _hint = Quiet("");
        Row("", _hint);

        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Save"), Dock.Right, (_, _) => Finish(false)).IsDefault = true;
        if (old == null) AddButton(L.T("Save and add another"), Dock.Right, (_, _) => Finish(true));

        _broker.ItemsSource = portfolio.Until.Keys.Order().ToList();
        _type.SelectedIndex = old == null ? 0 : Array.IndexOf(Types, old.Type);
        _broker.SelectedItem = old?.Broker ?? portfolio.Until.Keys.Order().First();
        _date.SelectedDate = old?.Date.ToDateTime(TimeOnly.MinValue) ?? DateTime.Today;
        FillSecurities();
        if (old != null)
        {
            Choose(old.Isin, old.Name);
            _shares.Text = Plain(old.Shares);
            _amount.Text = old.Amount.ToString("0.00", CultureInfo.CurrentCulture);
            _tax.Text = old.Tax == 0 ? "" : old.Tax.ToString("0.00", CultureInfo.CurrentCulture);
            _plan.IsChecked = old.Plan;
        }
        _filling = false;
        Arrange();

        _plans.SelectionChanged += (_, _) => { if (_plans.SelectedItem is PlanDue p) StartWith(p); };
        _type.SelectionChanged += (_, _) => { if (!_filling) { FillSecurities(); Arrange(); } };
        _broker.SelectionChanged += (_, _) => { if (!_filling) { FillSecurities(); Arrange(); } };
        _security.SelectionChanged += (_, _) => { if (!_filling) Arrange(); };
        _shares.TextChanged += (_, _) => { _estimated = false; ShowHint(); };
        _amount.TextChanged += (_, _) => ShowHint();
        _tax.TextChanged += (_, _) => ShowHint();
    }

    private MoveType Type => Types[_type.SelectedIndex];
    private string Broker => (string)_broker.SelectedItem;
    private static string Plain(decimal shares) => shares.ToString("0.##########", CultureInfo.CurrentCulture);

    /// <summary>For a sale only what is held there, otherwise every security known from the exports.</summary>
    private void FillSecurities()
    {
        var chosen = _security.SelectedItem as Security;
        var known = _portfolio.Holdings.Where(h => Type != MoveType.Sell || (h.Broker == Broker && (h.IsOpen || h.Isin == _old?.Isin)))
            .OrderByDescending(h => h.Broker == Broker && h.IsOpen).GroupBy(h => h.Isin)
            .Select(g => new Security(g.Key, g.First().Name)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (Type != MoveType.Sell) known.Add(Another);
        bool before = _filling;
        _filling = true;
        _security.ItemsSource = known;
        _security.SelectedItem = known.FirstOrDefault(s => s.Isin == chosen?.Isin);
        _filling = before;
    }

    private void Choose(string isin, string name)
    {
        var known = _security.Items.Cast<Security>().FirstOrDefault(s => s.Isin == isin);
        _security.SelectedItem = known ?? Another;
        if (known == null) (_isin.Text, _name.Text) = (isin, name);
    }

    private void StartWith(PlanDue p)
    {
        _filling = true;
        _type.SelectedIndex = 0;
        _broker.SelectedItem = p.Broker;
        FillSecurities();
        Choose(p.Isin, p.Name);
        _date.SelectedDate = p.Due.ToDateTime(TimeOnly.MinValue) is var due && due > DateTime.Today ? DateTime.Today : due;
        _amount.Text = p.Amount.ToString("0.00", CultureInfo.CurrentCulture);
        _shares.Text = p.Price is > 0 ? Plain(Math.Round(p.Amount / p.Price.Value, 6)) : "";
        _plan.IsChecked = true;
        _filling = false;
        Arrange();
        _estimated = _shares.Text.Length > 0;
        ShowHint();
        _shares.Focus();
        _shares.SelectAll();
    }

    private void Arrange()
    {
        static void Show(bool yes, params UIElement[] elements) { foreach (var e in elements) e.Visibility = yes ? Visibility.Visible : Visibility.Collapsed; }
        Show(ReferenceEquals(_security.SelectedItem, Another), _isin, _isinLabel, _name, _nameLabel);
        Show(Type != MoveType.Dividend, _shares, _sharesLabel);
        Show(Type == MoveType.Sell, _tax, _taxLabel);
        Show(Type == MoveType.Buy, _plan, _planLabel);
        _amountLabel.Text = Type == MoveType.Buy ? L.T("Total paid") : L.T("Received");
        _amount.ToolTip = Type == MoveType.Buy ? L.T("The whole amount including fees") : L.T("What arrived, after fees and tax");
        ShowHint();
    }

    private Price? LastPrice => _security.SelectedItem is Security { Isin.Length: > 0 } s ? _prices.GetValueOrDefault(s.Isin) : null;
    private decimal Tax => Type == MoveType.Sell ? AmountText.Parse(_tax.Text) ?? 0 : 0;

    private void ShowHint()
    {
        if (_filling) return;
        ClearProblem();
        var parts = new List<string>();
        if (Type != MoveType.Dividend)
        {
            if (_estimated) parts.Add(L.T("The shares are only an estimate. Please correct them."));
            if (SecurityText.Shares(_shares.Text) is > 0 and var shares && AmountText.Parse(_amount.Text) is > 0 and var amount) parts.Add(L.F("That is {0} per share.", Money.Full((amount + Tax) / shares)));
            if (LastPrice is { } p) parts.Add(L.F("Last known price: {0} on {1:d}.", Money.Full(p.Value), p.Time));
            if (Type == MoveType.Sell && Held() is > 0 and var held) parts.Add(L.F("You hold {0} shares.", Plain(held)));
        }
        _hint.Text = string.Join(" ", parts);
    }

    private decimal Held() => _security.SelectedItem is Security s
        ? (_portfolio.Holdings.FirstOrDefault(h => h.Broker == Broker && h.Isin == s.Isin)?.Shares ?? 0) + (_old is { Type: MoveType.Sell } o && o.Isin == s.Isin && o.Broker == Broker ? o.Shares : 0) : 0;

    private void Finish(bool another)
    {
        if (!Read()) return;
        AddMore = another;
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) DialogResult = true; else Close();
    }

    /// <summary>Fills Result, or shows what is wrong. Something unusual is accepted when Save is clicked a second time.</summary>
    public bool Read()
    {
        if (_security.SelectedItem is not Security chosen) return Fail(L.T("Choose a security."));
        var (isin, name) = ReferenceEquals(chosen, Another) ? (_isin.Text.Replace(" ", "").ToUpperInvariant(), _name.Text.Trim()) : (chosen.Isin, chosen.Name);
        if (!SecurityText.IsIsin(isin)) return Fail(L.T("Enter the ISIN, 12 characters such as DE0007164600. Please check it for typing mistakes."));
        if (name.Length == 0) return Fail(L.T("Enter a name."));
        if (_date.SelectedDate is not { } day) return Fail(L.T("Choose a date."));
        if (day.Date > DateTime.Today) return Fail(L.T("The date is in the future. Enter the trade once it was carried out."));
        var date = DateOnly.FromDateTime(day);
        if (date < _portfolio.Until[Broker]) return Fail(L.F("Your {0} export already covers this day: it reaches to {1:d}.", Broker, _portfolio.Until[Broker]));
        decimal shares = 0;
        if (Type != MoveType.Dividend)
        {
            if (SecurityText.Shares(_shares.Text) is not > 0) return Fail(L.T("Enter the number of shares, such as 10 or 1,234567."));
            shares = SecurityText.Shares(_shares.Text)!.Value;
        }
        if (AmountText.Parse(_amount.Text) is not { } amount || amount == 0) return Fail(L.T("Enter the amount, such as 125,00."));
        if (Type == MoveType.Sell && _tax.Text.Trim().Length > 0 && AmountText.Parse(_tax.Text) == null) return Fail(L.T("Enter the tax as an amount, or leave it empty."));
        if (Type == MoveType.Sell && shares > Held()) return Fail(L.F("You hold only {0} shares at {1}.", Plain(Held()), Broker));

        var trade = new Trade(_old?.Id ?? Guid.NewGuid().ToString("N"), Broker, date, Type, isin, name, shares, amount, Tax, Type == MoveType.Buy && _plan.IsChecked == true,
            _old != null && _old.Broker == Broker ? _old.Known : _portfolio.LastExported[Broker]) { Entered = _old?.Entered ?? DateTime.Now };
        var doubts = new List<string>();
        if (_estimated) doubts.Add(L.T("The number of shares is still the estimate."));
        if (_portfolio.Moves.FirstOrDefault(m => m.Key != BrokerMove.Own + trade.Id && trade.Matches(m)) is { } same)
            doubts.Add(same.IsOwn ? L.F("The same trade is already there on {0:d}, entered by you.", same.Date) : L.F("The same trade is already there on {0:d}, from the export.", same.Date));
        if (Type != MoveType.Dividend && LastPrice is { } p && (amount + Tax) / shares / p.Value is < 0.6m or > 1.7m)
            doubts.Add(L.F("{0} per share is far from the last known price of {1}.", Money.Full((amount + Tax) / shares), Money.Full(p.Value)));
        string key = $"{trade with { Id = "", Entered = default }}";
        if (doubts.Count > 0 && _confirmed != key)
        {
            _confirmed = key;
            return Fail(string.Join(" ", doubts) + " " + L.T("If it is right, click Save again."));
        }
        Result = trade;
        return true;
    }
}

/// <summary>All trades entered by hand, to change or delete them.</summary>
public sealed class TradesWindow : Window
{
    public DataGrid Grid { get; }

    public TradesWindow(Window owner, Func<IReadOnlyList<TradeLine>> lines, Action<Trade> change, Action<IReadOnlyList<Trade>> delete)
    {
        (Owner, Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation, ShowInTaskbar, FontFamily, FontSize) =
            (owner, L.T("My trades"), 1000, 460, 700, 300, WindowStartupLocation.CenterOwner, false, owner.FontFamily, owner.FontSize);
        SetResourceReference(BackgroundProperty, "Viz.Page");
        Style Find(string name) => (Style)owner.FindResource(name);
        Grid = new DataGrid { Style = Find("Table"), SelectionMode = DataGridSelectionMode.Extended };
        void Column(string header, string path, double width, string? format = null, bool number = false, bool star = false)
        {
            var column = new DataGridTextColumn
            {
                Header = header, Binding = new System.Windows.Data.Binding(path) { StringFormat = format, ConverterCulture = CultureInfo.CurrentCulture },
                Width = new(width, star ? DataGridLengthUnitType.Star : DataGridLengthUnitType.Pixel), ElementStyle = Find(number ? "Num" : "Cell"),
            };
            if (number) column.HeaderStyle = Find("NumHeader");
            Grid.Columns.Add(column);
        }
        Column(L.T("Date"), "Trade.Date", 95, "d");
        Column(L.T("Broker"), "Trade.Broker", 115);
        Column(L.T("Type"), "What", 105);
        Column(L.T("Security"), "Trade.Name", 1, star: true);
        Column(L.T("Shares"), "Shares", 90, "#,##0.######", true);
        Column(L.T("Amount"), "Trade.Amount", 95, "N2", true);
        Column(L.T("Status"), "Status", 265);
        Button Make(string text, Dock side) { var b = new Button { Content = text, MinWidth = 90, Margin = side == Dock.Right ? new(8, 0, 0, 0) : new(0, 0, 8, 0) }; DockPanel.SetDock(b, side); return b; }
        Button edit = Make(L.T("Change…"), Dock.Left), remove = Make(L.T("Delete"), Dock.Left), close = Make(L.T("Close"), Dock.Right);
        void Refresh() { Grid.ItemsSource = lines(); Enable(); }
        void Enable()
        {
            remove.IsEnabled = Grid.SelectedItems.Count > 0;
            edit.IsEnabled = Grid.SelectedItems.Count == 1 && Grid.SelectedItem is TradeLine { State: TradeState.Counted };
        }
        Grid.SelectionChanged += (_, _) => Enable();
        edit.Click += (_, _) => { if (Grid.SelectedItem is TradeLine l) { change(l.Trade); Refresh(); } };
        Grid.MouseDoubleClick += (_, _) => { if (edit.IsEnabled && Grid.SelectedItem is TradeLine l) { change(l.Trade); Refresh(); } };
        remove.Click += (_, _) => { delete(Grid.SelectedItems.Cast<TradeLine>().Select(l => l.Trade).ToList()); Refresh(); };
        close.IsCancel = true;
        close.Click += (_, _) => Close();
        var bar = new DockPanel { LastChildFill = false, Margin = new(0, 14, 0, 0), Children = { edit, remove, close } };
        DockPanel.SetDock(bar, Dock.Bottom);
        Content = new DockPanel { Margin = new(20), Children = { bar, Grid } };
        Refresh();
    }
}
