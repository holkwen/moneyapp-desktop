using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace MoneyAppDesktop;

/// <summary>The fields for the schedule of a recurring payment, as rows of the entry window.</summary>
public sealed class RepeatFields
{
    private static readonly (string Unit, bool Last)[] Kinds = [(Rule.Week, false), (Rule.Month, false), (Rule.Month, true), (Rule.Year, false)];
    private static readonly string[] Shifts = [Rule.Next, Rule.Previous, Rule.Keep];
    public ComboBox Kind { get; } = new();
    public TextBox Every { get; } = new() { Text = "1", MaxLength = 2 };
    public ComboBox Shift { get; } = new() { ItemsSource = new[] { L.T("Next working day"), L.T("Previous working day"), L.T("Keep the date") }, SelectedIndex = 0 };
    public DatePicker End { get; } = new();
    public CheckBox Ask { get; } = new() { Content = L.T("Ask me first") };
    public CheckBox Owed { get; } = new() { Content = L.T("Pay all that is owed") };
    public TextBlock Hint { get; }
    private readonly TextBlock _everyLabel, _shiftLabel, _endLabel;
    private readonly bool _always;
    private bool _shiftChosen, _income, _transfer, _filling;
    public event Action? Changed;

    /// <summary>With a rule, it is that one being changed, and "Does not repeat" is not offered.</summary>
    public RepeatFields(Func<string, FrameworkElement, TextBlock> row, TextBlock hint, Rule? rule, bool preset)
    {
        (Hint, _always) = (hint, rule != null);
        string[] names = [L.T("Weekly"), L.T("Monthly"), L.T("Monthly, last working day"), L.T("Yearly")];
        Kind.ItemsSource = _always ? names : names.Prepend(L.T("Does not repeat")).ToArray();
        row(L.T("Repeats"), Kind);
        _everyLabel = row(L.T("Interval"), Every);
        _shiftLabel = row(L.T("On days off"), Shift);
        _endLabel = row(L.T("Until (optional)"), End);
        row("", Owed);
        row("", Ask);
        row("", Hint);
        Kind.SelectedIndex = preset ? 2 : 0;
        if (rule != null)
        {
            Kind.SelectedIndex = Array.IndexOf(Kinds, (rule.Unit, rule.Last));
            (Every.Text, End.SelectedDate, Ask.IsChecked) = (rule.Every.ToString(), rule.End?.ToDateTime(TimeOnly.MinValue), rule.Ask && !rule.Owed);
            Owed.IsChecked = rule.Owed;
            if (!rule.Last) (Shift.SelectedIndex, _shiftChosen) = (Array.IndexOf(Shifts, rule.Shift), true);
        }
        Kind.SelectionChanged += (_, _) => { Show(); Changed?.Invoke(); };
        Every.TextChanged += (_, _) => Changed?.Invoke();
        Shift.SelectionChanged += (_, _) => { if (_filling) return; _shiftChosen = true; Changed?.Invoke(); };
        End.SelectedDateChanged += (_, _) => Changed?.Invoke();
        Ask.Click += (_, _) => Changed?.Invoke();
        Owed.Click += (_, _) => { Show(); Changed?.Invoke(); };
        Show();
    }

    public bool On => _always || Kind.SelectedIndex > 0;
    /// <summary>It pays all that the second account owes. The amount is worked out each time, and always confirmed.</summary>
    public bool Settles => On && _transfer && Owed.IsChecked == true;
    private (string Unit, bool Last) Chosen => Kinds[Kind.SelectedIndex - (_always ? 0 : 1)];

    /// <summary>Salaries tend to come early, other payments late, unless the user chose something.</summary>
    public void Use(bool income, bool transfer)
    {
        (_income, _transfer) = (income, transfer);
        Owed.Visibility = On && transfer ? Visibility.Visible : Visibility.Collapsed;
        Ask.Visibility = On && !Settles ? Visibility.Visible : Visibility.Collapsed;
        if (_shiftChosen) return;
        _filling = true;
        Shift.SelectedIndex = income ? 1 : 0;
        _filling = false;
    }

    private void Show()
    {
        void Set(bool visible, params FrameworkElement[] all) { foreach (var x in all) x.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; }
        Set(On, Every, _everyLabel, End, _endLabel, Hint);
        Set(On && !Chosen.Last, Shift, _shiftLabel);
        Use(_income, _transfer);
    }

    /// <summary>What was typed, or what is wrong with it. The rule still has no amount, category and accounts.</summary>
    public (Rule? Rule, string Problem) Read(DateOnly? start, bool existing, Rule? old)
    {
        if (!int.TryParse(Every.Text.Trim(), out int every) || every is < 1 or > 99) return (null, L.T("Enter an interval from 1 to 99"));
        if (start is not { } day) return (null, L.T("Choose a date."));
        DateOnly? end = End.SelectedDate is { } e ? DateOnly.FromDateTime(e) : null;
        if (end < day) return (null, L.T("The last date is before the first one"));
        if (!existing && old == null && day < DateOnly.FromDateTime(DateTime.Today).AddDays(-366)) return (null, L.T("The first date can be at most a year ago"));
        var (unit, last) = Chosen;
        return (new(day, every, unit, last, last ? Rule.Previous : Shifts[Shift.SelectedIndex], day, end, Ask.IsChecked == true || Settles, old?.Paused ?? false, 0, "", "", "", "", "", Settles), "");
    }
}

