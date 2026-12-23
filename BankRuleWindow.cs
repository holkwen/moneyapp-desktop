using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MoneyAppDesktop;

/// <summary>Asks which of the app's accounts an export belongs to.</summary>
public sealed class BankAccountWindow : FormWindow
{
    private readonly ComboBox _account = new();
    public string Account => (string)_account.SelectedItem;

    public BankAccountWindow(Window owner, string file, IReadOnlyList<string> accounts, string guess) : base(owner, L.T("Which account?"), 460)
    {
        (_account.ItemsSource, _account.SelectedItem) = (accounts, guess);
        Intro.Children.Add(Quiet(L.F("Few of your entries match {0}, so the app cannot tell which account it belongs to.", file)));
        Row(L.T("Account"), _account);
        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Continue"), Dock.Right, (_, _) => DialogResult = true).IsDefault = true;
    }
}

/// <summary>Shows what the app thinks the columns of an export mean, and what comes out of it, so that the user can correct it.</summary>
public sealed class BankRuleWindow : FormWindow
{
    private sealed record Choice(string Column, string Text) { public override string ToString() => Text; }
    private sealed record PreviewRow(string Day, decimal Amount, string Payee, string Purpose);
    private const string None = "", TwoColumns = "\n";

    private readonly BankTable _table;
    private readonly Ledger _ledger;
    private readonly string _path;
    private readonly BankRule _start;
    private readonly List<DateStyle> _styles;
    private readonly ComboBox _account = new(), _date = new(), _amount = new(), _moneyOut = new(), _moneyIn = new(), _payee = new(), _purpose = new(),
        _bought = new(), _balance = new(), _direction = new(), _outWord = new(), _style = new(), _point = new() { ItemsSource = new[] { "1.234,56", "1,234.56" } };
    private readonly CheckBox _reversed = new() { Content = L.T("Payments are positive numbers in this file") }, _cents = new() { Content = L.T("Amounts are in cents") }, _card = new() { Content = L.T("This is a credit card") };
    private readonly TextBox _name = new(), _fee = new(), _cashback = new();
    private readonly TextBlock _summary;
    private readonly DataGrid _preview;
    private readonly List<UIElement> _more = [], _one = [], _two = [], _words = [];
    private bool _filling = true, _all, _accountChosen;
    private BankFile? _file;

    public BankRule Rule { get; private set; }
    public string Account => _account.SelectedItem as string ?? "";

