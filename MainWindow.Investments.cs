using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace MoneyAppDesktop;

/// <summary>The Investments tab: holdings, dividends and cash from the brokers' own exports, and prices on request.</summary>
public partial class MainWindow
{
    private static readonly string BrokerFiles = SettingsFile("brokerfiles.txt");
    private Portfolio? _portfolio;
    private bool _brokersRestored;
    private static readonly string TradesPath = SettingsFile("trades.json");
    private string[] _brokerPaths = [];
    private bool _tradesDamaged;
    /// <summary>The broker data shown is saved in the MoneyApp file, not read from exports on this computer.</summary>
    private bool _fromFile, _storeDeclined;
    /// <summary>Asked once, before the file gets its first broker data. Tests replace it.</summary>
    public Func<bool> ConfirmStore { get; set; }
    private static readonly string PriceFile = SettingsFile("prices.json");
    private readonly Dictionary<string, Price> _prices = PriceService.Load(PriceFile);

    /// <summary>Called whenever a ledger was loaded, before the bank check, which uses the transfers as proof.</summary>
    private void RefreshInvestments()
    {
        foreach (string isin in _prices.Where(p => p.Value.Currency != Money.Code).Select(p => p.Key).ToList()) _prices.Remove(isin); // from a file in another currency
        if (_ledger!.Records.Count > 0)
        {
            var (moves, trades) = BrokerRecords.Read(_ledger.Records);
            var (known, skipped) = BrokerImporter.Sort(moves);
            _portfolio = known.Count == 0 ? null : Portfolio.Create(known, skipped, trades);
            (_fromFile, _tradesDamaged) = (true, false);
            foreach (var (isin, price) in BrokerRecords.ReadPrices(_ledger.Prices)) // another PC may have newer ones
                if (!_prices.TryGetValue(isin, out var mine) || mine.Time < price.Time) _prices[isin] = price;
            ShowInvestments();
            return;
        }
        if (_fromFile) (_fromFile, _portfolio, _brokersRestored) = (false, null, false); // another file, or saving was undone
        if (!_brokersRestored)
        {
            _brokersRestored = true;
            try
            {
                if (File.Exists(BrokerFiles) && File.ReadAllLines(BrokerFiles).Where(File.Exists).ToArray() is { Length: > 0 } files)
                {
                    _portfolio = Portfolio.Load(files, SavedTrades());
                    _brokerPaths = files;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { /* the files can be picked again */ }
        }
        ShowInvestments();
    }

    private bool CanStore => _password != null && _path != null && Path.GetExtension(_path).Equals(".moneyapp", StringComparison.OrdinalIgnoreCase);

    private bool AskToStore() => MessageBox.Show(this, L.T("Save your broker data in your MoneyApp file?\n\nIt is encrypted there like everything else, synced through Google Drive, and the CSV exports are no longer needed afterwards.\n\nFirst make sure that your iPhone has the new version: open Money, then Backup > About and privacy. At the bottom it must say money-10 or higher. An older version cannot sync until it is updated.\n\nIs your iPhone up to date?"),
        Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Adds what the exports contain to the file. The first time, also everything that was only on this computer.</summary>
    private bool Store(IEnumerable<string> paths)
    {
        var all = BrokerImporter.ReadAll(paths);
        if (!_fromFile && all.Count == 0) throw new InvalidDataException(L.T("The file contains no transactions."));
        var changes = BrokerRecords.Missing(_ledger!.Records, all);
        if (!_fromFile) changes.AddRange(TradeFile.Load(TradesPath).Select(t => new RecordChange(BrokerRecords.IdOf(t), null, BrokerRecords.Write(t))));
        if (!_fromFile && _prices.Count > 0 && PriceChange() is { } prices) changes.Add(prices);
        int absent = BrokerRecords.NotIn(BrokerRecords.Read(_ledger.Records).Moves, all);
        string note = absent > 0 ? "; " + L.F("{0} saved earlier are not in this export and were kept", absent) : "";
        if (changes.Count > 0) return Apply(changes.Select(Edit.Of).ToList(), L.F("{0} broker records saved", changes.Count) + note);
        Status.Text = $"{L.T("Nothing new in this export")}{note}.   ·   {Status.Text}";
        return true;
    }

    private void OnStoreBrokers(object sender, RoutedEventArgs e) => StoreLocal();

    /// <summary>Moves the broker data from this computer into the file, if the user agrees.</summary>
    public bool StoreLocal()
    {
        if (!CanStore || _fromFile || !ConfirmStore()) return false;
        try { return Store(_brokerPaths); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, L.T("Nothing was saved.") + $"\n\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    public bool LoadBrokers(string[] paths, bool remember = true)
    {
        if (CanStore && _fromFile)
        {
            try { if (!Store(paths)) return false; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, L.T("Could not read the broker export.") + $"\n\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            Tabs.SelectedItem = InvestmentsTab;
            return true;
        }
        try
        {
            _portfolio = Portfolio.Load(paths, SavedTrades());
            _brokerPaths = paths;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, L.T("Could not read the broker export.") + $"\n\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (remember) Remember(BrokerFiles, paths.Select(Path.GetFullPath));
        ShowInvestments();
        RefreshBank();
        Tabs.SelectedItem = InvestmentsTab;
        return true;
    }

    private void OnOpenBrokers(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = $"{L.T("Broker export (CSV)")}|*.csv|{L.T("All files")}|*.*", Title = L.T("Open the exports of all your brokers together"), Multiselect = true };
        if (dialog.ShowDialog(this) == true) LoadBrokers(dialog.FileNames);
    }

    /// <summary>Holdings stay visible even if the file with the trades is damaged; saving a trade then reports it.</summary>
    private List<Trade> SavedTrades()
    {
        _tradesDamaged = false;
        try { return TradeFile.Load(TradesPath); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { _tradesDamaged = true; return []; }
    }

    /// <summary>Changes the typed trades. Returns a message if that is not possible; nothing is changed then.</summary>
    public string? ChangeTrades(Action<List<Trade>> change)
    {
        if (_fromFile)
        {
            var (moves, before) = BrokerRecords.Read(_ledger!.Records);
            var after = before.ToList();
            change(after);
            var (known, skipped) = BrokerImporter.Sort(moves);
            if (Portfolio.Create(known, skipped, after).Oversold is { } sold) return L.F("That does not fit: more shares of {0} would be sold than you held at that time.", sold);
            var old = before.ToDictionary(t => t.Id);
            var now = after.ToDictionary(t => t.Id);
            var changes = old.Keys.Union(now.Keys).Where(id => old.GetValueOrDefault(id) != now.GetValueOrDefault(id)).Select(id => Edit.Of(new RecordChange($"own|{id}",
                _ledger.Records.GetValueOrDefault($"own|{id}"), now.TryGetValue(id, out var n) ? BrokerRecords.Write(n) : null))).ToList();
            if (changes.Count > 0) Apply(changes, L.T("Trades saved")); // reports problems itself
            return null;
        }
        try
        {
            var trades = TradeFile.Load(TradesPath);
            change(trades);
            var portfolio = Portfolio.Load(_brokerPaths, trades);
            if (portfolio.Oversold is { } name) return L.F("That does not fit: more shares of {0} would be sold than you held at that time.", name);
            TradeFile.Save(TradesPath, trades);
            _portfolio = portfolio;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return L.T("The trade could not be saved.") + $"\n\n{ex.Message}"; }
        ShowInvestments();
        return null;
    }

    private void ReportTrades(Action<List<Trade>> change)
    {
        if (ChangeTrades(change) is { } problem) MessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OnNewTrade(object sender, RoutedEventArgs e)
    {
        if (_portfolio == null) { MessageBox.Show(this, L.T("Open your broker exports first. New trades are added to them."), Title); return; }
        if (CanStore && !_fromFile && !_storeDeclined) _storeDeclined = !StoreLocal(); // if not now, the trade stays on this computer until then
        TradeWindow window;
        do
        {
            window = new TradeWindow(this, _portfolio!, _prices);
            if (window.ShowDialog() != true || window.Result is not { } trade) return;
            ReportTrades(list => list.Add(trade));
        } while (window.AddMore);
    }

    private void OnMyTrades(object sender, RoutedEventArgs e) => new TradesWindow(this, () => _portfolio!.Trades.Reverse().ToList(),
        old =>
        {
            var window = new TradeWindow(this, _portfolio!, _prices, old);
            if (window.ShowDialog() == true && window.Result is { } trade) ReportTrades(list => list[list.FindIndex(t => t.Id == old.Id)] = trade);
        },
        chosen =>
        {
            string what = chosen.Count == 1 ? $"{chosen[0].Date:d}   {chosen[0].Name}   {Money.Full(chosen[0].Amount)}" : L.F("{0} trades", chosen.Count);
            if (MessageBox.Show(this, L.T("Delete this?") + $"\n\n{what}", Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                ReportTrades(list => list.RemoveAll(t => chosen.Any(c => c.Id == t.Id)));
        }).ShowDialog();

    private void OnShowSold(object sender, RoutedEventArgs e) => ShowInvestments();

    /// <summary>Only with a price source, which the user has to set up.</summary>
    private static bool HasPriceSource => PriceService.Sources.Count > 0;

    private void OnPriceSource(object sender, RoutedEventArgs e)
    {
        if (new PriceSourceWindow(this).ShowDialog() == true) ShowInvestments();
    }

    private List<string> SelectedOpenIsins() =>
        HoldingsGrid.SelectedItems.Cast<Holding>().Where(h => h.IsOpen).Select(h => h.Isin).Distinct().ToList();

    private void OnHoldingSelected(object sender, SelectionChangedEventArgs e)
    {
        if (PricesButton.IsEnabled) UpdatePricesButtonLabel();
    }

    private void UpdatePricesButtonLabel()
    {
        int n = SelectedOpenIsins().Count;
        PricesButton.Content = n > 0 ? L.F("Update {0} selected", n) : L.T("Update prices");
        string active = PriceService.ActiveName;
        PriceSourceButton.Content = active.Length > 0 ? L.F("Price source: {0}", active) : L.T("Price source…");
        PricesButton.ToolTip = active.Length > 0
            ? L.F("Asks {0} for the prices of your securities. The program uses the internet only for this.", PriceService.Host)
            : L.T("Asks the price source you set up for the prices of your securities. The program uses the internet only for this.");
    }

    private async void OnUpdatePrices(object sender, RoutedEventArgs e)
    {
        if (_portfolio is not { } p) { MessageBox.Show(this, L.T("Open your broker exports first."), Title); return; }
        var selected = SelectedOpenIsins();
        int count = selected.Count > 0 ? selected.Count : p.Holdings.Where(h => h.IsOpen).Select(h => h.Isin).Distinct().Count();
        if (!File.Exists(PriceFile) && MessageBox.Show(this, L.F("Get the prices of {0} securities from {1}?\n\nThe service sees the ISINs of these securities and your internet address. It does not see share counts, amounts or names.\n\nThis happens only when you click this button. You will not be asked again.", count, PriceService.Host), Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        if (await UpdatePrices(selected.Count > 0 ? selected : null) is { } problem) MessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>Returns a message if something went wrong. Prices that could not be updated stay as they were.</summary>
    public async Task<string?> UpdatePrices(IReadOnlyCollection<string>? onlyIsins = null)
    {
        var filter = onlyIsins?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = _portfolio!.Holdings.Where(h => h.IsOpen && (filter == null || filter.Contains(h.Isin))).GroupBy(h => h.Isin).ToDictionary(g => g.Key, g => g.First().Name);
        if (wanted.Count == 0) return null;
        PricesButton.IsEnabled = false;
        try
        {
            var refused = new HashSet<string>();
            var found = await PriceService.Fetch(wanted.Keys.ToList(), i => PricesButton.Content = L.F("Price {0} of {1}…", i, wanted.Count), r => refused.Add(r));
            foreach (var (isin, price) in found) _prices[isin] = price;
            if (found.Count > 0) PriceService.Save(PriceFile, _prices);
            if (!StorePrices()) ShowInvestments();
            var missing = wanted.Where(w => !found.ContainsKey(w.Key)).Select(w => w.Value).ToList();
            return missing.Count == 0 ? null : L.F("No new price was found for: {0}.\n\nThe last known price is used, or what you paid if there is none.", string.Join(", ", missing)) + string.Concat(refused.Select(r => $"\n\n{r}"));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return L.T("The prices could not be updated. The last known ones are still used.") + $"\n\n{(ex is TaskCanceledException ? L.T("The service did not answer in time.") : ex.Message)}";
        }
        finally { PricesButton.IsEnabled = true; UpdatePricesButtonLabel(); }
    }

    /// <summary>Puts the prices into the file, so that the phone can show them. True if the file was changed and loaded again.</summary>
    private bool StorePrices() => _fromFile && CanStore && PriceChange() is { } change && Apply([Edit.Of(change)], L.T("Prices saved"), canUndo: false);

    private RecordChange? PriceChange()
    {
        var held = _portfolio!.Holdings.Where(h => h.IsOpen).Select(h => h.Isin).ToHashSet();
        var change = new RecordChange(BrokerRecords.PricesId, _ledger!.Prices, BrokerRecords.Write(_prices.Where(p => held.Contains(p.Key)).ToDictionary()));
        return BrokerRecords.Same(change.Before, change.After) ? null : change;
    }

    /// <summary>The tile of the overview. Null without broker exports.</summary>
    private Tile? WealthTile(Ledger ledger)
    {
        if (_portfolio is not { } p) return null;
        var (total, other, brokers) = p.Wealth(ledger);
        var dates = p.Holdings.Where(h => h.Now != null).Select(h => h.Now!.Time).ToList();
        return new(L.T("Total wealth"), Money.Whole(total), dates.Count == 0 ? L.T("securities at cost, no prices yet") : L.F("with prices of {0:d}", dates.Max()), Theme.Get("Ink2"),
            string.Join("\n", brokers.Select(b => $"{b.Broker}: {Money.Full(b.Total)}").Append(L.F("All other accounts: {0}", Money.Full(other))).Append(L.T("Always today's value, whatever period is selected"))));
    }

    private void ShowInvestments()
    {
        StoreButton.Visibility = CanStore && !_fromFile && _portfolio != null ? Visibility.Visible : Visibility.Collapsed;
        if (PricesButton.IsEnabled) UpdatePricesButtonLabel();
        if (_portfolio is not { } p)
        {
            (InvestmentTiles.ItemsSource, HoldingsGrid.ItemsSource, BrokersGrid.ItemsSource) = (null, null, null);
            return;
        }
        p.SetPrices(_prices);
        if (_ledger is { } ledger && Selected is { } period) BuildTiles(ledger, period);
        var quiet = Theme.Get("Ink2");
        var open = p.Holdings.Where(h => h.IsOpen).ToList();
        var priced = open.Where(h => h.Now != null).ToList();
        decimal cost = open.Sum(h => h.Cost), realised = p.Holdings.Sum(h => h.Realised);
        var summaries = p.Brokers.Select(b => p.Summary(b, _ledger)).ToList();
        decimal worth = summaries.Sum(s => s.Securities), gain = priced.Sum(h => h.Gain!.Value), pricedCost = priced.Sum(h => h.Cost);
        InvestmentTiles.ItemsSource = new[]
        {
            new Tile(L.T("Securities now"), Money.Whole(worth), priced.Count == 0 ? L.T("at cost, no prices yet")
                : $"{(gain < 0 ? "▼" : "▲")} {Money.Whole(Math.Abs(gain))}{(pricedCost > 0 ? $" ({Math.Abs(gain) / pricedCost:P1})" : "")}", priced.Count == 0 ? quiet : Theme.Get(gain < 0 ? "Bad" : "Good")),
            new Tile(L.T("Paid for them"), Money.Whole(cost), L.F("{0} positions, including fees", open.Count), quiet),
            new Tile(L.T("Cash and savings"), Money.Whole(summaries.Sum(s => s.Cash + s.Savings)), L.T("at the brokers"), quiet,
                string.Join("\n", summaries.Select(s => $"{s.Broker}: {L.F("{0} cash", Money.Full(s.Cash))}{(s.Savings != 0 ? ", " + L.F("{0} savings", Money.Full(s.Savings)) : "")}"))),
            new Tile(L.T("Dividends"), Money.Whole(p.Sum(MoveType.Dividend)), L.T("after tax"), quiet),
            new Tile(L.T("Interest"), Money.Whole(p.Sum(MoveType.Interest)), L.T("in the exports, after tax"), quiet),
            new Tile(L.T("Gains from sales"), Money.Whole(realised), L.T("after fees, before tax"), Theme.Get(realised < 0 ? "Bad" : "Good")),
        };
        HoldingsGrid.ItemsSource = p.Holdings.Where(h => h.IsOpen || ShowSold.IsChecked == true).OrderByDescending(h => h.Worth ?? h.Cost).ToList();
        BrokersGrid.ItemsSource = summaries;

        var income = p.Moves.Where(m => m.Type is MoveType.Dividend or MoveType.Interest).ToLookup(m => new DateOnly(m.Date.Year, m.Date.Month, 1), m => m.Cash);
        var months = new List<DateOnly>();
        for (var m = new DateOnly(p.Moves[^1].Date.Year, p.Moves[^1].Date.Month, 1); months.Count < 24 && m >= p.Moves[0].Date.AddDays(-31); m = m.AddMonths(-1)) months.Insert(0, m);
        DividendChart.Show(months, new Series(L.T("Dividends and interest"), "Income", months.Select(m => income[m].Sum()).ToList()));

        var notes = new List<string> { $"{(_fromFile ? L.T("Saved in your file, exports up to") : L.T("Exports up to"))}: {string.Join(", ", p.Until.OrderBy(u => u.Key).Select(u => $"{u.Key} {u.Value:d}"))}." };
        MyTradesButton.Visibility = p.Trades.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (p.Trades.Count(t => t.State == TradeState.Counted) is > 0 and var added) notes.Add(added == 1 ? L.T("1 trade of your own added.") : L.F("{0} trades of your own added.", added));
        if (StoreButton.Visibility == Visibility.Visible) notes.Add(L.T("This data is only on this computer so far."));
        if (_tradesDamaged) notes.Add(L.T("The file with your own trades could not be read, so they are missing here. New trade shows the details when saving."));
        if (p.Trades.Any(t => t.State == TradeState.NotInExport)) notes.Add(L.T("Some of your own trades are not in the newer export and are not counted: see My trades."));
        PricesButton.Visibility = HasPriceSource ? Visibility.Visible : Visibility.Collapsed;
        if (PricesButton.IsEnabled) UpdatePricesButtonLabel();
        if (priced.Count == 0) notes.Add(HasPriceSource ? L.T("Update prices gets current prices; until then securities count with what you paid.") : L.T("Securities count with what you paid."));
        else
        {
            notes.Add(priced.Min(h => h.Now!.Time.Date) is var first && priced.Max(h => h.Now!.Time.Date) is var last && first == last
                ? L.F("Prices of {0:d}.", last) : L.F("Prices of {0:d} to {1:d}.", first, last));
            if (priced.Count < open.Count) notes.Add(open.Count - priced.Count == 1 ? L.T("1 position has no price and counts with what you paid.") : L.F("{0} positions have no price and count with what you paid.", open.Count - priced.Count));
        }
        if (p.Skipped > 0) notes.Add(L.F("{0} lines were not understood and are missing here.", p.Skipped));
        InvestmentNote.Text = string.Join(" ", notes);
    }
}
