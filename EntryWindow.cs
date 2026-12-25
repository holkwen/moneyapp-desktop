using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MoneyAppDesktop;

public static partial class AmountText
{
    [GeneratedRegex(@"^(\d+)(?:[.,](\d{1,2}))?$")] private static partial Regex Plain();
    [GeneratedRegex(@"^(\d{1,3}(?:\.\d{3})+)(?:,(\d{1,2}))?$|^(\d{1,3}(?:,\d{3})+)(?:\.(\d{1,2}))?$")] private static partial Regex Grouped();

    /// <summary>Accepts the same as the phone: 12,50  12.50  1.234,56  $1,234.56. Null if it is not a clear amount.</summary>
    public static decimal? Parse(string text)
    {
        string s = Regex.Replace(text, @"[\s'\p{Sc}]", "");
        var m = Plain().Match(s);
        if (!m.Success) m = Grouped().Match(s);
        if (!m.Success) return null;
        var parts = m.Groups.Cast<Group>().Skip(1).Where(g => g.Success).Select(g => g.Value).ToList();
        string whole = Regex.Replace(parts[0], "[.,]", ""), cents = (parts.Count > 1 ? parts[1] : "").PadRight(2, '0');
        return whole.Length > 12 ? null : decimal.Parse(whole, CultureInfo.InvariantCulture) + decimal.Parse(cents, CultureInfo.InvariantCulture) / 100;
    }

    [GeneratedRegex(@"^(\d+)(?:[.,](\d+))?$|^(\d{1,3}(?:\.\d{3})+),(\d+)$|^(\d{1,3}(?:,\d{3})+)\.(\d+)$|^(\d{1,3}(?:\.\d{3}){2,}|\d{1,3}(?:,\d{3}){2,})$")] private static partial Regex Fine();

    /// <summary>For a currency with that many decimals. With more than two, a single separator is always the decimal one: 1.234 BTC.</summary>
    public static decimal? Parse(string text, int decimals)
    {
        if (decimals == 2) return Parse(text);
        var parts = Fine().Match(Regex.Replace(text, @"[\s'\p{Sc}]", "")).Groups.Cast<Group>().Skip(1).Where(g => g.Success).Select(g => g.Value).ToList();
        if (parts.Count == 0 || parts.Count > 1 && parts[1].Length > decimals) return null;
        string whole = Regex.Replace(parts[0], "[.,]", "");
        if (whole.Length > 16) return null;
        decimal value = decimal.Parse($"{whole}.{(parts.Count > 1 ? parts[1] : "0")}", CultureInfo.InvariantCulture);
        return value * (decimal)Math.Pow(10, decimals) <= CurrencyBook.MaxUnits ? value : null;
    }

    public static decimal? ParseSigned(string text, int decimals = 2)
    {
        string s = text.Trim();
        bool minus = s.StartsWith('-') || s.StartsWith('−');
        return Parse(minus ? s[1..] : s, decimals) is { } v ? (minus ? -v : v) : null;
    }
}

/// <summary>A small form: labels on the left, fields on the right, buttons below.</summary>
public abstract class FormWindow : Window
{
    private readonly Grid _grid = new();
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    protected StackPanel Intro { get; } = new();
    protected DockPanel Buttons { get; } = new() { LastChildFill = false, Margin = new(0, 16, 0, 0) };

    protected FormWindow(Window owner, string title, double width)
    {
        (Owner, Title, Width, SizeToContent, ResizeMode, WindowStartupLocation, ShowInTaskbar, FontFamily, FontSize) =
            (owner, title, width, SizeToContent.Height, ResizeMode.NoResize, WindowStartupLocation.CenterOwner, false, owner.FontFamily, owner.FontSize);
        SetResourceReference(BackgroundProperty, "Viz.Page");
        _problem.SetResourceReference(TextBlock.ForegroundProperty, "Viz.Bad");
        _grid.ColumnDefinitions.Add(new() { Width = new(110) });
        _grid.ColumnDefinitions.Add(new());
        Content = new StackPanel { Margin = new(20), Children = { Intro, _grid, _problem, Buttons } };
    }

