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

    public static decimal? ParseSigned(string text)
    {
        string s = text.Trim();
        bool minus = s.StartsWith('-') || s.StartsWith('−');
        return Parse(minus ? s[1..] : s) is { } v ? (minus ? -v : v) : null;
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

public enum EntryAction { Save, SaveAndNew, Delete }

/// <summary>Creates or edits one entry. New category names can be typed.</summary>
public sealed class EntryWindow : FormWindow
{
    private readonly Ledger _ledger;
    private readonly NewEntry _start;
    private readonly bool _isNew;
    private readonly ComboBox _type = new() { ItemsSource = new[] { L.T("Expense"), L.T("Income"), L.T("Transfer") } }, _category = new() { IsEditable = true }, _sub = new() { IsEditable = true }, _from = new(), _to = new();
    private readonly DatePicker _date = new();
    private readonly TextBox _amount = new(), _note = new();
    private readonly TextBlock _fromLabel, _toLabel;
    private bool _filling = true;

    public EntryAction Action { get; private set; }
    public NewEntry Result { get; private set; }

    public EntryWindow(Window owner, Ledger ledger, NewEntry start, bool isNew, string? explanation = null) : base(owner, isNew ? L.T("New entry") : L.T("Edit entry"), 500)
    {
        (_ledger, _start, _isNew, Result) = (ledger, start, isNew, start);
        if (explanation != null)
        {
            var t = Quiet(explanation);
            t.Margin = new(0, 0, 0, 12);
            Intro.Children.Add(t);
        }
        Row(L.T("Type"), _type);
        Row(L.T("Amount"), _amount);
        Row(L.T("Date"), _date);
        Row(L.T("Category"), _category);
        Row(L.T("Subcategory"), _sub);
        _fromLabel = Row(L.T("From"), _from);
        _toLabel = Row(L.T("To"), _to);
        Row(L.T("Note"), _note);

        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Save"), Dock.Right, (_, _) => Finish(EntryAction.Save)).IsDefault = true;
        if (!isNew) AddButton(L.T("Delete"), Dock.Left, (_, _) => { Action = EntryAction.Delete; DialogResult = true; });
        else if (explanation == null) AddButton(L.T("Save and add another"), Dock.Right, (_, _) => Finish(EntryAction.SaveAndNew));

        var accounts = ledger.Balances(ledger.Last).Keys.Order().ToList();
        _from.ItemsSource = accounts;
        _to.ItemsSource = accounts;
        _type.SelectedIndex = start.From.Length > 0 && start.To.Length > 0 ? 2 : start.To.Length > 0 ? 1 : 0;
        _amount.Text = start.Amount == 0 ? "" : start.Amount.ToString("0.00", CultureInfo.CurrentCulture);
        _date.SelectedDate = start.Date.ToDateTime(TimeOnly.MinValue);
        _from.SelectedItem = start.From;
        _to.SelectedItem = start.To;
        _note.Text = start.Note;
        FillCategories();
        _category.Text = start.Category;
        FillSubcategories();
        _sub.Text = start.Subcategory;
        ShowAccounts();
        _filling = false;

        _type.SelectionChanged += (_, _) => { if (!_filling) TypeChanged(); };
        _category.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (!_filling) CategoryChanged(); }));
        _sub.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (!_filling) SuggestAccount(); }));
        Loaded += (_, _) => { _amount.Focus(); _amount.SelectAll(); };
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
        if (AmountText.Parse(_amount.Text) is not { } amount || amount == 0) return Fail(L.T("Enter an amount, such as 12,50."));
        if (_date.SelectedDate is not { } day) return Fail(L.T("Choose a date."));
        if (category.Length == 0) return Fail(L.T("Choose or type a category."));
        if ((type != 1 && from.Length == 0) || (type != 0 && to.Length == 0)) return Fail(L.T("Choose an account."));
        if (from == to) return Fail(L.T("Choose two different accounts."));
        string time = !_isNew ? _start.Time : _start.Amount == 0 && day.Date == DateTime.Today ? DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) : "";
        Result = _start with { Amount = amount, Date = DateOnly.FromDateTime(day), Time = time, Category = category, Subcategory = _sub.Text.Trim(), From = from, To = to, Note = _note.Text.Trim() };
        return true;
    }
}

/// <summary>Corrects an account's balance, or adds an account when no name is given.</summary>
public sealed class BalanceWindow : FormWindow
{
    private readonly TextBox _name = new(), _balance = new() { ToolTip = L.T("Put a minus in front if it is below zero") };

    public string Account { get; private set; } = "";
    public decimal Balance { get; private set; }

    public BalanceWindow(Window owner, Ledger ledger, string? account) : base(owner, account == null ? L.T("Add account") : L.T("Correct balance"), 460)
    {
        var balances = ledger.Balances(DateOnly.MaxValue);
        var text = Quiet(account == null ? L.T("The balance now becomes the account's opening balance.")
            : L.T("First enter any missing transactions. Then type the real balance, for example from your bank. The difference goes into the account's opening balance, so it does not count as income or an expense. Earlier balances change by the same amount."));
        text.Margin = new(0, 0, 0, 12);
        Intro.Children.Add(text);
        if (account == null) Row(L.T("Name"), _name);
        else
        {
            Row(L.T("Account"), Quiet(account));
            Row(L.T("In the app"), Quiet(Money.Full(balances[account])));
        }
        Row(account == null ? L.T("Balance now") : L.T("Real balance"), _balance);
        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Save"), Dock.Right, (_, _) =>
        {
            string name = account ?? _name.Text.Trim();
            if (name.Length == 0) { Fail(L.T("Enter a name.")); return; }
            if (account == null && balances.ContainsKey(name)) { Fail(L.T("That account already exists.")); return; }
            if (AmountText.ParseSigned(_balance.Text) is not { } value) { Fail(L.T("Enter the balance as a number, such as 12,50 or -12,50.")); return; }
            (Account, Balance) = (name, value);
            DialogResult = true;
        }).IsDefault = true;
        Loaded += (_, _) => (account == null ? _name : _balance).Focus();
    }
}