    /// <param name="account">The account if it is already known, otherwise empty.</param>
    /// <param name="suggest">Asks the language model; null if that is turned off.</param>
    public BankRuleWindow(Window owner, string path, BankRule rule, BankTable table, Ledger ledger, string account, bool isNew, Func<BankTable, BankRule, CancellationToken, Task<BankRule>>? suggest = null)
        : base(owner, isNew ? L.T("New kind of bank file") : L.T("Columns of this bank file"), 860)
    {
        (_path, _table, _ledger, _start, Rule) = (path, table, ledger, rule, rule);
        _accountChosen = account.Length > 0;
        _styles = [.. DateStyle.All];
        if (!_styles.Any(s => s.Formats.SequenceEqual(rule.Dates))) _styles.Insert(0, new(L.T("as before"), rule.Dates, ' '));

        Intro.Children.Add(Quiet($"{Path.GetFileName(path)}: " + (isNew ? L.T("the app does not know this bank yet and has guessed what the columns mean. Please compare the bookings below with the file, and correct what is wrong. The app remembers it for the next file.")
            : L.T("choose what the columns mean. The app uses this for all files with the same columns."))));
        Intro.Margin = new(0, 0, 0, 8);

        foreach (var box in new[] { _date, _amount, _moneyOut, _moneyIn, _payee, _purpose, _bought, _balance, _direction }) box.ItemsSource = Choices(box);
        _account.ItemsSource = ledger.Balances(ledger.Last).Keys.Order().ToList();
        _style.ItemsSource = _styles.Select(s => s.Text).ToList();
        void Put(string label, FrameworkElement field, List<UIElement>? group = null)
        {
            var text = Row(label, field);
            group?.AddRange([text, field]);
        }
        Put(L.T("Account"), _account);
        Put(L.T("Date"), _date);
        Put(L.T("Amount"), _amount);
        Put(L.T("Money out"), _moneyOut, _two);
        Put(L.T("Money in"), _moneyIn, _two);
        Put("", _reversed, _one);
        Put(L.T("Payee"), _payee);
        Put(L.T("Purpose"), _purpose);
        Put(L.T("Name"), _name, _more);
        // two fields side by side, so the window fits on small screens
        void Pair(string label, FrameworkElement left, string middle, FrameworkElement right, List<UIElement>? onlyRight = null)
        {
            var grid = new Grid { ColumnDefinitions = { new(), new() { Width = new(110) }, new() } };
            var text = Quiet(middle);
            (text.VerticalAlignment, text.Margin) = (VerticalAlignment.Center, new(16, 0, 0, 0));
            Grid.SetColumn(text, 1);
            Grid.SetColumn(right, 2);
            foreach (var x in new[] { left, text, right }) grid.Children.Add(x);
            onlyRight?.AddRange([text, right]);
            Put(label, grid, _more);
        }
        Pair(L.T("Dates look like"), _style, L.T("Numbers"), _point);
        Pair(L.T("Purchase day"), _bought, L.T("Balance"), _balance);
        Pair(L.T("In or out"), _direction, L.T("Out is called"), _outWord, _words);
        Pair(L.T("Fee abroad, %"), _fee, L.T("Cashback, %"), _cashback);
        Pair("", _card, "", _cents);

        _preview = new DataGrid { Style = (Style)owner.FindResource("Table"), Height = 190, RowHeight = 24, CanUserSortColumns = false };
        void Column(string header, string property, double width, string style, string? format = null, DataGridLengthUnitType unit = DataGridLengthUnitType.Pixel) => _preview.Columns.Add(new DataGridTextColumn
        {
            Header = header, Width = new(width, unit), ElementStyle = (Style)owner.FindResource(style), Binding = new Binding(property) { StringFormat = format, ConverterCulture = CultureInfo.CurrentCulture },
        });
        Column(L.T("Date"), nameof(PreviewRow.Day), 110, "Cell");
        Column(L.T("Amount"), nameof(PreviewRow.Amount), 100, "Num", "N2");
        Column(L.T("Payee"), nameof(PreviewRow.Payee), 1, "Cell", unit: DataGridLengthUnitType.Star);
        Column(L.T("Purpose"), nameof(PreviewRow.Purpose), 1.3, "Cell", unit: DataGridLengthUnitType.Star);
        _summary = Quiet("");
        Put(L.T("Result"), _summary);
        Put(L.T("Bookings"), _preview);

        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(isNew ? L.T("Read the file") : L.T("Save"), Dock.Right, (_, _) => Save()).IsDefault = true;
        var more = AddButton(L.T("More options"), Dock.Left, null);
        more.IsCancel = false;
        void ShowAll(bool all)
        {
            (_all, more.Content) = (all, all ? L.T("Fewer options") : L.T("More options"));
            ShowRows();
        }
        more.Click += (_, _) => ShowAll(!_all);
        if (suggest != null) AddSuggest(suggest);

        // the buttons and what is wrong stay visible while the rest scrolls
        var all = (StackPanel)Content;
        all.Children.Remove(Buttons);
        var problem = all.Children[^1];
        all.Children.Remove(problem);
        Content = null;
        (all.Margin, MaxHeight) = (new(0, 0, 8, 0), SystemParameters.WorkArea.Height);
        DockPanel.SetDock(Buttons, Dock.Bottom);
        DockPanel.SetDock(problem, Dock.Bottom);
        Content = new DockPanel { Margin = new(20, 20, 12, 20), Children = { Buttons, problem, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = all } } };

