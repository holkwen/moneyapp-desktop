using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MoneyAppDesktop;

/// <summary>Everything that changes the open MoneyApp file.</summary>
public partial class MainWindow
{
    private readonly Stack<IReadOnlyList<Edit>> _undo = new();
    private DateTime _fileTime; // of the version shown
    private static readonly string LanguageFile = SettingsFile("language.txt");
    private static readonly (string Code, string Name)[] Languages = [("", "Names as entered"), .. L.Languages.Select(l => (l.Code, l.Name))];
    private string _language = "";

    private bool CanEdit()
    {
        if (_ledger != null && _password != null && _path != null && Path.GetExtension(_path).Equals(".moneyapp", StringComparison.OrdinalIgnoreCase)) return true;
        MessageBox.Show(this, L.T("Entries can only be changed in a .moneyapp file. Open yours first (Ctrl+O)."), Title);
        return false;
    }

    /// <summary>Saves the changes and shows the new data without moving the user elsewhere.</summary>
    public bool Apply(IReadOnlyList<Edit> edits, string done, bool undoing = false, bool canUndo = true)
    {
        IReadOnlyList<Edit> inverse;
        if (!undoing) // undo steps already have the names used in the file
        {
            var book = _ledger!.Categories;
            edits = edits.Select(e => e with { Before = e.Before == null ? null : book.ToFile(e.Before), After = e.After == null ? null : book.ToFile(e.After) }).ToList();
        }
        Mouse.OverrideCursor = Cursors.Wait;
        try { inverse = BackupFile.Save(_path!, _password!, edits, SettingsFile("copies")); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or WrongPasswordException)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, L.T("Nothing was saved.") + $"\n\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally { Mouse.OverrideCursor = null; }
        if (undoing) _undo.Pop(); else if (canUndo) _undo.Push(inverse);
        CommandManager.InvalidateRequerySuggested();
        if (!ReloadInPlace()) return true; // saved, but showing it failed and was reported
        Status.Text = $"{done}{(undoing || !canUndo ? "" : " " + L.T("(Ctrl+Z to undo)"))}. {L.T("Your phone gets it at its next sync.")}   ·   {Status.Text}";
        string? uid = inverse[0].Before?.Uid;
        if (uid != null && Transactions.Items.Cast<Transaction>().FirstOrDefault(t => t.Uid == uid) is { } row)
        {
            Transactions.SelectedItem = row;
            Transactions.ScrollIntoView(row);
        }
        return true;
    }

    /// <summary>Reads the file again, keeping filters and the place in the bank check.</summary>
    private bool ReloadInPlace()
    {
        Kind? kind = (KindBox.SelectedItem as KindItem)?.Kind;
        string? account = Choice(AccountBox), category = Choice(CategoryBox), sub = Choice(SubcategoryBox);
        string search = SearchBox.Text, min = MinBox.Text, max = MaxBox.Text;
        var (month, behind, wide, finding) = (_month, _behind, _wide, Findings.SelectedIndex);
        if (!Load(_path!)) return false;

        void Select(ComboBox box, string? value) { if (value != null && box.Items.Contains(value)) box.SelectedItem = value; }
        _busy = true;
        (SearchBox.Text, MinBox.Text, MaxBox.Text, _month, _behind, _wide) = (search, min, max, month, behind, wide);
        if (kind != null) KindBox.SelectedItem = KindBox.Items.Cast<KindItem>().FirstOrDefault(i => i.Kind == kind);
        Select(AccountBox, account);
        Select(CategoryBox, category);
        FillSubcategories();
        Select(SubcategoryBox, sub);
        _busy = false;
        RefreshTransactions();
        if (finding >= 0 && Findings.Items.Count > 0)
        {
            Findings.SelectedIndex = Math.Min(finding, Findings.Items.Count - 1);
            Findings.ScrollIntoView(Findings.SelectedItem);
        }
        return true;
    }

