using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace MoneyAppDesktop;

public sealed record CheckpointRow(Checkpoint Point, decimal? Change)
{
    public DateTime When => Point.When;
}

/// <summary>The Bank check tab. Changes go through MainWindow.Edit.cs.</summary>
public partial class MainWindow
{
    private static string ToCheck => L.T("To check");
    private static string Everything => L.T("Everything found");
    private static string Accepted => L.T("Marked as OK");
    private static readonly string BankFiles = SettingsFile("bankfiles.txt");
    private static readonly string AcceptedFile = SettingsFile("bank-ok.txt");
    private static readonly string BankAccountsFile = SettingsFile("bank-accounts.txt");

    private List<BankData> _banks = []; // one for each account
    private BankData? _shown; // what is compared now, which can also be a broker's transfers
    private BankResult? _result;
    private readonly HashSet<string> _accepted = [];
    private bool _bankRestored;
    private readonly Dictionary<string, string> _chosen = []; // the app's account for a file or an account number, where the user said so

    /// <summary>Called whenever a ledger was loaded.</summary>
    private void RefreshBank(BankData? opened = null)
    {
        if (!_bankRestored)
        {
            _bankRestored = true;
            try
            {
                if (File.Exists(AcceptedFile)) _accepted.UnionWith(File.ReadAllLines(AcceptedFile));
                _chosen.Clear();
                if (File.Exists(BankAccountsFile))
                    foreach (string line in File.ReadAllLines(BankAccountsFile)) if (line.Split('\t') is [var key, var name]) _chosen[key] = name;
                if (File.Exists(BankFiles) && File.ReadAllLines(BankFiles).Where(f => File.Exists(f) && BankImporter.IsExport(f)).ToArray() is { Length: > 0 } files) _banks = BankImporter.LoadAccounts(files, ChosenAccount);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { /* the files can be picked again */ }
        }
        if (_ledger is not { } ledger || (_banks.Count == 0 && _portfolio == null)) return;
        var accounts = ledger.Balances(ledger.Last).Keys.Order().ToList();
        string? keep = opened != null ? BankCheck.BestAccount(ledger, opened) : BankAccountBox.SelectedItem as string;
        bool was = _busy;
        _busy = true;
        BankAccountBox.ItemsSource = accounts;
        BankAccountBox.SelectedItem = keep != null && accounts.Contains(keep) ? keep : BankAccounts(ledger).FirstOrDefault().Account ?? Portfolio.AccountFor(_portfolio!.Brokers.First(), accounts);
        _busy = was;
        RunBankCheck();
    }

    /// <summary>Saved only as a hash, as the settings are not encrypted and names of files can contain account numbers, too.</summary>
    private static string KeyOf(string pathOrNumber) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pathOrNumber)));
    private string? ChosenAccount(string path, string number) =>
        _chosen.TryGetValue(KeyOf(Path.GetFullPath(path)), out var a) || (number.Length > 0 && _chosen.TryGetValue(KeyOf(number), out a)) ? a : null;

    private void ChooseAccount(IEnumerable<string> paths, string account)
    {
        foreach (string path in paths)
        {
            _chosen[KeyOf(Path.GetFullPath(path))] = account;
            if (BankRules.For(BankImporter.Text(path)) is var (rule, table) && BankReader.Read(rule, table).Number is { Length: > 0 } number) _chosen[KeyOf(number)] = account;
        }
        Remember(BankAccountsFile, _chosen.Select(c => $"{c.Key}\t{c.Value}"));
    }

    public bool LoadBank(string[] paths, bool remember = true)
    {
        List<BankData> opened;
        try
        {
            foreach (string path in paths)
            {
                if (BankRules.For(BankImporter.Text(path)) != null) continue;
                if (BrokerImporter.IsExport(path)) throw new InvalidDataException(L.F("{0} is from a broker. Open it on the Investments tab.", Path.GetFileName(path)));
                if (CsvImporter.IsExport(path)) throw new InvalidDataException(L.F("{0} is an AndroMoney export, not one of a bank. Click Open… at the top to see it.", Path.GetFileName(path)));
                if (!AskForColumns(path)) return false;
            }
            opened = BankImporter.LoadAccounts(paths, ChosenAccount);
            if (_ledger is { } own && !AskForAccounts(own, opened)) return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, L.T("Could not read the bank export.") + $"\n\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        // they replace earlier files of the same account; those of other accounts stay
        if (_ledger is { } ledger)
        {
            var accounts = opened.Select(b => BankCheck.BestAccount(ledger, b)).ToHashSet();
            opened.AddRange(BankAccounts(ledger).Where(b => !accounts.Contains(b.Account)).Select(b => b.Data));
        }
        _banks = opened;
        if (remember) Remember(BankFiles, _banks.SelectMany(b => b.Files).Select(Path.GetFullPath));
        RefreshBank(_banks[0]);
        Tabs.SelectedItem = BankTab;
        return true;
    }

    /// <summary>Asks only if the entries do not show which account a file belongs to.</summary>
    private bool AskForAccounts(Ledger ledger, List<BankData> opened)
    {
        var names = ledger.Balances(ledger.Last).Keys.Order().ToList();
        for (int i = 0; names.Count > 1 && i < opened.Count; i++)
        {
            string best = BankCheck.BestAccount(ledger, opened[i]);
            if (names.Contains(opened[i].Account) || BankCheck.Fitting(ledger, opened[i], best) * 4 >= opened[i].Bookings.Count) continue;
            var ask = new BankAccountWindow(this, Path.GetFileName(opened[i].Files[0]), names, BankAccountBox.SelectedItem as string ?? best);
            if (ask.ShowDialog() != true) return false;
            ChooseAccount(opened[i].Files, ask.Account);
            opened[i] = opened[i] with { Account = ask.Account };
        }
        return true;
    }

    /// <summary>Lets the user say what the columns of a file mean. Known is the rule used until now, if there is one.</summary>
    private bool AskForColumns(string path, (BankRule Rule, BankTable Table)? known = null, string account = "")
    {
        if (_ledger is not { } ledger) return false;
        var (rule, table) = known ?? BankGuess.Run(BankImporter.Text(path), path) ?? throw new InvalidDataException(L.F("{0} contains no lines with a date and an amount.", Path.GetFileName(path)));
        var window = new BankRuleWindow(this, path, rule, table, ledger, account, known == null, _ask.On ? SuggestColumns : null);
        if (window.ShowDialog() != true) return false;
        BankRules.Save(window.Rule);
        ChooseAccount([path], window.Account);
        return true;
    }

    private async Task<BankRule> SuggestColumns(BankTable table, BankRule rule, CancellationToken cancel)
    {
        var (assistant, model) = await FindModel();
        cancel.ThrowIfCancellationRequested();
        return await BankRuleHelp.Ask(assistant, model, table, rule, cancel);
    }

    private void OnBankColumns(object sender, RoutedEventArgs e)
    {
        if (_ledger is not { } ledger || _shown is not { Files.Count: > 0 } bank) return;
        try
        {
            string path = bank.Files[0];
            if (BankRules.For(BankImporter.Text(path)) is not { } known || !AskForColumns(path, known, BankCheck.BestAccount(ledger, bank))) return;
            string account = _chosen[KeyOf(Path.GetFullPath(path))];
            ChooseAccount(bank.Files, account);
            _banks = BankImporter.LoadAccounts(_banks.SelectMany(b => b.Files).ToList(), ChosenAccount); // others may use this rule, too
            RefreshBank(_banks.First(b => BankCheck.BestAccount(ledger, b) == account));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, L.T("Could not read the bank export.") + $"\n\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void Remember(string file, IEnumerable<string> lines)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllLines(file, lines); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* only a convenience */ }
    }

    private List<(BankData Data, string Account)> BankAccounts(Ledger ledger) => _banks.Select(b => (b, BankCheck.BestAccount(ledger, b))).ToList();

    /// <summary>The broker's own file for a broker account, otherwise the bank's.</summary>
    private BankData? DataFor(Ledger ledger, string account)
    {
        if (_portfolio?.Brokers.FirstOrDefault(b => Portfolio.AccountFor(b, ledger.Balances(ledger.Last).Keys) == account) is { } broker) return _portfolio.TransfersOf(broker);
        return BankAccounts(ledger).FirstOrDefault(b => b.Account == account).Data;
    }

    /// <summary>What the files of the other accounts say about transfers.</summary>
    public static (List<Proof>, Dictionary<string, string>) Proofs(Ledger ledger, IEnumerable<(BankData Data, string Account)> banks, Portfolio? portfolio)
    {
        var accounts = ledger.Balances(ledger.Last).Keys;
        var known = new List<Proof>();
        var ibans = new Dictionary<string, string>();
        if (portfolio != null)
            foreach (var m in portfolio.Moves.Where(m => m.Type == MoveType.Transfer && !m.IsOwn))
                if (Portfolio.AccountFor(m.Broker, accounts) is { } a) known.Add(new(a, m.Date, m.Cash, m.IsPlan));
        foreach (var (bank, bankAccount) in banks)
        {
            known.AddRange(bank.Bookings.Where(b => !bank.IsCard || b.Amount > 0).Select(b => new Proof(bankAccount, b.Date, b.Amount, false)));
            if (bank.Iban.Length > 0) ibans[bank.Iban] = bankAccount;
        }
        return (known, ibans);
    }

    private void RunBankCheck()
    {
        if (_ledger is not { } ledger || BankAccountBox.SelectedItem is not string account) return;
        _shown = DataFor(ledger, account);
        BankColumnsButton.IsEnabled = _shown is { Files.Count: > 0 } && _banks.Contains(_shown);
        if (_shown is not { } bank)
        {
            (_result, Findings.ItemsSource, Checkpoints.ItemsSource, StartNote.Visibility) = (null, null, null, Visibility.Collapsed);
            BankSummary.Text = L.F("No export of {0} is open. Click Open bank export… and choose its CSV file.", account);
            return;
        }
        var (known, ibans) = Proofs(ledger, BankAccounts(ledger), _portfolio);
        _result = BankCheck.Run(ledger, bank, account, known, ibans);
        var points = _result.Checkpoints;
        Checkpoints.ItemsSource = points.Select((p, i) => new CheckpointRow(p, i + 1 < points.Count ? p.Difference - points[i + 1].Difference : null)).ToList();
        Checkpoints.Visibility = points.Count > 0 ? Visibility.Visible : Visibility.Collapsed; // broker exports contain no balances
        StartNote.Text = _result.Start is { Difference: not 0 } s
            ? (s.Difference > 0
                ? L.F("The app was already {0:N2} too high on {1:d}, before these files begin. When everything below is done, remove that part with Overview > Correct balance.", Math.Abs(s.Difference), s.When)
                : L.F("The app was already {0:N2} too low on {1:d}, before these files begin. When everything below is done, remove that part with Overview > Correct balance.", Math.Abs(s.Difference), s.When))
            : "";
        StartNote.Visibility = StartNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowFindings();
    }

    private void ShowFindings()
    {
        if (_result is not { } r || _shown is not { } bank) return;
        bool Open(Finding f) => f.NeedsAttention && !_accepted.Contains(f.Key);
        string choice = BankShowBox.SelectedItem as string ?? ToCheck;
        var options = r.Findings.Where(Open).GroupBy(f => f.Title).OrderBy(g => g.First().Issue).Select(g => g.Key).Prepend(ToCheck).Append(Everything).Append(Accepted).ToList();
        bool was = _busy;
        _busy = true;
        BankShowBox.ItemsSource = options;
        BankShowBox.SelectedItem = choice = options.Contains(choice) ? choice : ToCheck;
        _busy = was;
        Findings.ItemsSource = r.Findings.Where(f =>
            choice == Everything ? true :
            choice == Accepted ? _accepted.Contains(f.Key) :
            choice == ToCheck ? Open(f) :
            Open(f) && f.Title == choice).ToList();
        AcceptButton.Content = choice == Accepted ? L.T("Check again") : L.T("Mark as OK");
        BankSummary.Text = L.F("{0:N0} of {1:N0} bookings match   ·   {2:N0} to check   ·   {3:d} – {4:d}", r.Matched, bank.Bookings.Count, r.Findings.Count(Open), bank.First, bank.Last)
            + (bank.Skipped > 0 ? $"   ·   {L.F("{0} unreadable rows skipped", bank.Skipped)}" : "")
            + (r.BankComplete ? "" : "   ·   " + L.T("The bookings do not add up to the bank's own balances, so some may be missing from the files"));
    }

    private void OnOpenBank(object sender, RoutedEventArgs e)
    {
        if (_ledger == null) { MessageBox.Show(this, L.T("Open your MoneyApp file first."), Title); return; }
        var dialog = new OpenFileDialog { Filter = $"{L.T("Bank export (CSV)")}|*.csv|{L.T("All files")}|*.*", Title = L.T("Open one or more exports of your bank accounts and cards"), Multiselect = true };
        if (dialog.ShowDialog(this) == true) LoadBank(dialog.FileNames);
    }

    private void OnBankAccountChanged(object sender, SelectionChangedEventArgs e) { if (!_busy) RunBankCheck(); }
    private void OnBankShowChanged(object sender, SelectionChangedEventArgs e) { if (!_busy) ShowFindings(); }

    private void OnAcceptFinding(object sender, RoutedEventArgs e)
    {
        var keys = Findings.SelectedItems.Cast<Finding>().Select(f => f.Key).ToList();
        if (keys.Count == 0) return;
        if (BankShowBox.SelectedItem is string s && s == Accepted) _accepted.ExceptWith(keys); else _accepted.UnionWith(keys);
        Remember(AcceptedFile, _accepted);
        ShowFindings();
    }

    private void OnAddMissing(object sender, RoutedEventArgs e)
    {
        if (_result is not { } result || !CanEdit()) return;
        // a selected "Wrong account?" may really be a separate payment that is missing here
        var selected = Findings.SelectedItems.Cast<Finding>().ToHashSet();
        bool asSeparate = selected.Count > 0 && selected.All(f => f.Issue == Issue.Account && f.Account != result.Account);
        var missing = asSeparate ? selected.ToList()
            : Findings.Items.Cast<Finding>().Where(f => f.Issue == Issue.Missing && (selected.Count < 2 || selected.Contains(f))).ToList();
        if (missing.Count == 0) { MessageBox.Show(this, L.T("The rows shown contain no missing entries."), Title); return; }
        var window = new AddMissingWindow(this, MissingRows(_ledger!, result, missing), result.Account, _ask.On ? SuggestCategories : null);
        if (window.ShowDialog() == true) Apply(window.Chosen.Select(r => new Edit(null, r.ToEntry(result.Account, _ledger!.Rates))).ToList(), L.F("{0} added", window.Chosen.Count));
    }

    private async Task<(Assistant, string Model)> FindModel()
    {
        var assistant = _assistant ??= _ask.Connect();
        var models = await assistant.LoadedModels();
        return (assistant, models.Contains(_ask.Model) ? _ask.Model : models.FirstOrDefault() ?? throw new AssistantException(L.F("No model is loaded in {0}. Load one there, then try again.", _ask.Name)));
    }

    /// <summary>Only offered while the Ask tab is turned on, as it uses the same model.</summary>
    public async Task<(int Found, int Asked)> SuggestCategories(IReadOnlyList<MissingRow> rows, Action<string> progress, CancellationToken cancel)
    {
        if (_ledger is not { } ledger) return (0, 0);
        progress(L.T("Looking for the model…"));
        var (assistant, model) = await FindModel();
        cancel.ThrowIfCancellationRequested();
        return await Suggestions.Fill(assistant, model, rows, Suggestions.Known(ledger, BankAccounts(ledger), _portfolio), progress, cancel);
    }

    private void OnCorrectFinding(object sender, RoutedEventArgs e) 
    {
        var fees = Findings.SelectedItems.Cast<Finding>().ToList();
        if (fees.Count > 1 && fees.All(f => f.Issue == Issue.Fee)) CorrectFees(fees);
        else if (Findings.SelectedItem is Finding f) Correct(f);
    }

    private void CorrectFees(List<Finding> fees)
    {
        if (_result is not { } result || !CanEdit()) return;
        decimal more = fees.Sum(f => f.AppAmount - f.BankAmount) ?? 0;
        string what = more > 0
            ? L.F("Set these {0} entries to the amounts the card charged?\n\nTogether your balance becomes {1:N2} lower.", fees.Count, Math.Abs(more))
            : L.F("Set these {0} entries to the amounts the card charged?\n\nTogether your balance becomes {1:N2} higher.", fees.Count, Math.Abs(more));
        if (MessageBox.Show(this, what, Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Apply(FeeEdits(_ledger!, result, fees), L.F("{0} entries changed", fees.Count));
    }

    public static List<Edit> FeeEdits(Ledger ledger, BankResult result, IEnumerable<Finding> fees) =>
        fees.Select(f => new Edit(NewEntry.Of(f.Entries[0]), Proposal(f, result.Account, ledger))).ToList();

    private void Correct(Finding f)
    {
        if (_result is not { } result || !CanEdit()) return;
        string bank = string.Concat(f.Bookings.Select(b => $"{L.T("Bank")}: {b.Bought:d}   {b.Amount:N2}   {b.Text}\n"));
        if (f.Issue == Issue.Missing)
        {
            var row = MissingRows(_ledger!, result, [f])[0];
            bool outgoing = row.Amount < 0;
            var start = row.Choice != null ? row.ToEntry(result.Account, _ledger!.Rates)
                : _ledger!.Rates.Fill(new NewEntry(DateOnly.FromDateTime(f.When), Math.Abs(row.Amount), "", "", outgoing ? result.Account : "", outgoing ? "" : result.Account, ""), result.Account, Math.Abs(row.Amount));
            var window = new EntryWindow(this, _ledger!, start, isNew: true, $"{bank}{f.Hint}".Trim());
            if (window.ShowDialog() == true) Apply([.. window.Rates, new(null, window.Result)], L.T("Entry added"));
        }
        else if (f.Entries.Count == 0) MessageBox.Show(this, $"{bank}\n{f.Hint}.", Title);
        else if (f.Entries.Count > 1) MessageBox.Show(this, L.T("This booking consists of several entries. Use Show month to see and edit them."), Title);
        else if (f.Entries[0] is var t) EditEntry(t, Proposal(f, result.Account, _ledger!), $"{bank}{L.T("App")}: {t.Date:d}   {(t.InAccounts is { Length: > 0 } moved ? moved : t.Signed.ToString("N2"))}   {BankCheck.Describe(t)}, {t.Account}\n{f.Hint}");
    }

    /// <summary>The entry as the bank has it. The user still decides whether to save it.</summary>
    public static NewEntry Proposal(Finding f, string account, Ledger ledger)
    {
        var entry = NewEntry.Of(f.Entries[0]);
        // on accounts in other currencies the amounts have to follow
        NewEntry Moved(NewEntry e) => new[] { entry.From, entry.To, e.From, e.To }.All(a => ledger.Rates.Of(a).Length == 0) ? e : ledger.Rates.Fill(e, account, Math.Abs(f.BankAmount!.Value));
        if (f.Issue == Issue.Account && f.Other != null)
        {
            var transfer = EntryChoice.For(ledger, account, true).First(c => c.OtherAccount.Length > 0);
            if (entry.From.Length == 0 || entry.To.Length == 0) entry = entry with { Category = transfer.Category, Subcategory = transfer.Subcategory };
            return Moved(f.BankAmount < 0 ? entry with { From = account, To = f.Other } : entry with { From = f.Other, To = account });
        }
        if (f.Issue == Issue.Account && f.Bookings.Count > 1) return entry; // has to be split by hand
        return f.Issue switch
        {
            Issue.Account => Moved(entry with { From = entry.From.Length > 0 ? account : "", To = entry.To.Length > 0 ? account : "" }),
            Issue.Amount or Issue.Fee => ledger.Rates.Correct(entry, account, Math.Abs(f.BankAmount!.Value)),
            Issue.Date => entry with { Date = f.Bookings[0].Bought },
            _ => entry,
        };
    }

    public static List<MissingRow> MissingRows(Ledger ledger, BankResult result, IEnumerable<Finding> missing)
    {
        var outgoing = EntryChoice.For(ledger, result.Account, true);
        var incoming = EntryChoice.For(ledger, result.Account, false);
        var plan = ledger.Entries.LastOrDefault(t => t.Kind == Kind.Investment) is { } i ? outgoing.FirstOrDefault(c => c.OtherAccount.Length == 0 && c.Category == i.Category && c.Subcategory == i.Subcategory) : null;
        return missing.Select(f =>
        {
            var choices = f.BankAmount < 0 ? outgoing : incoming;
            EntryChoice? suggestion = f.Other != null ? choices.FirstOrDefault(c => c.OtherAccount == f.Other) : f.IsPlan ? plan : null;
            // the part of a card payment that was not entered needs its own answer, not the shop's usual category
            if (suggestion == null && f.Part == null && result.Example(f.Bookings[0]) is { } like)
                suggestion = choices.FirstOrDefault(c => like.Kind == Kind.Transfer ? c.OtherAccount == (like.From == result.Account ? like.To : like.From)
                    : c.OtherAccount.Length == 0 && c.Category == like.Category && c.Subcategory == like.Subcategory);
            return new MissingRow(f, choices, suggestion);
        }).ToList();
    }

    private void OnFindingDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Clicked<Finding>(e) is { } f) Correct(f);
    }

    private void OnShowMonth(object sender, RoutedEventArgs e)
    {
        if (Findings.SelectedItem is not Finding f) return;
        PeriodBox.SelectedItem = PeriodBox.Items.Cast<Period>().First(p => p.Name == L.T("All time"));
        ShowTransactions(account: f.Account, month: new DateOnly(f.When.Year, f.When.Month, 1));
    }
}