        Show(rule);
        _name.Text = rule.Name;
        if (_accountChosen) _account.SelectedItem = account;
        foreach (var box in new[] { _date, _amount, _moneyOut, _moneyIn, _direction }) box.SelectionChanged += (_, _) => Changed(true);
        foreach (var box in new[] { _payee, _purpose, _bought, _balance, _outWord, _style, _point }) box.SelectionChanged += (_, _) => Changed(false);
        _account.SelectionChanged += (_, _) =>
        {
            if (_filling) return;
            _accountChosen = true;
            Read();
        };
        foreach (var check in new[] { _reversed, _cents, _card }) check.Click += (_, _) => Changed(false);
        foreach (var text in new[] { _fee, _cashback, _name }) text.TextChanged += (_, _) => Changed(false);
        _filling = false;
        Read();
        ShowAll(_file is not { Bookings.Count: > 0 });
    }

    /// <summary>The columns with an example of what is in them.</summary>
    private List<Choice> Choices(ComboBox box)
    {
        var list = new List<Choice>();
        if (box != _date && box != _amount) list.Add(new(None, "–"));
        foreach (string c in _table.Columns.Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string example = _table.Rows.Select(r => _table.Cell(r, c)).FirstOrDefault(x => x.Length > 0) ?? "";
            list.Add(new(c, example.Length == 0 ? $"{c}   ({L.T("empty")})" : $"{c}   ({(example.Length > 40 ? example[..40] + "…" : example)})"));
        }
        if (box == _amount) list.Add(new(TwoColumns, L.T("Separate columns for money out and money in")));
        return list;
    }

    private static string Picked(ComboBox box) => (box.SelectedItem as Choice)?.Column ?? None;

    private void Pick(ComboBox box, string[] names)
    {
        string name = _table.Find(names) is >= 0 and var i ? _table.Columns[i] : None;
        box.SelectedItem = ((List<Choice>)box.ItemsSource).FirstOrDefault(c => c.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Puts a rule into the fields.</summary>
    private void Show(BankRule rule)
    {
        bool was = _filling;
        _filling = true;
        var c = rule.Columns;
        foreach (var (box, names) in new[] { (_date, c.Date), (_amount, c.Amount), (_moneyOut, c.MoneyOut), (_moneyIn, c.MoneyIn), (_payee, c.Payee), (_purpose, c.Purpose), (_bought, c.Bought), (_balance, c.Balance), (_direction, c.Direction) }) Pick(box, names);
        if (c.Amount.Length == 0 && c.MoneyOut.Length > 0) _amount.SelectedItem = ((List<Choice>)_amount.ItemsSource)[^1];
        ShowFormats(rule);
        (_cents.IsChecked, _card.IsChecked) = (rule.Cents, rule.Card);
        (_fee.Text, _cashback.Text) = (rule.ForeignFee.ToString("0.##"), rule.Cashback.ToString("0.##"));
        _filling = was;
    }

    private void ShowFormats(BankRule rule)
    {
        _style.SelectedIndex = Math.Max(0, _styles.FindIndex(s => s.Formats.SequenceEqual(rule.Dates)));
        _point.SelectedIndex = rule.Decimal == "," ? 0 : 1;
        _reversed.IsChecked = rule.Reversed;
        _outWord.ItemsSource = Picked(_direction) is { Length: > 0 } d ? _table.Rows.Select(r => _table.Cell(r, d)).Where(x => x.Length > 0).Distinct().Take(20).ToList() : [];
        _outWord.SelectedItem = rule.OutWords.FirstOrDefault();
    }

    /// <param name="otherContents">Another column was chosen, which may write days and numbers differently.</param>
    private void Changed(bool otherContents)
    {
        if (_filling) return;
        if (otherContents && Build() is { HasAmount: true, Columns.Date.Length: > 0 } rule)
        {
            _filling = true;
            ShowFormats(BankGuess.WithFormats(rule, _table));
            _filling = false;
        }
        Read();
        ShowRows();
    }

    private void ShowRows()
    {
        static void Set(List<UIElement> rows, bool visible) => rows.ForEach(r => r.Visibility = visible ? Visibility.Visible : Visibility.Collapsed);
        Set(_more, _all);
        Set(_two, Picked(_amount) == TwoColumns);
        Set(_one, Picked(_amount) != TwoColumns);
        Set(_words, Picked(_direction).Length > 0);
    }

    private static decimal? Percent(TextBox box) => box.Text.Trim().Length == 0 ? 0 : BankReader.Plain(box.Text.Contains(',') ? "," : ".", box.Text) is >= 0 and <= 10 and var p ? p : null;

    private BankRule Build()
    {
        // what the user did not touch stays as it was, including several names for one column
        string[] Names(ComboBox box, string[] before)
        {
            string now = Picked(box);
            return _table.Find(before) is >= 0 and var i && _table.Columns[i].Equals(now, StringComparison.OrdinalIgnoreCase) ? before : now.Length == 0 ? [] : [now];
        }
        var c = _start.Columns;
        bool two = Picked(_amount) == TwoColumns;
        var columns = c with
        {
            Date = Names(_date, c.Date), Amount = two ? [] : Names(_amount, c.Amount), MoneyOut = two ? Names(_moneyOut, c.MoneyOut) : [], MoneyIn = two ? Names(_moneyIn, c.MoneyIn) : [],
            Payee = Names(_payee, c.Payee), Purpose = Names(_purpose, c.Purpose), Bought = Names(_bought, c.Bought), Balance = Names(_balance, c.Balance), Direction = Names(_direction, c.Direction),
        };
        bool sameText = columns.Payee.SequenceEqual(c.Payee) && columns.Purpose.SequenceEqual(c.Purpose);
        if (!columns.Payee.SequenceEqual(c.Payee)) columns = columns with { Payer = [] };
        return _start with
        {
            Name = _name.Text.Trim(), Columns = columns, Dates = _styles[Math.Max(0, _style.SelectedIndex)].Formats, Decimal = _point.SelectedIndex == 1 ? "." : ",",
            Recognize = _start.Recognize.Length > 0 || _start.WithoutHeader > 0 ? _start.Recognize : _table.Columns.Where(x => x.Length > 0).Distinct().ToArray(),
            OutWords = _outWord.SelectedItem is string word && columns.Direction.Length > 0 ? [word] : [],
            Reversed = !two && _reversed.IsChecked == true, Cents = _cents.IsChecked == true, Card = _card.IsChecked == true, ForeignFee = Percent(_fee) ?? 0, Cashback = Percent(_cashback) ?? 0,
            // a pattern that finds the payee would override the column chosen now
            Patterns = sameText ? _start.Patterns : _start.Patterns.Where(p => !p.Contains("(?<payee>")).ToArray(),
        };
    }

    /// <summary>Reads the whole file as chosen, and shows what comes out.</summary>
    private void Read()
    {
        ClearProblem();
        Rule = Build();
        _file = null;
        _preview.ItemsSource = null;
        if (Rule.Columns.Date.Length == 0 || !Rule.HasAmount) { _summary.Text = L.T("Choose the columns for the date and the amount."); return; }
        try { _file = BankReader.Read(Rule, _table); }
        catch (InvalidDataException ex) { _summary.Text = ex.Message; return; }

        var found = _file.Bookings;
        static string Long(DateOnly d) => d.ToString("d MMMM yyyy", CultureInfo.InvariantCulture); // with the month as a word, so a mix-up shows
        var say = new List<string>();
        if (found.Count == 0) say.Add(L.T("No line could be read this way."));
        else
        {
            say.Add(L.F("{0:N0} bookings from {1} to {2}. Money in {3:N2}, money out {4:N2}.", found.Count, Long(found.Min(b => b.Date)), Long(found.Max(b => b.Date)), found.Where(b => b.Amount > 0).Sum(b => b.Amount), found.Where(b => b.Amount < 0).Sum(b => -b.Amount)));
            var data = BankImporter.From(_path, _file);
            if (!_accountChosen)
            {
                _filling = true;
                _account.SelectedItem = BankCheck.BestAccount(_ledger, data);
                _filling = false;
            }
            if (Account.Length > 0) say.Add(L.F("{0:N0} match entries in {1}.", BankCheck.Fitting(_ledger, data, Account), Account));
            if (_file.AddsUp == true) say.Add(L.T("The balances fit the amounts."));
            if (_file.AddsUp == false) say.Add(L.T("The balances do not fit the amounts: check the columns, and whether payments are positive numbers."));
            if (BankGuess.Styles(_table, Picked(_date)) is { Count: > 1 } styles && styles.Any(s => s.Order == 'd') && styles.Any(s => s.Order == 'm')) say.Add(L.T("Day and month could also be the other way round: check the dates."));
            if (!Rule.Cents && found.Count >= 10 && found.All(b => b.Amount == Math.Truncate(b.Amount))) say.Add(L.T("No amount has decimals. If they are in cents, tick that under More options."));
        }
        if (_file.LeftOut > 0) say.Add(L.F("{0:N0} lines left out ({1}).", _file.LeftOut, string.Join(", ", Rule.Only.Select(o => $"only {o.Key} {o.Value.Trim('^', '$')}"))));
        if (_file.Skipped > 0) say.Add(L.F("{0:N0} lines could not be read, such as: {1}", _file.Skipped, _file.Unreadable[0].Length > 110 ? _file.Unreadable[0][..110] + "…" : _file.Unreadable[0]));
        _summary.Text = string.Join(" ", say);
        _preview.ItemsSource = found.Take(200).Select(b => new PreviewRow(b.Date.ToString("d MMM yyyy", CultureInfo.InvariantCulture), b.Amount, b.Payee, b.Purpose)).ToList();
    }

    private bool Save()
    {
        Read();
        if (Rule.Columns.Date.Length == 0 || !Rule.HasAmount) return Fail(L.T("Choose the columns for the date and the amount."));
        if (_file is not { Bookings.Count: > 0 } file) return Fail(L.T("No line can be read this way. Check the columns, and how dates and numbers look under More options."));
        if (file.Skipped > file.Bookings.Count) return Fail(L.T("Most lines cannot be read this way. Check the columns, and how dates and numbers look under More options."));
        if (Rule.Columns.Direction.Length > 0 && Rule.OutWords.Length == 0) return Fail(L.T("Choose under More options how the file marks money going out."));
        if (Account.Length == 0) return Fail(L.T("Choose the account."));
        if (Percent(_fee) == null || Percent(_cashback) == null) return Fail(L.T("The percentages must be between 0 and 10."));
        if (Rule.Name.Length == 0) return Fail(L.T("Enter a name under More options."));
        string name = Rule.Name;
        for (int i = 2; BankRules.Own.Any(r => r.Name.Equals(Rule.Name, StringComparison.OrdinalIgnoreCase) && !BankRules.IsForSame(r, Rule)); i++) Rule = Rule with { Name = $"{name} {i}" };
        DialogResult = true;
        return true;
    }

    private void AddSuggest(Func<BankTable, BankRule, CancellationToken, Task<BankRule>> suggest)
    {
        CancellationTokenSource? running = null;
        string ask = L.T("Ask the AI model");
        var button = AddButton(ask, Dock.Left, null);
        button.IsCancel = false;
        button.ToolTip = L.T("The model in LM Studio or Strata on this PC gets the names of the columns and five lines, and suggests what they mean. You see the result before anything is saved.");
        button.Click += async (_, _) =>
        {
            if (running != null) { running.Cancel(); return; }
            using var now = running = new CancellationTokenSource();
            button.Content = L.T("Stop");
            ClearProblem();
            string? problem = null;
            try
            {
                var rule = await suggest(_table, Build(), now.Token);
                now.Token.ThrowIfCancellationRequested();
                Show(rule);
                Read();
                ShowRows();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is AssistantException or InvalidDataException) { problem = ex.Message; }
            running = null;
            button.Content = ask;
            if (problem != null) Fail(problem);
        };
        Closed += (_, _) => running?.Cancel();
    }
}