/// <summary>Lists what has to be confirmed, all recurring payments, and what comes next. Every change is saved at once by the main window.</summary>
public sealed class RecurringWindow : Window
{
    private sealed record Line(string Name, string About, string Schedule, string Next, decimal Amount, string Account, Payment? Payment, string Key, string After = "");
    private readonly MainWindow _main;
    private readonly DataGrid _confirm, _rules, _soon;
    private readonly FrameworkElement _confirmPart;
    private readonly TextBlock _empty;
    private readonly StackPanel _low = new() { Margin = new(0, 0, 0, 8) };
    private readonly Button _pause;

    public RecurringWindow(MainWindow main)
    {
        _main = main;
        (Owner, Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation, ShowInTaskbar, FontFamily, FontSize) =
            (main, L.T("Recurring payments"), 1000, 760, 760, 480, WindowStartupLocation.CenterOwner, false, main.FontFamily, main.FontSize);
        SetResourceReference(BackgroundProperty, "Viz.Page");
        Style Find(string name) => (Style)main.FindResource(name);
        DataGrid Grid(Action<Line> open, params (string Header, string Path, double Width)[] columns)
        {
            var grid = new DataGrid { Style = Find("Table"), SelectionMode = DataGridSelectionMode.Single };
            foreach (var (header, path, width) in columns)
            {
                var column = new DataGridTextColumn { Header = header, Binding = new Binding(path) { StringFormat = path == nameof(Line.Amount) ? "N2" : null }, Width = width > 0 ? new(width) : new(1, DataGridLengthUnitType.Star), ElementStyle = Find(path == nameof(Line.Amount) ? "Num" : "Cell") };
                if (path == nameof(Line.Amount)) column.HeaderStyle = Find("NumHeader");
                grid.Columns.Add(column);
            }
            grid.MouseDoubleClick += (_, e) => { if (ItemsControl.ContainerFromElement(grid, (DependencyObject)e.OriginalSource) is DataGridRow { Item: Line line }) open(line); };
            grid.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && grid.SelectedItem is Line line) { e.Handled = true; open(line); } };
            return grid;
        }
        Button Make(string text, Action run)
        {
            var b = new Button { Content = text, MinWidth = 90, Margin = new(0, 0, 8, 0) };
            b.Click += (_, _) => run();
            return b;
        }
        Border Card(string title, UIElement content, params Button[] buttons)
        {
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 8, 0, 0) };
            foreach (var b in buttons) bar.Children.Add(b);
            var heading = new TextBlock { Text = title, Style = Find("Heading"), Margin = new(0, 0, 0, 6) };
            DockPanel.SetDock(heading, Dock.Top);
            DockPanel.SetDock(bar, Dock.Bottom);
            return new Border { Style = Find("Card"), Child = new DockPanel { Children = { heading, bar, content } } };
        }

        _confirm = Grid(Confirm, (L.T("Date"), nameof(Line.Next), 120), (L.T("Category"), nameof(Line.Name), 0), (L.T("Amount"), nameof(Line.Amount), 110), (L.T("Account"), nameof(Line.Account), 0), (L.T("Note"), nameof(Line.About), 0));
        _rules = Grid(Edit, (L.T("Category"), nameof(Line.Name), 0), (L.T("Repeats"), nameof(Line.Schedule), 230), (L.T("Next"), nameof(Line.Next), 120), (L.T("Amount"), nameof(Line.Amount), 100), (L.T("Account"), nameof(Line.Account), 0), (L.T("Note"), nameof(Line.About), 0));
        _soon = Grid(_ => { }, (L.T("Date"), nameof(Line.Next), 120), (L.T("Category"), nameof(Line.Name), 0), (L.T("Amount"), nameof(Line.Amount), 110), (L.T("Account"), nameof(Line.Account), 0), (L.T("Balance after"), nameof(Line.After), 210), (L.T("Note"), nameof(Line.About), 0));
        _confirm.MaxHeight = 160;
        _empty = new TextBlock { Style = Find("Quiet"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top, Text = L.T("There are none yet. Rent, salary, subscriptions and savings can be entered once and then added by the app.") };
        _pause = Make(L.T("Pause"), () => With(_rules, l => _main.PauseRule(l.Key)));
        _rules.SelectionChanged += (_, _) => ShowPause();

        _confirmPart = Card(L.T("To confirm"), _confirm, Make(L.T("Confirm…"), () => With(_confirm, Confirm)), Make(L.T("Skip"), () => With(_confirm, l => _main.SkipPayment(l.Payment!, this))));
        var rules = Card(L.T("Recurring payments"), new Grid { Children = { _rules, _empty } }, Make(L.T("New…"), () => { _main.NewRule(this); Fill(); }), Make(L.T("Edit…"), () => With(_rules, Edit)), _pause, Make(L.T("Delete"), () => With(_rules, l => _main.DeleteRule(l.Key, this))));
        var note = new TextBlock { Text = L.T("With the balance after each payment. Everyday spending is not included. On the same day, money goes out before it comes in."), Style = Find("Quiet"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
        DockPanel.SetDock(note, Dock.Bottom);
        var low = new ScrollViewer { Content = _low, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(low, Dock.Top);
        var soon = Card(L.T("Next 31 days"), new DockPanel { Children = { note, low, _soon } });
        var close = new Button { Content = L.T("Close"), IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(6) };
        var all = new Grid { Margin = new(10) };
        foreach (var (part, height) in new (FrameworkElement, GridLength)[] { (_confirmPart, GridLength.Auto), (rules, new(1, GridUnitType.Star)), (soon, new(1, GridUnitType.Star)), (close, GridLength.Auto) })
        {
            System.Windows.Controls.Grid.SetRow(part, all.RowDefinitions.Count);
            all.RowDefinitions.Add(new() { Height = height });
            all.Children.Add(part);
        }
        Content = all;
        Fill();
    }

    private void Confirm(Line line) { _main.ConfirmPayment(line.Payment!, this); Fill(); }
    private void Edit(Line line) { _main.EditRule(line.Key, this); Fill(); }

    private void With(DataGrid grid, Action<Line> run)
    {
        if (grid.SelectedItem is not Line line) { MessageBox.Show(this, L.T("Select a payment in the list first."), Title); return; }
        run(line);
        Fill();
    }

    private void ShowPause() => _pause.Content = _rules.SelectedItem is Line l && _main.Data.Rules.TryGetValue(l.Key, out var r) && r.Paused ? L.T("Resume") : L.T("Pause");

    private void Fill()
    {
        var ledger = _main.Data;
        var today = DateOnly.FromDateTime(DateTime.Today);
        string? key = (_rules.SelectedItem as Line)?.Key;
        Line Of(string k, Rule r, string next, Payment? p) => new(
            string.Join(" / ", new[] { ledger.Categories.Show(r.Category), ledger.Categories.Show(r.Category, r.Subcategory) }.Where(x => x.Length > 0)), r.Note, Recurring.Describe(r), next,
            r.From.Length > 0 && r.To.Length == 0 ? -r.Amount : r.Amount, r.From.Length > 0 && r.To.Length > 0 ? $"{r.From} → {r.To}" : r.From + r.To, p, k);
        string Next(Rule r) => r.Paused ? L.T("Paused") : Recurring.Next(r, today, ledger.Main) is [var d, ..] ? d.ToString("d") : L.T("No more payments");
        var open = Recurring.ToConfirm(ledger, today).Select(p => Of(p.Key, p.Rule, p.Date.ToString("d"), p)).ToList();
        _confirm.ItemsSource = open;
        _confirm.SelectedIndex = open.Count > 0 ? 0 : -1;
        _confirmPart.Visibility = open.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var rules = ledger.Rules.Select(r => Of(r.Key, r.Value.Owed ? r.Value with { Amount = Recurring.Owed(ledger, r.Value.To, today) } : r.Value, Next(r.Value), null)).OrderBy(l => l.Name, StringComparer.CurrentCulture).ToList();
        _rules.ItemsSource = rules;
        _rules.SelectedItem = rules.FirstOrDefault(l => l.Key == key);
        _empty.Visibility = rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _rules.Visibility = rules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShowOutlook(ledger, Outlook.Of(ledger, today));
        ShowPause();
    }

    private void ShowOutlook(Ledger ledger, Outlook outlook)
    {
        string In(string account, decimal amount) => Money.In(amount, ledger.Rates.Of(account));
        string Name(Move m) => string.Join(" / ", new[] { m.Category, m.Subcategory }.Where(x => x.Length > 0));
        _soon.ItemsSource = outlook.Moves.Select(m => new Line(Name(m), m.Note, "", m.Open ? L.T("To confirm") : m.Date.ToString("d"), m.From.Length > 0 && m.To.Length == 0 ? -m.Amount : m.Amount,
            m.From.Length > 0 && m.To.Length > 0 ? $"{m.From} → {m.To}" : m.From + m.To, null, "",
            string.Join(" → ", new[] { m.FromAfter is { } from ? In(m.From, from) : "", m.ToAfter is { } to ? In(m.To, to) : "" }.Where(x => x.Length > 0)))).ToList();
        _low.Children.Clear();
        if (outlook.Accounts.Count > 0) _low.Children.Add(new TextBlock { Text = L.T("Lowest balance in the next 31 days"), FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 2) });
        foreach (var a in outlook.Accounts)
        {
            var amount = new System.Windows.Documents.Run((a.About ? "≈ " : "") + In(a.Account, a.Lowest)) { FontWeight = FontWeights.SemiBold };
            if (a.Lowest < 0) amount.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Viz.Bad");
            string when = a.After is { } m ? L.F("{0}, after {1}", m.Date.ToString("d"), Name(m)) : L.T("Not below today's balance");
            _low.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Inlines = { new System.Windows.Documents.Run(a.Account + ": "), amount, new System.Windows.Documents.Run("   ·   " + when) } });
        }
    }
}