    protected TextBlock Row(string label, FrameworkElement field)
    {
        int row = _grid.RowDefinitions.Count;
        _grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var text = Quiet(label);
        field.Margin = new(0, 4, 0, 4);
        Grid.SetRow(text, row);
        Grid.SetRow(field, row);
        Grid.SetColumn(field, 1);
        _grid.Children.Add(text);
        _grid.Children.Add(field);
        return text;
    }

    protected TextBlock Quiet(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Style = (Style)(Owner.Owner ?? Owner).FindResource("Quiet") };

    protected Button AddButton(string text, Dock side, RoutedEventHandler? click)
    {
        var b = new Button { Content = text, MinWidth = 90, Margin = side == Dock.Right ? new(8, 0, 0, 0) : new(0, 0, 8, 0), IsCancel = click == null };
        if (click != null) b.Click += click;
        DockPanel.SetDock(b, side);
        Buttons.Children.Add(b);
        return b;
    }

    protected void ClearProblem() => _problem.Visibility = Visibility.Collapsed;

    protected bool Fail(string problem)
    {
        (_problem.Text, _problem.Visibility) = (problem, Visibility.Visible);
        return false;
    }
}

public enum EntryAction { Save, SaveAndNew, Delete, Skip }

/// <summary>What the form is for: an entry, a new recurring payment, an existing one, or one payment that has to be confirmed.</summary>
public enum EntryUse { Entry, NewRule, Rule, Payment }

/// <summary>Creates or edits one entry. New category names can be typed.</summary>
public sealed class EntryWindow : FormWindow
{
    private readonly Ledger _ledger;
    private readonly NewEntry _start;
    private readonly bool _isNew;
    private readonly ComboBox _type = new() { ItemsSource = new[] { L.T("Expense"), L.T("Income"), L.T("Transfer") } }, _category = new() { IsEditable = true }, _sub = new() { IsEditable = true }, _from = new(), _to = new();
    private readonly DatePicker _date = new();
    private readonly TextBox _amount = new(), _note = new();
    private readonly TextBlock _fromLabel, _toLabel, _amountLabel, _gotLabel, _rateLabel, _worth;
    private readonly TextBox _got = new();
    private readonly RateField _rate = new();
    private readonly (decimal Sent, decimal Got, decimal Value)? _before; // the entry that is being changed
    private readonly string _beforePair = "";
    private string _a = "", _b = "";
    private readonly RepeatFields? _repeat;
    private readonly Rule? _rule;
    private bool _gotTyped;
    private bool _filling = true;

    public EntryAction Action { get; private set; }
    public NewEntry Result { get; private set; }
    /// <summary>The rate the user gave with it, to be saved before the entry.</summary>
    public IReadOnlyList<Edit> Rates { get; private set; } = [];
    /// <summary>The recurring payment, still without amount, category and accounts, and whether the result is an entry, too.</summary>
    public (Rule Rule, bool Entry)? Repeat { get; private set; }