    /// <summary>Coming back to the window shows what the phone has saved in the meantime.</summary>
    private void OnReturn(object? sender, EventArgs e)
    {
        if (_path == null || _password == null || OwnedWindows.Count > 0 || !BackupFile.IsBackup(_path)) return;
        try
        {
            if (File.GetLastWriteTimeUtc(_path) == _fileTime && (_day == Today || _ledger!.Rules.Count == 0)) return; // a new day can bring recurring payments
            BackupFile.Load(_path, _password); // Google Drive may still be writing; then try again next time
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or WrongPasswordException) { return; }
        ReloadInPlace();
    }

    // ---- entries ----

    private void OnNewEntry(object sender, ExecutedRoutedEventArgs e)
    {
        if (!CanEdit()) return;
        for (var date = DateOnly.FromDateTime(DateTime.Today); ;)
        {
            var window = new EntryWindow(this, _ledger!, new(date, 0, "", "", UsualAccount(), "", ""), isNew: true);
            if (window.ShowDialog() != true || !Apply(EditsOf(window, null), window.Repeat == null ? L.T("Entry added") : L.T("Recurring payment saved")) || window.Action != EntryAction.SaveAndNew) return;
            date = window.Result.Date;
        }
    }

    /// <summary>The account most expenses came from lately.</summary>
    private string UsualAccount() => _ledger!.Entries.Where(t => t.Kind == Kind.Expense && t.Date >= _ledger.Last.AddDays(-90)).GroupBy(t => t.From).MaxBy(g => g.Count())?.Key ?? "";

    private void EditEntry(Transaction entry, NewEntry? proposal = null, string? explanation = null)
    {
        if (!CanEdit()) return;
        var before = NewEntry.Of(entry);
        var window = new EntryWindow(this, _ledger!, proposal ?? before, isNew: false, explanation);
        if (window.ShowDialog() != true) return;
        if (window.Action == EntryAction.Delete) Apply([new(before, null)], L.T("Entry deleted"));
        else if (EditsOf(window, before) is { Count: > 0 } edits && (window.Result != before || window.Repeat != null)) Apply(edits, window.Repeat == null ? L.T("Entry changed") : L.T("Recurring payment saved"));
    }

    private void OnTransactionDoubleClick(object sender, MouseButtonEventArgs e) { if (Clicked<Transaction>(e) is { } t) EditEntry(t); }
    private void OnEditEntry(object sender, RoutedEventArgs e) { if (Transactions.SelectedItem is Transaction t) EditEntry(t); }

    private void OnDeleteEntries(object sender, RoutedEventArgs e)
    {
        var chosen = Transactions.SelectedItems.Cast<Transaction>().ToList();
        if (chosen.Count == 0 || !CanEdit()) return;
        string what = chosen.Count == 1 ? $"{chosen[0].Date:d}   {BankCheck.Describe(chosen[0])}   {(chosen[0].InAccounts is { Length: > 0 } moved ? moved : Money.Full(chosen[0].Amount))}" : L.F("{0} entries", chosen.Count);
        if (MessageBox.Show(this, L.T("Delete this from all your devices?") + $"\n\n{what}", Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Apply(chosen.Select(t => new Edit(NewEntry.Of(t), null)).ToList(), chosen.Count == 1 ? L.T("Entry deleted") : L.F("{0} entries deleted", chosen.Count));
    }

    private void OnTransactionKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) OnDeleteEntries(sender, e);
        else if (e.Key == Key.Enter) OnEditEntry(sender, e);
        else return;
        e.Handled = true;
    }

    private void CanUndo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _undo.Count > 0;
    private void OnUndo(object sender, ExecutedRoutedEventArgs e) { if (_undo.Count > 0 && CanEdit()) Apply(_undo.Peek(), L.T("Last change undone"), undoing: true); }

    // ---- categories ----

