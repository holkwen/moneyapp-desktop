using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace MoneyAppDesktop;

public sealed record Tile(string Label, string Value, string Note, Brush NoteBrush, string? Tip = null);
/// <summary>Tiles side by side, or in two rows if they would get too narrow.</summary>
public sealed class TilePanel : System.Windows.Controls.Primitives.UniformGrid
{
    protected override Size MeasureOverride(Size available)
    {
        int rows = InternalChildren.Count > 0 && available.Width / InternalChildren.Count < 145 ? 2 : 1;
        if (Rows != rows) Rows = rows;
        return base.MeasureOverride(available);
    }
}
/// <summary>Rows that move closer together to fit. In a very low window, the last ones are left out.</summary>
public sealed class BarPanel : Panel
{
    private const double Gap = 4;
    private double _row;

    protected override Size MeasureOverride(Size available)
    {
        double width = 0;
        _row = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new(available.Width, double.PositiveInfinity));
            (width, _row) = (Math.Max(width, child.DesiredSize.Width), Math.Max(_row, child.DesiredSize.Height));
        }
        return new(width, Math.Min(available.Height, InternalChildren.Count * (_row + Gap)));
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (_row == 0) return size;
        int shown = Math.Min(InternalChildren.Count, (int)(size.Height / _row));
        double height = shown == 0 ? 0 : Math.Min(_row + Gap, size.Height / shown);
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Visibility = i < shown ? Visibility.Visible : Visibility.Hidden;
            InternalChildren[i].Arrange(new(0, i < shown ? i * height : 0, size.Width, Math.Max(height, _row)));
        }
        return size;
    }
}
public sealed record BarItem(string Name, string Value, string Tip, GridLength Fill, GridLength Rest)
{
    public string Category { get; init; } = Name;
    public Brush Color { get; init; } = Theme.Get("Expense");
}
public sealed record AccountRow(string Name, decimal Balance, decimal Change)
{
    public string Code { get; init; } = "";
    public decimal Worth { get; init; } // in the main currency
    public string Expected { get; init; } = ""; // at the end of the month, if it will change
    public Geometry? Icon { get; init; }
    public string BalanceText => Code.Length == 0 ? Balance.ToString("N2") : Money.In(Balance, Code);
    public string ChangeText => Code.Length == 0 ? Change.ToString("N2") : Money.In(Change, Code);
}
public sealed record ComingRow(string When, string Name, string Amount, Brush Ink, string Tip);
public sealed record GroupRow(string Name, decimal Amount, decimal Share, int Count, decimal? Earlier);
public sealed record YearRow(string Name, decimal[] Values, decimal Total);