    public EntryWindow(Window owner, Ledger ledger, NewEntry start, bool isNew, string? explanation = null, EntryUse use = EntryUse.Entry, Rule? rule = null) : base(owner,
        use switch { EntryUse.NewRule => L.T("New recurring payment"), EntryUse.Rule => L.T("Edit recurring payment"), EntryUse.Payment => L.T("Confirm payment"), _ => isNew ? L.T("New entry") : L.T("Edit entry") }, 500)
    {
        _rule = rule;
        (_ledger, _start, _isNew, Result) = (ledger, start, isNew, start);
        if (explanation != null)
        {
            var t = Quiet(explanation);
            t.Margin = new(0, 0, 0, 12);
            Intro.Children.Add(t);
        }
        Row(L.T("Type"), _type);
        _amountLabel = Row(L.T("Amount"), _amount);
        Row(use == EntryUse.Rule ? L.T("First date") : L.T("Date"), _date);
        Row(L.T("Category"), _category);
        Row(L.T("Subcategory"), _sub);
        _fromLabel = Row(L.T("From"), _from);
        _toLabel = Row(L.T("To"), _to);
        _gotLabel = Row("", _got);
        _rateLabel = Row(L.T("Exchange rate"), _rate);
        _worth = Quiet("");
        Row("", _worth);
        Row(L.T("Note"), _note);
        if (explanation == null && use != EntryUse.Payment && !start.Opening && !Recurring.IsFromRule(start.Uid)) _repeat = new(Row, Quiet(""), rule, preset: use == EntryUse.NewRule);

        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Save"), Dock.Right, (_, _) => Finish(EntryAction.Save)).IsDefault = true;
        if (!isNew) AddButton(L.T("Delete"), Dock.Left, (_, _) => { Action = EntryAction.Delete; DialogResult = true; });
        else if (use == EntryUse.Payment) AddButton(L.T("Skip"), Dock.Left, (_, _) => { Action = EntryAction.Skip; DialogResult = true; });
        else if (explanation == null && use == EntryUse.Entry) AddButton(L.T("Save and add another"), Dock.Right, (_, _) => Finish(EntryAction.SaveAndNew));

        var accounts = ledger.Balances(ledger.Last).Keys.Order().ToList();
        _from.ItemsSource = accounts;
        _to.ItemsSource = accounts;
        _type.SelectedIndex = start.From.Length > 0 && start.To.Length > 0 ? 2 : start.To.Length > 0 ? 1 : 0;
        _amount.Text = start.Amount == 0 && start.FromAmount is null or 0 && start.ToAmount is null or 0 ? "" : Money.Plain(Sent(start), ledger.Rates.Of(start.From.Length > 0 ? start.From : start.To));
        _date.SelectedDate = start.Date.ToDateTime(TimeOnly.MinValue);
        _from.SelectedItem = start.From;
        _to.SelectedItem = start.To;
        _note.Text = start.Note;
        FillCategories();
        _category.Text = start.Category;
        FillSubcategories();
        _sub.Text = start.Subcategory;
        ShowAccounts();
        (_a, _b) = Sides();
        if (!isNew) (_before, _beforePair) = ((Sent(start), Got(start), start.Amount), $"{_a}|{_b}");
        if (_a != _b && start.Amount != 0) (_got.Text, _gotTyped) = (Money.Plain(Got(start), _b), true);
        _rate.Use(_a, _a == _b ? "" : _b);
        ShowDeal();
        _filling = false;
        ShowRepeat();
        if (_repeat != null) _repeat.Changed += ShowRepeat;

        _amount.TextChanged += (_, _) => ShowDeal();
        _got.TextChanged += (_, _) => { if (_filling) return; _gotTyped = _got.Text.Trim().Length > 0; if (_gotTyped) ForgetRate(); ShowDeal(); };
        _got.LostKeyboardFocus += (_, _) => { if (!_gotTyped) ShowDeal(); };
        _rate.Changed += () => { if (_rate.Typed) _gotTyped = false; ShowDeal(); };
        _date.SelectedDateChanged += (_, _) => { ShowDeal(); ShowRepeat(); };
        _from.SelectionChanged += (_, _) => AccountsChanged();
        _to.SelectionChanged += (_, _) => AccountsChanged();
        _type.SelectionChanged += (_, _) => { if (!_filling) TypeChanged(); };
        _category.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (!_filling) CategoryChanged(); }));
        _sub.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (!_filling) SuggestAccount(); }));
        Loaded += (_, _) => { _amount.Focus(); _amount.SelectAll(); };
    }

    private static decimal Sent(NewEntry e) => (e.From.Length > 0 ? e.FromAmount : e.ToAmount) ?? e.Amount;
    private static decimal Got(NewEntry e) => (e.To.Length > 0 ? e.ToAmount : e.FromAmount) ?? e.Amount;

    /// <summary>The currencies on both sides; the same twice if only one account is involved.</summary>
    private (string, string) Sides()
    {
        string from = _ledger.Rates.Of(_from.SelectedItem as string ?? ""), to = _ledger.Rates.Of(_to.SelectedItem as string ?? "");
        return _type.SelectedIndex switch { 0 => (from, from), 1 => (to, to), _ => (from, to) };
    }

    private void AccountsChanged()
    {
        if (Sides() is var sides && sides != (_a, _b))
        {
            ((_a, _b), _gotTyped) = (sides, false);
            _rate.Use(_a, _a == _b ? "" : _b);
        }
        ShowDeal();
        ShowRepeat();
    }

    /// <summary>A recurring payment of all that is owed has no amount of its own. An entry it starts from does.</summary>
    private bool NoAmount => _repeat is { Settles: true } && (_isNew || _rule != null);

    /// <summary>The dates that follow from the form.</summary>
    private void ShowRepeat()
    {
        if (_repeat == null) return;
        _repeat.Use(income: _type.SelectedIndex == 1, transfer: _type.SelectedIndex == 2);
        _amount.Visibility = _amountLabel.Visibility = NoAmount ? Visibility.Collapsed : Visibility.Visible;
        if (!_repeat.On) return;
        if (_a.Length + _b.Length > 0) { _repeat.Hint.Text = L.F("Recurring payments need accounts in {0}", Money.Code); return; }
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (ReadRepeat().Plan is not { } plan) { _repeat.Hint.Text = ""; return; }
        var next = Recurring.Next(plan.Rule, today, _ledger.Main, 2);
        int past = _rule != null || plan.Rule.Ask ? 0 : Recurring.Due(new Dictionary<string, Rule> { [""] = plan.Rule }, new HashSet<string>(), today, _ledger.Main).Count;
        _repeat.Hint.Text = $"{Recurring.Describe(plan.Rule)}. {(next.Count > 0 ? L.F("Next: {0}", string.Join("; ", next.Select(d => $"{d:ddd} {d:d}"))) : L.T("No more payments"))}."
            + (plan.Rule.Owed && _to.SelectedItem is string { Length: > 0 } card ? " " + L.F("The amount is what {0} owes on that day. You confirm it each time.", card) : "")
            + (past > 0 ? " " + L.F("Entries for past dates, added now: {0}", past) : "");
    }

    private ((Rule Rule, bool Entry)? Plan, string Problem) ReadRepeat()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var (typed, problem) = _repeat!.Read(_date.SelectedDate is { } d ? DateOnly.FromDateTime(d) : null, !_isNew, _rule);
        return typed == null ? (null, problem) : (_rule != null ? (Recurring.Revise(_rule, typed, today), false) : Recurring.Plan(typed, !_isNew, today), "");
    }

    private void ForgetRate()
    {
        _rate.Use("", "");
        _rate.Use(_a, _b);
    }

    private DateOnly Day => _date.SelectedDate is { } d ? DateOnly.FromDateTime(d) : DateOnly.FromDateTime(DateTime.Today);
    private (decimal, decimal, decimal)? Before => _beforePair == $"{_a}|{_b}" ? _before : null;

    private Deal Work() => _ledger.Rates.Work(_a, _b, Day, AmountText.Parse(_amount.Text, _ledger.Rates.Decimals(_a)), _gotTyped, AmountText.Parse(_got.Text, _ledger.Rates.Decimals(_b)), _rate.Typed, _rate.Rate, Before);

    /// <summary>Shows what follows from the field that was changed, without touching that field.</summary>
    private void ShowDeal()
    {
        bool two = _a != _b, others = two || _a.Length > 0, was = _filling;
        _got.Visibility = _gotLabel.Visibility = two ? Visibility.Visible : Visibility.Collapsed;
        _rate.Visibility = _rateLabel.Visibility = _worth.Visibility = others ? Visibility.Visible : Visibility.Collapsed;
        _amountLabel.Text = others ? $"{L.T("Amount")}, {(_a.Length > 0 ? _a : Money.Code)}" : L.T("Amount");
        if (!others) return;
        _gotLabel.Text = L.F("Received, {0}", _b.Length > 0 ? _b : Money.Code);
        decimal? known = _ledger.Rates.Known(_a, _b, Day, Before);
        _rate.Suggest(known, _gotTyped ? null : known);
        var deal = Work();
        _filling = true;
        if (two && !_gotTyped && !_got.IsKeyboardFocused) _got.Text = deal.Got is > 0 and var got ? Money.Plain(got, _b) : "";
        _filling = was;
        if (_gotTyped) _rate.Suggest(known, deal.Rate);
        var last = _ledger.Rates.Rate(_a.Length > 0 ? _a : _b, Day);
        _worth.Text = string.Join(" ", new[]
        {
            deal.Value is { } value && _a.Length > 0 && (!two || _b.Length > 0) ? L.F("Counts as {0}.", Money.Full(value)) : "",
            !_rate.Typed && !_gotTyped && Before == null && last != null ? L.F("Your rate of {0:d}. Change it if it was different.", last.Value.Date) : "",
        }.Where(x => x.Length > 0));
    }

    private IEnumerable<Transaction> Known(int type) => _ledger.Entries.Where(t => type == (t.Kind == Kind.Transfer ? 2 : t.From.Length > 0 ? 0 : 1));

    private static void Fill(ComboBox box, IEnumerable<string> names)
    {
        string text = box.Text;
        box.ItemsSource = names.Where(x => x.Length > 0).Distinct().Order(StringComparer.CurrentCulture).ToList();
        box.Text = text;
    }

    private IEnumerable<(string Category, string Sub)> Offered() => Known(_type.SelectedIndex).Select(t => (t.Category, t.Subcategory)).Distinct()
        .Where(k => !_ledger.Categories.Hidden(k.Category, k.Subcategory)).Union(_ledger.Categories.Defined(_type.SelectedIndex));
    private void FillCategories() => Fill(_category, Offered().Select(k => k.Category));
    private void FillSubcategories() => Fill(_sub, Offered().Where(k => k.Category == _category.Text.Trim()).Select(k => k.Sub));

    private void ShowAccounts()
    {
        int type = _type.SelectedIndex;
        _from.Visibility = _fromLabel.Visibility = type == 1 ? Visibility.Collapsed : Visibility.Visible;
        _to.Visibility = _toLabel.Visibility = type == 0 ? Visibility.Collapsed : Visibility.Visible;
        (_fromLabel.Text, _toLabel.Text) = type == 2 ? (L.T("From"), L.T("To")) : (L.T("Account"), L.T("Account"));
    }

    private void TypeChanged()
    {
        _filling = true;
        // keep the account when switching between expense and income
        if (_type.SelectedIndex == 1 && _to.SelectedItem == null) _to.SelectedItem = _from.SelectedItem;
        if (_type.SelectedIndex == 0 && _from.SelectedItem == null) _from.SelectedItem = _to.SelectedItem;
        var usual = _type.SelectedIndex == 2 ? Known(2).GroupBy(t => (t.Category, t.Subcategory)).MaxBy(g => g.Count())?.First() : null;
        FillCategories();
        if (usual != null || !_category.Items.Contains(_category.Text)) _category.Text = usual?.Category ?? "";
        FillSubcategories();
        if (usual != null || !_sub.Items.Contains(_sub.Text)) _sub.Text = usual?.Subcategory ?? "";
        ShowAccounts();
        _filling = false;
        AccountsChanged();
    }

    private void CategoryChanged()
    {
        _filling = true;
        FillSubcategories();
        if (!_sub.Items.Contains(_sub.Text)) _sub.Text = "";
        _filling = false;
    }

    /// <summary>For new entries: the account used most often for this subcategory lately.</summary>
    private void SuggestAccount()
    {
        if (!_isNew || _start.Amount != 0 || _type.SelectedIndex == 2) return; // a bank booking already knows its account
        var usual = Known(_type.SelectedIndex).Where(t => t.Category == _category.Text.Trim() && t.Subcategory == _sub.Text.Trim() && t.Date >= _ledger.Last.AddDays(-90))
            .GroupBy(t => t.Account).MaxBy(g => g.Count())?.Key;
        if (usual != null) (_type.SelectedIndex == 0 ? _from : _to).SelectedItem = usual;
    }

    private void Finish(EntryAction action)
    {
        if (!Read()) return;
        Action = action;
        DialogResult = true;
    }

    private bool Read()
    {
        int type = _type.SelectedIndex;
        string from = type == 1 ? "" : _from.SelectedItem as string ?? "", to = type == 0 ? "" : _to.SelectedItem as string ?? "", category = _category.Text.Trim();
        var deal = NoAmount ? new(0, 0, 0, null, null) : Work();
        if (!NoAmount && deal.Sent is not > 0) return Fail(L.T("Enter an amount, such as 12,50."));
        if (_date.SelectedDate is not { } day) return Fail(L.T("Choose a date."));
        if (category.Length == 0) return Fail(L.T("Choose or type a category."));
        if ((type != 1 && from.Length == 0) || (type != 0 && to.Length == 0)) return Fail(L.T("Choose an account."));
        if (from == to) return Fail(L.T("Choose two different accounts."));
        if (!NoAmount && deal.Got is not > 0 && (_gotTyped || deal.Rate != null)) return Fail(L.T("Enter the amount received."));
        if (deal.Value is not { } amount || deal.Got is not { } got) return Fail(L.T("Enter the exchange rate."));
        if (amount * 100 > CurrencyBook.MaxUnits || got * (decimal)Math.Pow(10, _ledger.Rates.Decimals(_b)) > CurrencyBook.MaxUnits) return Fail(L.T("Enter an amount, such as 12,50."));
        Repeat = null;
        if (_repeat is { On: true })
        {
            if (_a.Length + _b.Length > 0) return Fail(L.F("Recurring payments need accounts in {0}", Money.Code));
            var (plan, problem) = ReadRepeat();
            if (plan == null) return Fail(problem);
            Repeat = plan;
        }
        Rates = deal.Note is { } note && _ledger.Rates.RateEdit(note.Code, DateOnly.FromDateTime(day), note.Rate) is { } edit ? [edit] : [];
        string time = !_isNew ? _start.Time : _start.Amount == 0 && Repeat is not { Entry: false } && day.Date == DateTime.Today ? DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) : "";
        Result = _start with { Amount = amount, Date = DateOnly.FromDateTime(day), Time = time, Category = category, Subcategory = _sub.Text.Trim(), From = from, To = to, Note = _note.Text.Trim(),
            FromAmount = type != 1 && _a.Length > 0 ? deal.Sent : null, ToAmount = type != 0 && _b.Length > 0 ? got : null };
        return true;
    }
}