    private void OnEditCategories(object sender, RoutedEventArgs e)
    {
        if (!CanEdit()) return;
        var window = new CategoriesWindow(this, _ledger!.Categories);
        if (window.ShowDialog() == true && window.Changes is { Count: > 0 } changes)
            Apply(changes.Select(Edit.Of).ToList(), changes.Count == 1 ? L.T("Category changed") : L.F("{0} categories changed", changes.Count));
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_busy) return;
        _language = Languages[LanguageBox.SelectedIndex].Code;
        try { Directory.CreateDirectory(Path.GetDirectoryName(LanguageFile)!); File.WriteAllText(LanguageFile, _language); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* chosen again next time */ }
        if (_path != null && _password != null && BackupFile.IsBackup(_path)) ReloadInPlace();
    }

    private void RestoreLanguage()
    {
        try { if (File.Exists(LanguageFile) && File.ReadAllText(LanguageFile).Trim() is var code && Languages.Any(l => l.Code == code)) _language = code; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        RefreshCategoryLanguageBox();
    }

    private void RefreshCategoryLanguageBox()
    {
        bool was = _busy;
        _busy = true;
        LanguageBox.ItemsSource = Languages.Select(l => L.T(l.Name)).ToList();
        LanguageBox.SelectedIndex = Array.FindIndex(Languages, l => l.Code == _language);
        _busy = was;
    }

    // ---- accounts ----

    private void OnAddAccount(object sender, RoutedEventArgs e) => EditBalance(null);

    private void OnCorrectBalance(object sender, RoutedEventArgs e)
    {
        if (Accounts.SelectedItem is AccountRow a) EditBalance(a.Name);
        else MessageBox.Show(this, L.T("Select an account in the list first."), Title);
    }

    private void EditBalance(string? account)
    {
        if (!CanEdit()) return;
        var window = new BalanceWindow(this, _ledger!, account);
        if (window.ShowDialog() == true && BalanceEdit(_ledger!, window.Account, window.Balance, window.Code, window.Rate) is { } edit)
            Apply([.. account == null ? CurrencyEdits(_ledger!, window) : [], edit], account == null ? L.F("{0} added", window.Account) : L.F("{0} is now {1}", account, Money.In(window.Balance, window.Code)));
    }

    /// <summary>What has to be saved before a new account: its rate and its currency.</summary>
    private static IEnumerable<Edit> CurrencyEdits(Ledger ledger, BalanceWindow window)
    {
        if (window.Code.Length > 0 && ledger.Rates.RateEdit(window.Code, DateOnly.FromDateTime(DateTime.Today), window.Rate!.Value, window.CodeName) is { } rate) yield return rate;
        if (ledger.Rates.Of(window.Account) is var old && old != window.Code) yield return new(null, null) { Account = new(window.Account, old, window.Code) }; // the name may have been used before
    }

    private void OnRates(object sender, RoutedEventArgs e)
    {
        if (!CanEdit()) return;
        var window = new RatesWindow(this, _ledger!.Rates, _ledger.OtherCurrencies);
        if (window.ShowDialog() == true && window.Edits.Count > 0) Apply(window.Edits, L.T("Exchange rates changed"));
    }

    /// <summary>Changes only the opening balance, like the phone app does. Null if the balance is already right.</summary>
    public static Edit? BalanceEdit(Ledger ledger, string account, decimal target, string? code = null, decimal? rate = null)
    {
        code ??= ledger.Rates.Of(account);
        bool known = ledger.Balances(DateOnly.MaxValue).TryGetValue(account, out decimal now);
        if (known && now == target) return null;
        var old = ledger.All.FirstOrDefault(t => t.Kind == Kind.Opening && t.Touches(account));
        decimal start = (old == null ? 0 : old.In(account)) + target - now;
        var before = old == null ? null : NewEntry.Of(old);
        return new(before, (before ?? new(DateOnly.MinValue, 0, "", "", "", "", "") { Opening = true }) with
            { Amount = code.Length == 0 ? Math.Abs(start) : CurrencyBook.ToMain(Math.Abs(start), rate ?? ledger.Rates.Rate(code, DateOnly.MaxValue)?.Rate ?? 0),
              FromAmount = code.Length > 0 && start < 0 ? -start : null, ToAmount = code.Length > 0 && start >= 0 ? start : null, From = start < 0 ? account : "", To = start < 0 ? "" : account });
    }
}