public partial class MainWindow : Window
{
    private sealed record KindItem(Kind? Kind, string Label) { public override string ToString() => Label; }
    private static string AllTypes => L.T("All types");
    private static string AllAccounts => L.T("All accounts");
    private static string AllCategories => L.T("All categories");
    private static string AllSubcategories => L.T("All subcategories");
    private static readonly string LastFile = SettingsFile("lastfile.txt");
    internal static string SettingsFile(string name) => Path.Combine(
        Environment.GetEnvironmentVariable("MONEYAPP_DESKTOP_SETTINGS") // tests must not touch the real settings and copies
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoneyAppDesktop"), name);

    private Ledger? _ledger;
    private string? _path;
    private string? _password; // of the open file
    private ListCollectionView? _view;
    private Func<Transaction, bool> _filter = _ => true;
    private DateOnly? _month; // set by clicking a month in a chart
    private bool _wide;       // the Transactions tab shows entries from outside the selected period
    private bool _busy;       // true while code, not the user, is changing the controls

    public MainWindow()
    {
        L.EnsureInit();
        InitializeComponent();
        FillUiLanguages();
        FillViewBoxes();
        L.Changed += OnUiLanguageUpdated;
        Closed += (_, _) => L.Changed -= OnUiLanguageUpdated;
        RestoreLanguage();
        ConfirmStore = AskToStore;
        Activated += OnReturn;
        FlowChart.MonthClicked += m => ShowTransactions(month: m);
        BalanceChart.MonthClicked += m => ShowTransactions(month: m);
        WorthChart.MonthClicked += m => ShowTransactions(month: m);
        CategoryChart.MonthClicked += m =>
            { if (Categories.SelectedItem is GroupRow c) ShowCategory(c.Name, month: m); };
    }

    private void FillUiLanguages()
    {
        bool was = _busy;
        _busy = true;
        var list = L.Languages.Prepend(new UiLanguage("", L.T("Automatic"))).ToList();
        UiLanguageBox.ItemsSource = list;
        UiLanguageBox.SelectedItem = list.FirstOrDefault(x => x.Code == L.SavedChoice) ?? list[0];
        _busy = was;
    }

    private void FillViewBoxes()
    {
        static void Fill(ComboBox box, params string[] names)
        {
            int index = Math.Max(0, box.SelectedIndex);
            box.ItemsSource = names;
            box.SelectedIndex = index;
        }
        Fill(ChartBox, L.T("Income and expenses by month (refunds deducted)"), L.T("Total balance at month end"));
        Fill(HistoryBox, L.T("Months"), L.T("Year by year"));
    }

    private void OnHistoryChanged(object sender, SelectionChangedEventArgs e)
    {
        bool years = HistoryBox.SelectedIndex == 1; // always every year, so without the period
        MonthsGrid.Visibility = HistoryPeriod.Visibility = years ? Visibility.Collapsed : Visibility.Visible;
        YearsGrid.Visibility = YearsNote.Visibility = years ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnChartChanged(object sender, SelectionChangedEventArgs e)
    {
        bool balance = ChartBox.SelectedIndex == 1;
        FlowChart.Visibility = FlowLegend.Visibility = balance ? Visibility.Collapsed : Visibility.Visible;
        BalanceChart.Visibility = balance ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnUiLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_busy || UiLanguageBox.SelectedItem is not UiLanguage lang) return;
        L.Set(lang.Code);
    }

    private void OnUiLanguageUpdated()
    {
        FillUiLanguages();
        FillViewBoxes();
        RefreshCategoryLanguageBox();
        if (_ledger == null)
        {
            Status.Text = L.T("Open a MoneyApp backup or AndroMoney CSV export, or drop one onto this window.");
            return;
        }
        // the starter categories are shown in the app's language
        if (_language.Length == 0 && _path != null && _password != null && BackupFile.IsBackup(_path) && !ReloadInPlace()) return;
        bool was = _busy;
        _busy = true;
        int flowIndex = FlowBox.SelectedIndex;
        Kind? kind = (KindBox.SelectedItem as KindItem)?.Kind;
        string? account = Choice(AccountBox), category = Choice(CategoryBox), sub = Choice(SubcategoryBox);
        int periodIndex = PeriodBox.SelectedIndex;
        var periods = _ledger.Periods();
        PeriodBox.ItemsSource = periods;
        PeriodBox.SelectedIndex = Math.Clamp(periodIndex, 0, periods.Count - 1);
        FlowBox.ItemsSource = new[] { L.T("Expenses"), L.T("Income"), L.T("Investments") };
        FlowBox.SelectedIndex = Math.Max(0, flowIndex);
        FillKindBox(kind);
        AccountBox.ItemsSource = _ledger.Balances(_ledger.Last).Keys.Order().Prepend(AllAccounts).ToList();
        AccountBox.SelectedItem = account ?? AllAccounts;
        CategoryBox.ItemsSource = _ledger.Entries.Select(t => t.Category).Distinct().Order().Prepend(AllCategories).ToList();
        CategoryBox.SelectedItem = category ?? AllCategories;
        FillSubcategories();
        if (sub != null) SubcategoryBox.SelectedItem = sub;
        _busy = was;
        UpdateStatus();
        ShowDue(0);
        RefreshInvestments(); // and everything else, as the broker data counts there, too
        RefreshBank();
    }

    private void FillKindBox(Kind? selected = null)
    {
        var items = Enum.GetValues<Kind>().Where(k => k != Kind.Opening)
            .Select(k => new KindItem(k, L.T(k.ToString()))).Prepend(new KindItem(null, AllTypes)).ToList();
        KindBox.ItemsSource = items;
        KindBox.SelectedItem = items.FirstOrDefault(i => i.Kind == selected) ?? items[0];
    }

    private void UpdateStatus()
    {
        if (_ledger is not { } ledger) return;
        var currencies = ledger.Currencies;
        Status.Text = $"{_path}   ·   {(ledger.Entries.Count == 0 ? L.T("no transactions yet: click New entry") : L.F("{0:N0} transactions, {1:d} to {2:d}", ledger.Entries.Count, ledger.First, ledger.Last))}"
            + (ledger.Skipped > 0 ? $"   ·   {L.F("{0} unreadable rows skipped", ledger.Skipped)}" : "")
            + (currencies.Count > 1 ? $"   ·   {L.F("Warning: {0} are added together without conversion", string.Join(", ", currencies))}" : "");
    }

    private Period? Selected => PeriodBox.SelectedItem as Period;
    private Flow SelectedFlow => FlowBox.SelectedIndex switch { 1 => Flow.Income, 2 => Flow.Investment, _ => Flow.Expense };

    // ---- files ----

    public void OpenInitial(string? argument)
    {
        if (argument != null) { Load(argument); return; }
        try { if (File.Exists(LastFile) && File.ReadAllText(LastFile) is var p && File.Exists(p)) Load(BackupFile.Newest(p)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* remembering the last file is only a convenience */ }
    }

    public bool Load(string path)
    {
        Ledger ledger;
        DateTime fileTime;
        int added = 0;
        try
        {
            fileTime = File.GetLastWriteTimeUtc(path); // before reading: a later change must count as new
            if (BackupFile.IsBackup(path))
            {
                if (OpenBackup(path) is not { } opened) return false;
                ledger = opened;
                added = AddDue(path, ref ledger, ref fileTime);
            }
            else ledger = CsvImporter.Load(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            string hint = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".gsheet" => "\n\n" + L.T("A .gsheet file is only a link. Open it in the browser and choose File > Download > Comma-separated values."),
                ".db" => "\n\n" + L.T("AndroMoney's .db backups are encrypted. Export to CSV in AndroMoney instead."),
                _ => "",
            };
            MessageBox.Show(this, L.F("Could not open {0}.", Path.GetFileName(path)) + $"\n\n{ex.Message}{hint}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        string? keep = Selected?.Name;
        if (_path != Path.GetFullPath(path)) _undo.Clear();
        (_ledger, _path, _fileTime) = (ledger, Path.GetFullPath(path), fileTime);
        var currencies = ledger.Currencies;
        Money.Use(currencies.Count == 1 ? currencies[0] : "");

        NewFileButton.Visibility = Visibility.Collapsed;
        _busy = true;
        var periods = ledger.Periods();
        PeriodBox.ItemsSource = periods;
        PeriodBox.SelectedItem = periods.FirstOrDefault(p => p.Name == keep) ?? periods[0];
        FlowBox.ItemsSource = new[] { L.T("Expenses"), L.T("Income"), L.T("Investments") };
        FlowBox.SelectedIndex = 0;
        FillKindBox();
        AccountBox.ItemsSource = ledger.Balances(ledger.Last).Keys.Order().Prepend(AllAccounts).ToList();
        CategoryBox.ItemsSource = ledger.Entries.Select(t => t.Category).Distinct().Order().Prepend(AllCategories).ToList();
        ResetFilters();
        _view = new ListCollectionView(ledger.Entries.ToList()) { Filter = o => _filter((Transaction)o) };
        Transactions.ItemsSource = _view;
        _view.SortDescriptions.Add(new SortDescription(nameof(Transaction.When), ListSortDirection.Descending)); // the grid clears it when it gets a new list
        _busy = false;

        UpdateStatus();
        ShowDue(added);
        RefreshInvestments(); // and everything else, as the broker data counts there, too
        RefreshBank();
        return true;
    }

    /// <summary>Tries the remembered password first, then asks. Returns null if the user cancels.</summary>
    private Ledger? OpenBackup(string path)
    {
        // one after another: the saved one may need Windows Hello, which should not ask without need
        foreach (var known in new Func<string?>[] { () => _password, () => SavedPassword.Read(this) }.Select(get => get()).OfType<string>())
            try { var ledger = BackupFile.Load(path, known, _language); _password = known; return ledger; } catch (WrongPasswordException) { }
        for (bool retry = false; ; retry = true)
        {
            var ask = new PasswordWindow(Path.GetFileName(path), retry) { Owner = this };
            if (ask.ShowDialog() != true) return null;
            try
            {
                var ledger = BackupFile.Load(path, ask.Password, _language);
                _password = ask.Password;
                if (ask.Remember) SavedPassword.Write(ask.Password);
                return ledger;
            }
            catch (WrongPasswordException) { }
        }
    }

    /// <summary>Opens a file the user picked and remembers it for the next start.</summary>
    private void LoadAndRemember(string path)
    {
        if (!Load(path)) return;
        try { Directory.CreateDirectory(Path.GetDirectoryName(LastFile)!); File.WriteAllText(LastFile, _path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void OnAbout(object sender, RoutedEventArgs e) { SettingsPopup.IsOpen = false; new AboutWindow(this).ShowDialog(); }

    private void OnSecurity(object sender, RoutedEventArgs e) { SettingsPopup.IsOpen = false; new SecurityWindow(this, CanStore ? _password : null).ShowDialog(); }

    private void OnOpen(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = $"{L.T("MoneyApp backup or AndroMoney CSV")}|*.moneyapp;money-backup-*.json;*.csv|{L.T("All files")}|*.*", Title = L.T("Open backup or CSV export") };
        if (dialog.ShowDialog(this) == true) LoadAndRemember(dialog.FileName);
    }

    private void OnNewFile(object sender, RoutedEventArgs e)
    {
        var window = new NewFileWindow(this);
        if (window.ShowDialog() != true) return;
        var dialog = new SaveFileDialog { Filter = $"{L.T("MoneyApp file")}|*.moneyapp", FileName = "money.moneyapp", Title = L.T("Where to keep the file, such as your Google Drive folder"), OverwritePrompt = false };
        if (dialog.ShowDialog(this) == true && CreateFile(dialog.FileName, window) is { } problem) MessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>Returns a message if the file could not be made.</summary>
    public string? CreateFile(string path, NewFileWindow window)
    {
        if (File.Exists(path)) return L.F("{0} already exists there. Nothing was changed. Open it instead, or choose another place.", Path.GetFileName(path));
        try { BackupFile.Create(path, window.Password, window.Currency, window.Account, window.Balance); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return L.T("The file could not be saved.") + $"\n\n{ex.Message}"; }
        _password = window.Password;
        if (window.Remember) SavedPassword.Write(window.Password);
        LoadAndRemember(path);
        return null;
    }

    private void OnReload(object sender, ExecutedRoutedEventArgs e) 
    {
        if (_path == null) return;
        string newest = _path;
        try { newest = BackupFile.Newest(_path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _bankRestored = _brokersRestored = false; // these files may be newer, too
        Load(newest);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        if (files.All(BrokerImporter.IsExport)) LoadBrokers(files);
        else if (_ledger != null && files.All(f => f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) && !CsvImporter.IsExport(f))) LoadBank(files);
        else LoadAndRemember(files[0]);
    }

    // ---- period-dependent views ----

    private void OnPeriodChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_busy) return;
        (_month, _behind, _wide) = (null, null, false);
        RefreshAll();
    }

    private void RefreshAll()
    {
        if (_ledger is not { } ledger || Selected is not { } period) return;
        var months = Months(ledger, period);
        var axis = months.Select(m => m.Month).ToList();
        PeriodText.Text = $"{period.From:d} – {period.To:d}";

        FlowChart.Show(axis, new(L.T("Income"), "Income", months.Select(m => m.Income).ToList()),
                             new(L.T("Expenses"), "Expense", months.Select(m => m.Expense).ToList()));
        var outlook = period.To >= ledger.Last ? Known(ledger) : null; // in earlier periods, nothing is to come
        BalanceChart.Show(axis, new Series(L.T("Total balance"), "Accent", months.Select(m => m.NetWorth).ToList()));
        MonthsGrid.ItemsSource = months.AsEnumerable().Reverse().ToList();

        BuildNow(ledger);
        BuildTiles(ledger, period);
        BuildAccounts(ledger, period, outlook);
        BuildTop(ledger, period);
        BuildCategories();
        RefreshTransactions();
    }

    private void OnTopChanged(object sender, RoutedEventArgs e) { if (_ledger is { } ledger && Selected is { } period) BuildTop(ledger, period); }

    /// <summary>The largest categories of expenses, or the sources of income: these by subcategory, such as salary and dividends.</summary>
    private void BuildTop(Ledger ledger, Period period)
    {
        bool income = TopIncome.IsChecked == true;
        var items = Counted(ledger, income ? Flow.Income : Flow.Expense).Where(t => period.Contains(t.Date)).ToList();
        var top = Groups(items, t => income ? Source(t) : t.Category, null);
        var category = items.GroupBy(t => income ? Source(t) : t.Category).ToDictionary(g => g.Key, g => g.GroupBy(t => t.Category).MaxBy(c => c.Count())!.Key);
        double max = top.Count == 0 ? 1 : Math.Max(1, (double)top[0].Amount);
        TopCategories.ItemsSource = top.Where(g => g.Amount > 0).Take(10).Select(g => new BarItem(g.Name, Money.Whole(g.Amount),
            income ? $"{g.Name}: {Money.Full(g.Amount)}, {L.F("{0:P1} of income", g.Share)}" : L.F("{0}: {1}, {2:P1} of expenses, {3:N0} entries", g.Name, Money.Full(g.Amount), g.Share, g.Count),
            new GridLength((double)g.Amount, GridUnitType.Star), new GridLength(Math.Max(0, max - (double)g.Amount), GridUnitType.Star)) { Category = category[g.Name], Color = Theme.Get(income ? "Income" : "Expense") }).ToList();
    }

    private (Ledger?, Portfolio?) _investedOf;
    private Investing _invested = new([], []);
    private List<Transaction> _brokerIncome = [];

    /// <summary>What was invested, also at the brokers.</summary>
    private Investing Invested(Ledger ledger)
    {
        if (_investedOf != (ledger, _portfolio)) (_invested, _brokerIncome, _investedOf) = (Investing.Of(ledger, _portfolio), Investing.Income(ledger, _portfolio), (ledger, _portfolio));
        return _invested;
    }

    /// <summary>Everything that counts as this flow: entries, and what only the broker data has.</summary>
    private IEnumerable<Transaction> Counted(Ledger ledger, Flow flow)
    {
        var invested = Invested(ledger);
        if (flow == Flow.Investment) return invested.All;
        var entries = ledger.Entries.Where(t => t.Flow == flow);
        return flow == Flow.Income ? entries.Concat(_brokerIncome) : entries;
    }

    private decimal Sum(Ledger ledger, Period period, Flow flow) => Ledger.Total(Counted(ledger, flow).Where(t => period.Contains(t.Date)), flow);

    private static string Source(Transaction t) => t.Subcategory.Length > 0 ? t.Subcategory : t.Category;

    /// <summary>The balances are those of the accounts, which do not contain what only the broker data has.</summary>
    private List<MonthRow> Months(Ledger ledger, Period period)
    {
        ILookup<DateOnly, decimal> By(Flow flow) => Counted(ledger, flow).Where(t => period.Contains(t.Date)).ToLookup(t => new DateOnly(t.Date.Year, t.Date.Month, 1), t => t.FlowAmount);
        var (income, invested) = (By(Flow.Income), By(Flow.Investment));
        return ledger.Months(period).Select(m => m with { Income = income[m.Month].Sum(), Invested = invested[m.Month].Sum() }).ToList();
    }

    private string Until(Portfolio p) => $"{L.T("Exports up to")}: {string.Join(", ", p.Until.OrderBy(u => u.Key).Select(u => $"{u.Key} {u.Value:d}"))}";

    /// <summary>What the income consists of.</summary>
    private string? IncomeTip(Ledger ledger, Period period)
    {
        var lines = Groups(Counted(ledger, Flow.Income).Where(t => period.Contains(t.Date)), Source, null).Take(12).Select(g => $"{g.Name}: {Money.Full(g.Amount)}").ToList();
        if (_portfolio is { } p) lines.Add(Until(p));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>With broker data: where the figure comes from, and how far that data goes.</summary>
    private Tile InvestedTile(Ledger ledger, Period period)
    {
        var invested = Invested(ledger);
        string? tip = null;
        string note = L.T("part of what you saved");
        if (_portfolio is { } p)
        {
            var trades = invested.Trades.Where(t => period.Contains(t.Date)).ToLookup(t => t.Category, t => t.Amount);
            note = L.T("purchases less sales");
            tip = string.Join("\n", p.Brokers.Select(b => $"{b}: {Money.Full(trades[b].Sum())}").Append(L.F("Other investment entries: {0}", Money.Full(invested.Own.Where(t => period.Contains(t.Date)).Sum(t => t.Amount))))
                .Append(Until(p)));
        }
        return new(L.T("Invested"), Money.Whole(invested.Sum(period)), note, Theme.Get("Ink2"), tip);
    }

    /// <summary>The top of the overview: how things stand now, whatever period is selected.</summary>
    private void BuildNow(Ledger ledger)
    {
        var outlook = Known(ledger);
        var recent = ledger.Months(ledger.Periods()[0]); // the last 12 months
        WorthChart.Ahead = outlook != null && ledger.Last <= outlook.End ? Total(ledger, outlook) : null; // the balance may already include later entries
        WorthChart.Show(recent.Select(m => m.Month).ToList(), new Series(L.T("Total balance"), "HeroLine", recent.Select(m => m.NetWorth).ToList()));
        HeroTiles.ItemsSource = new[]
        {
            new Tile(L.T("Total balance"), Money.Whole(ledger.Worth(ledger.Last).Values.Sum()), L.F("on {0:d}", ledger.Last), Theme.Get("Ink2"), L.T("All accounts as entered in the app")),
            WealthTile(ledger),
            outlook != null ? ExpectedTile(ledger, outlook) : null,
        }.OfType<Tile>().ToList();
        BuildComing(outlook);
    }

    private void BuildTiles(Ledger ledger, Period period)
    {
        var earlier = ledger.Comparison(period);
        decimal income = Sum(ledger, period, Flow.Income), expense = ledger.Sum(period, Flow.Expense);
        decimal refunds = ledger.In(period).Where(t => t.Kind == Kind.Refund).Sum(t => t.Amount);
        var quiet = Theme.Get("Ink2");

        Tile WithChange(string label, decimal value, Flow flow, bool upIsGood)
        {
            decimal before = earlier == null ? 0 : Sum(ledger, earlier, flow);
            if (before <= 0) return new(label, Money.Whole(value), L.T("No earlier year to compare"), quiet);
            decimal change = (value - before) / before;
            string arrow = change > 0 ? "▲" : change < 0 ? "▼" : "=";
            return new(label, Money.Whole(value), L.F("{0} {1:P1} vs a year earlier", arrow, Math.Abs(change)),
                change == 0 ? quiet : Theme.Get(change > 0 == upIsGood ? "Good" : "Bad"));
        }

        decimal saved = income - expense;
        int days = period.To.DayNumber - period.From.DayNumber + 1;
        Tiles.ItemsSource = new[]
        {
            WithChange(L.T("Income"), income, Flow.Income, true) with { Tip = IncomeTip(ledger, period) },
            WithChange(L.T("Expenses"), expense, Flow.Expense, false),
            new Tile(L.T("Saved"), Money.Whole(saved), income > 0 ? L.F("{0:P1} of income", saved / income) : "", quiet),
            InvestedTile(ledger, period),
            new Tile(L.T("Average spent per day"), Money.Full(expense / days), L.F("after {0} refunds", Money.Whole(refunds)), quiet),
        };
    }

    /// <summary>Null if nothing is known to come.</summary>
    private static Outlook? Known(Ledger ledger) => Outlook.Of(ledger, Today) is var outlook && (outlook.Moves.Count > 0 || ledger.Rules.Count > 0) ? outlook : null;

    private static decimal Total(Ledger ledger, Outlook outlook) => outlook.Expected.Sum(a => ledger.Rates.Worth(a.Key, a.Value, DateOnly.MaxValue));

    /// <summary>The next payments. Without any, the green card takes the whole width.</summary>
    private void BuildComing(Outlook? outlook)
    {
        ComingCard.Visibility = outlook == null ? Visibility.Collapsed : Visibility.Visible;
        ComingColumn.Width = outlook == null ? new(0) : new(1, GridUnitType.Star);
        Coming.ItemsSource = outlook?.Moves.Take(8).Select(m =>
        {
            string name = m.Subcategory.Length > 0 ? m.Subcategory : m.Category, sign = m.From.Length == 0 ? "+" : m.To.Length == 0 ? "−" : "";
            return new ComingRow(m.Open ? L.T("To confirm") : m.Date.ToString("d"), name, (m.About ? "≈ " : "") + sign + Money.Full(m.Amount), Theme.Get(m.From.Length == 0 ? "Good" : "Ink"),
                string.Join("\n", new[] { name, string.Join(" → ", new[] { m.From, m.To }.Where(a => a.Length > 0)), m.Note }.Where(s => s.Length > 0)));
        }).ToList();
    }

    /// <summary>What all accounts together should have at the end of the month.</summary>
    private static Tile ExpectedTile(Ledger ledger, Outlook outlook)
    {
        var now = ledger.Balances(Today);
        var changed = outlook.Expected.Where(a => a.Value != now.GetValueOrDefault(a.Key)).OrderBy(a => a.Key, StringComparer.CurrentCulture).Select(a => $"{a.Key}: ≈ {Money.In(a.Value, ledger.Rates.Of(a.Key))}");
        return new(L.T("Expected"), "≈ " + Money.Whole(Total(ledger, outlook)), L.F("on {0:d}", outlook.End), Theme.Get("Ink2"), string.Join("\n", changed.Prepend(L.T("Known payments only, without everyday spending"))));
    }

    private void BuildAccounts(Ledger ledger, Period period, Outlook? outlook)
    {
        var cards = ledger.Rules.Values.Where(r => r.Owed).Select(r => r.To).ToHashSet();
        string Later(string account, decimal now) => outlook?.Expected.GetValueOrDefault(account) is { } then && then != now ? $"{outlook.End:d}: ≈ {Money.In(then, ledger.Rates.Of(account))}" : "";
        var (before, worth) = (ledger.Balances(period.From.AddDays(-1)), ledger.Worth(period.To));
        bool others = ledger.OtherCurrencies.Count > 0;
        (WorthColumn.Visibility, RatesButton.Visibility, MovedColumn.Visibility) = others ? (Visibility.Visible, Visibility.Visible, Visibility.Visible) : (Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed);
        WorthColumn.Header = L.F("In {0}", Money.Code);
        AccountsTitle.Text = L.F("Accounts on {0:d}", period.To);
        Accounts.ItemsSource = ledger.Balances(period.To)
            .Select(a => new AccountRow(a.Key, a.Value, a.Value - before[a.Key]) { Code = ledger.Rates.Of(a.Key), Worth = worth[a.Key], Expected = Later(a.Key, a.Value), Icon = AccountIcons.Of(a.Key, ledger.Rates.Of(a.Key), cards.Contains(a.Key)) }).OrderByDescending(a => a.Worth).ToList();
    }

    private static List<GroupRow> Groups(IEnumerable<Transaction> items, Func<Transaction, string> key, ILookup<string, Transaction>? earlier)
    {
        var groups = items.GroupBy(key).Select(g => (g.Key, Sum: g.Sum(t => t.FlowAmount), Count: g.Count())).ToList();
        if (earlier != null) // keep categories that were only used a year earlier
            groups.AddRange(earlier.Select(g => g.Key).Except(groups.Select(g => g.Key)).Select(k => (k, 0m, 0)).ToList());
        decimal total = groups.Sum(g => g.Sum);
        return groups.OrderByDescending(g => total < 0 ? -g.Sum : g.Sum).Select(g => new GroupRow(g.Key, g.Sum, total == 0 ? 0 : g.Sum / total, g.Count,
            earlier == null ? null : earlier[g.Key].Sum(t => t.FlowAmount))).ToList();
    }

    private void OnFlowChanged(object sender, SelectionChangedEventArgs e) { if (!_busy) BuildCategories(); }

    private void BuildCategories()
    {
        if (_ledger is not { } ledger || Selected is not { } period) return;
        string? keep = (Categories.SelectedItem as GroupRow)?.Name;
        var earlier = ledger.Comparison(period);
        var rows = Groups(Counted(ledger, SelectedFlow).Where(t => period.Contains(t.Date)), t => t.Category,
            earlier == null ? null : Counted(ledger, SelectedFlow).Where(t => earlier.Contains(t.Date)).ToLookup(t => t.Category));
        EarlierColumn.Visibility = earlier == null ? Visibility.Collapsed : Visibility.Visible;
        CompareText.Text = earlier == null ? L.T("Double-click a row to see its transactions")
            : L.F("Year earlier = {0:d} – {1:d}", earlier.From, earlier.To);
        Categories.ItemsSource = rows;
        Categories.SelectedItem = rows.FirstOrDefault(r => r.Name == keep) ?? rows.FirstOrDefault();
        BuildCategoryDetail();
    }

    private void OnCategorySelected(object sender, SelectionChangedEventArgs e) => BuildCategoryDetail();

    private void BuildCategoryDetail()
    {
        if (_ledger is not { } ledger || Selected is not { } period || Categories.SelectedItem is not GroupRow row)
        {
            CategoryTitle.Text = "";
            CategoryChart.Show([]);
            Subcategories.ItemsSource = null;
            return;
        }
        var items = Counted(ledger, SelectedFlow).Where(t => period.Contains(t.Date) && t.Category == row.Name).ToList();
        var months = ledger.Months(period).Select(m => m.Month).ToList();
        var sums = items.ToLookup(t => new DateOnly(t.Date.Year, t.Date.Month, 1), t => t.FlowAmount);
        CategoryTitle.Text = L.F("{0} by month, average {1}", row.Name, Money.Full(row.Amount / months.Count));
        CategoryChart.Show(months, new Series(row.Name, SelectedFlow.ToString(), months.Select(m => sums[m].Sum()).ToList()));
        Subcategories.ItemsSource = Groups(items, t => t.Subcategory, null);
    }

    private void BuildYears()
    {
        if (_ledger is not { } ledger) return;
        var years = Enumerable.Range(ledger.First.Year, ledger.Last.Year - ledger.First.Year + 1).ToList();
        YearRow Row(string name, IEnumerable<Transaction> items)
        {
            var by = items.ToLookup(t => t.Date.Year, t => t.FlowAmount);
            var sums = years.Select(y => by[y].Sum()).ToArray();
            return new(name, sums, sums.Sum());
        }
        var (income, expenses) = (Row(L.T("All income"), Counted(ledger, Flow.Income)), Row(L.T("All expenses, refunds deducted"), Counted(ledger, Flow.Expense)));
        var rows = new List<YearRow>
        {
            income, expenses,
            new(L.T("Saved"), income.Values.Zip(expenses.Values, (i, x) => i - x).ToArray(), income.Total - expenses.Total),
            Row(L.T("Invested"), Counted(ledger, Flow.Investment)),
        };
        rows.AddRange(Counted(ledger, Flow.Income).GroupBy(Source).Select(g => Row($"{L.T("Income")}: {g.Key}", g)).OrderByDescending(r => r.Total));
        rows.AddRange(Counted(ledger, Flow.Expense).GroupBy(t => t.Category).Select(g => Row(g.Key, g)).OrderByDescending(r => r.Total));

        DataGridTextColumn Number(string header, string path) => new()
        {
            Header = header, Width = 105, ElementStyle = (Style)FindResource("Num"), HeaderStyle = (Style)FindResource("NumHeader"),
            Binding = new Binding(path) { StringFormat = "N0" },
        };
        YearsGrid.ItemsSource = null;
        YearsGrid.Columns.Clear();
        YearsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = L.T("Category"), Binding = new Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = (Style)FindResource("Cell"),
        });
        for (int i = 0; i < years.Count; i++) YearsGrid.Columns.Add(Number(years[i].ToString(CultureInfo.InvariantCulture), $"Values[{i}]"));
        YearsGrid.Columns.Add(Number(L.T("Total"), "Total"));
        YearsGrid.CanUserSortColumns = false; // the first four rows are totals and must stay on top, then income by source
        YearsGrid.ItemsSource = rows;
        YearsNote.Text = L.F("Always shows every year. Data runs from {0:d} to {1:d}, so the first and last years may be partial.", ledger.First, ledger.Last);
    }

    // ---- transactions ----

    private static decimal? Number(TextBox box) => decimal.TryParse(box.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var v) ? v : null;

    private static string? Choice(ComboBox box) => box.SelectedIndex > 0 ? (string)box.SelectedItem : null;

    private void RefreshTransactions()
    {
        if (_view == null || Selected is not { } period) return;
        var words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Kind? kind = (KindBox.SelectedItem as KindItem)?.Kind;
        string? account = Choice(AccountBox), category = Choice(CategoryBox), sub = Choice(SubcategoryBox);
        decimal? min = Number(MinBox), max = Number(MaxBox);
        var month = _month;
        var behind = _behind;
        bool wide = _wide;
        WideButton.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        TransactionsPeriod.Visibility = TransactionsPeriodText.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        _filter = t => (wide || period.Contains(t.Date))
            && (behind == null || behind(t))
            && (month is not { } m || (t.Date.Year == m.Year && t.Date.Month == m.Month))
            && (kind == null || t.Kind == kind)
            && (account == null || t.Touches(account))
            && (category == null || t.Category == category)
            && (sub == null || t.Subcategory == sub)
            && (min == null || t.Amount >= min) && (max == null || t.Amount <= max)
            && words.All(w => $"{t.Category}\n{t.Subcategory}\n{t.Account}\n{t.Note}\n{t.Payee}\n{t.Project}".Contains(w, StringComparison.CurrentCultureIgnoreCase));
        _view.Refresh();

        var shown = _view.Cast<Transaction>().ToList();
        decimal transfers = shown.Where(t => t.Kind == Kind.Transfer).Sum(t => t.Amount);
        FilterSummary.Text = (behind != null ? L.F("Only: {0}", _behindText!) + "   ·   " : "") + (month is { } only ? L.F("Only {0}", only.ToString("MMMM yyyy", CultureInfo.CurrentCulture)) + "   ·   " : "")
            + L.F("{0:N0} entries   ·   income {1}   ·   expenses less refunds {2}   ·   invested {3}   ·   transfers {4}",
                shown.Count, Money.Full(Ledger.Total(shown, Flow.Income)), Money.Full(Ledger.Total(shown, Flow.Expense)), Money.Full(Ledger.Total(shown, Flow.Investment)), Money.Full(transfers));
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e) { if (!_busy) RefreshTransactions(); }

    private void OnCategoryFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_busy) return;
        FillSubcategories();
        RefreshTransactions();
    }

    private void FillSubcategories()
    {
        bool was = _busy;
        _busy = true;
        string? category = Choice(CategoryBox);
        SubcategoryBox.ItemsSource = _ledger!.Entries.Where(t => category == null || t.Category == category)
            .Select(t => t.Subcategory).Distinct().Order().Prepend(AllSubcategories).ToList();
        SubcategoryBox.SelectedIndex = 0;
        _busy = was;
    }

    private void ResetFilters()
    {
        bool was = _busy;
        _busy = true;
        (_month, _behind, _wide) = (null, null, false);
        SearchBox.Text = MinBox.Text = MaxBox.Text = "";
        KindBox.SelectedIndex = AccountBox.SelectedIndex = CategoryBox.SelectedIndex = 0;
        FillSubcategories();
        _busy = was;
    }

    private void OnClearFilters(object sender, RoutedEventArgs e)
    {
        if (_ledger == null) return;
        ResetFilters();
        RefreshTransactions();
    }

    /// <summary>Entries to show may be outside the selected period. That stays as it is, and only this list looks at all time.</summary>
    private void Widen(Func<Transaction, bool> wanted) => _wide = Selected is { } period && _ledger!.Entries.Any(t => !period.Contains(t.Date) && wanted(t));

    public void ShowTransactions(Kind? kind = null, string? category = null, string? subcategory = null, string? account = null, DateOnly? month = null)
    {
        if (_ledger == null) return;
        _busy = true;
        ResetFilters();
        if (kind != null) KindBox.SelectedItem = KindBox.Items.Cast<KindItem>().FirstOrDefault(i => i.Kind == kind);
        if (account != null) AccountBox.SelectedItem = account;
        if (category != null) { CategoryBox.SelectedItem = category; FillSubcategories(); }
        if (subcategory != null) SubcategoryBox.SelectedItem = subcategory;
        _month = month;
        if (month is { } m) Widen(t => t.Date.Year == m.Year && t.Date.Month == m.Month);
        _busy = false;
        RefreshTransactions();
        Tabs.SelectedItem = TransactionsTab;
    }

    /// <summary>Shows the entries behind a row of the Categories tab.</summary>
    private void ShowCategory(string category, string? subcategory = null, DateOnly? month = null)
    {
        if (!_ledger!.Entries.Any(t => t.Flow == SelectedFlow && t.Category == category && (subcategory == null || t.Subcategory == subcategory))) { Tabs.SelectedItem = InvestmentsTab; return; } // only the broker data has it
        var kinds = _ledger!.Entries.Where(t => t.Flow == SelectedFlow && t.Category == category).Select(t => t.Kind).Distinct().ToList();
        ShowTransactions(kinds.Count == 1 ? kinds[0] : null, category, subcategory, month: month);
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (_view == null) return;
        var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "MoneyApp filtered.csv" };
        if (dialog.ShowDialog(this) != true) return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), _path, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, L.T("That is the export you have open. Please choose another name."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try { File.WriteAllText(dialog.FileName, ToCsv(_view.Cast<Transaction>()), new UTF8Encoding(true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Uses the Windows list separator and number format so Excel opens the file correctly.</summary>
    public static string ToCsv(IEnumerable<Transaction> items)
    {
        string sep = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        string Line(params string[] f) => string.Join(sep, f.Select(x => "\"" + x.Replace("\"", "\"\"") + "\"")) + "\r\n";
        var list = items.ToList();
        bool others = list.Any(t => t.FromCode.Length + t.ToCode.Length > 0); // then what moved on the accounts is added
        string[] head = ["Date", "Time", "Type", "Category", "Subcategory", "Amount", "Currency", "From account", "To account", "Note", "Project", "Payee"];
        var sb = new StringBuilder(Line(others ? [.. head, "From amount", "From currency", "To amount", "To currency"] : head));
        string[] Moved(string account, decimal? amount, string code, Transaction t) => account.Length == 0 ? ["", ""] : [(amount ?? t.Amount).ToString(CultureInfo.CurrentCulture), code.Length > 0 ? code : t.Currency];
        foreach (var t in list)
            sb.Append(Line([t.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), t.TimeText, t.Kind.ToString(), t.Category, t.Subcategory,
                t.Signed.ToString(CultureInfo.CurrentCulture), t.Currency, t.From, t.To, t.Note, t.Project, t.Payee,
                .. others ? [.. Moved(t.From, t.FromAmount, t.FromCode, t), .. Moved(t.To, t.ToAmount, t.ToCode, t)] : Array.Empty<string>()]));
        return sb.ToString();
    }

    // ---- drill-down ----

    private void OnFind(object sender, ExecutedRoutedEventArgs e)
    {
        Tabs.SelectedItem = TransactionsTab;
        Dispatcher.BeginInvoke(() => SearchBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnBarClick(object sender, RoutedEventArgs e)
    {
        _busy = true;
        FlowBox.SelectedIndex = TopIncome.IsChecked == true ? 1 : 0;
        _busy = false;
        BuildCategories();
        string name = (string)((Button)sender).Tag;
        Categories.SelectedItem = Categories.Items.Cast<GroupRow>().FirstOrDefault(r => r.Name == name);
        Tabs.SelectedItem = CategoriesTab;
    }

    // double-clicking a header or scroll bar must not drill down
    private static T? Clicked<T>(MouseButtonEventArgs e) where T : class
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
            if (d is DataGridRow row) return row.Item as T;
        return null;
    }

    private void OnAccountDoubleClick(object sender, MouseButtonEventArgs e) { if (Clicked<AccountRow>(e) is { } a) ShowTransactions(account: a.Name); }
    private void OnMonthDoubleClick(object sender, MouseButtonEventArgs e) { if (Clicked<MonthRow>(e) is { } m) ShowTransactions(month: m.Month); }
    private void OnCategoryDoubleClick(object sender, MouseButtonEventArgs e) { if (Clicked<GroupRow>(e) is { } g) ShowCategory(g.Name); }
    private void OnSubcategoryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Clicked<GroupRow>(e) is { } g && Categories.SelectedItem is GroupRow c) ShowCategory(c.Name, g.Name);
    }
}