/// <summary>Corrects an account's balance, or adds an account when no name is given.</summary>
public sealed class BalanceWindow : FormWindow
{
    private readonly TextBox _name = new(), _balance = new() { ToolTip = L.T("Put a minus in front if it is below zero") };

    public string Account { get; private set; } = "";
    public decimal Balance { get; private set; }
    /// <summary>The currency of a new account and its name; empty for the main one.</summary>
    public string Code { get; private set; } = "";
    public string CodeName => _currency.SelectedIndex == _currency.Items.Count - 1 ? _codeName.Text.Trim() : "";
    public decimal? Rate { get; private set; }

    private sealed record Currency(string Code, string Text) { public override string ToString() => Text; }
    private readonly ComboBox _currency = new();
    private readonly TextBox _code = new() { MaxLength = 10, CharacterCasing = CharacterCasing.Upper }, _codeName = new();
    private readonly RateField _rate = new();

    public BalanceWindow(Window owner, Ledger ledger, string? account) : base(owner, account == null ? L.T("Add account") : L.T("Correct balance"), 460)
    {
        var balances = ledger.Balances(DateOnly.MaxValue);
        var text = Quiet(account == null ? L.T("The balance now becomes the account's opening balance.")
            : L.T("First enter any missing transactions. Then type the real balance, for example from your bank. The difference goes into the account's opening balance, so it does not count as income or an expense. Earlier balances change by the same amount."));
        text.Margin = new(0, 0, 0, 12);
        Intro.Children.Add(text);
        var book = ledger.Rates;
        string NewCode() => (_currency.SelectedIndex == _currency.Items.Count - 1 ? _code.Text.Trim().ToUpperInvariant() : ((Currency)_currency.SelectedItem).Code) is var c && c == Money.Code ? "" : c;
        if (account == null)
        {
            Row(L.T("Name"), _name);
            Row(L.T("Currency"), _currency);
            var own = new[] { (Row(L.T("Short code"), _code), _code), (Row(L.T("Full name"), _codeName), _codeName) };
            var rateLabel = Row(L.T("Exchange rate"), _rate);
            _currency.ItemsSource = NewFileWindow.Currencies.Concat(CurrencyBook.Coins.Keys).Concat(book.Currencies.Keys).Distinct().Where(c => c != Money.Code)
                .Select(c => new Currency(c, book.Title(c))).Prepend(new("", Money.Code)).Append(new("", L.T("Other currency…"))).ToList();
            void Show()
            {
                bool typed = _currency.SelectedIndex == _currency.Items.Count - 1;
                foreach (var (label, box) in own) label.Visibility = box.Visibility = typed ? Visibility.Visible : Visibility.Collapsed;
                string code = NewCode();
                rateLabel.Visibility = _rate.Visibility = code.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (code.Length == 0) return;
                decimal? last = book.Rate(code, DateOnly.MaxValue)?.Rate;
                _rate.Use(code, "");
                _rate.Suggest(last, last);
            }
            _rate.Changed += () => { if (!_rate.Typed) Show(); };
            _currency.SelectedIndex = 0;
            _currency.SelectionChanged += (_, _) => Show();
            _code.TextChanged += (_, _) => Show();
            Show();
        }
        else
        {
            Row(L.T("Account"), Quiet(account));
            Row(L.T("In the app"), Quiet(Money.In(balances[account], book.Of(account))));
        }
        Row(account == null ? L.T("Balance now") : L.T("Real balance"), _balance);
        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Save"), Dock.Right, (_, _) =>
        {
            string name = account ?? _name.Text.Trim();
            if (name.Length == 0) { Fail(L.T("Enter a name.")); return; }
            if (account == null && balances.ContainsKey(name)) { Fail(L.T("That account already exists.")); return; }
            string code = account == null ? NewCode() : book.Of(account);
            if (account == null && _currency.SelectedIndex == _currency.Items.Count - 1 && !Regex.IsMatch(_code.Text.Trim().ToUpperInvariant(), "^[A-Z0-9]{2,10}$")) { Fail(L.T("Enter a short code with 2 to 10 letters or digits.")); return; }
            decimal? rate = code.Length == 0 ? null : account == null && _rate.Typed ? _rate.Rate : book.Rate(code, DateOnly.MaxValue)?.Rate;
            if (account == null && code.Length > 0 && rate == null) { Fail(L.T("Enter the exchange rate.")); return; }
            if (AmountText.ParseSigned(_balance.Text, book.Decimals(code)) is not { } value || Math.Abs(value) * (rate ?? 1) * 100 > CurrencyBook.MaxUnits) { Fail(L.T("Enter the balance as a number, such as 12,50 or -12,50.")); return; }
            (Account, Balance, Code, Rate) = (name, value, code, rate);
            DialogResult = true;
        }).IsDefault = true;
        Loaded += (_, _) => (account == null ? _name : _balance).Focus();
    }
}
