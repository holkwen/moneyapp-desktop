using System.IO;
using System.Windows;

namespace MoneyAppDesktop;

/// <summary>Recurring payments: adds what is due when a file is opened, and saves what the user changes.</summary>
public partial class MainWindow
{
    private DateOnly _day; // on which due payments were last looked for
    public Ledger Data => _ledger!;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    /// <summary>Adds the payments that are due and need no question. If the file cannot be written now, it is tried again the next time.</summary>
    private int AddDue(string path, ref Ledger ledger, ref DateTime fileTime)
    {
        _day = Today;
        string full = Path.GetFullPath(path), copies = SettingsFile("copies");
        if (_password == null || !Path.GetExtension(path).Equals(".moneyapp", StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Path.GetFullPath(copies) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return 0; // a safety copy stays as it is
        var edits = Recurring.Due(ledger, _day).Where(p => !p.Rule.Ask).Select(Recurring.Add).ToList();
        if (edits.Count == 0) return 0;
        try
        {
            BackupFile.Save(path, _password, edits, copies);
            var time = File.GetLastWriteTimeUtc(path);
            (ledger, fileTime) = (BackupFile.Load(path, _password, _language), time);
            return edits.Count;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or WrongPasswordException) { return 0; }
    }

    private List<Payment> ToConfirm() => _ledger is { } ledger ? Recurring.Due(ledger, Today).Where(p => p.Rule.Ask).ToList() : [];

    private void ShowDue(int added)
    {
        int open = ToConfirm().Count;
        DueButton.Visibility = open > 0 ? Visibility.Visible : Visibility.Collapsed;
        DueButton.Content = L.F("Recurring payments to confirm: {0}", open);
        var low = _ledger is { } ledger && _password != null ? Outlook.Of(ledger, Today).Accounts.Where(a => a.Below != null).OrderBy(a => a.Below).Select(a => L.F("{0} may fall below zero on {1}", a.Account, a.Below!.Value.ToString("d"))).ToList() : [];
        LowButton.Visibility = low.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LowButton.Content = new System.Windows.Controls.TextBlock { Text = low.FirstOrDefault() ?? "" }; // as text, an underscore in a name would be an access key
        LowButton.ToolTip = low.Count > 1 ? string.Join("\n", low) : null;
        if (added > 0) Status.Text = $"{L.F("Recurring entries added: {0}", added)}   ·   {Status.Text}";
    }

    private void OnRecurring(object sender, RoutedEventArgs e) { if (CanEdit()) new RecurringWindow(this).ShowDialog(); }

    /// <summary>What the entry window changed: rates, the entry, and a new recurring payment with what is already due.</summary>
    private List<Edit> EditsOf(EntryWindow window, NewEntry? before)
    {
        var edits = window.Rates.ToList();
        if (window.Result != before && window.Repeat is not { Entry: false }) edits.Add(new(before, window.Result));
        if (window.Repeat is not { } plan) return edits;
        var (key, rule) = (Guid.NewGuid().ToString(), WithEntry(plan.Rule, window.Result));
        edits.Add(Edit.Of(new RuleChange(key, null, rule)));
        if (!rule.Ask) edits.AddRange(Recurring.Due(new Dictionary<string, Rule> { [key] = rule }, new HashSet<string>(), Today, Data.Main).Select(Recurring.Add));
        return edits;
    }

    private Rule WithEntry(Rule rule, NewEntry shown)
    {
        var e = Data.Categories.ToFile(shown);
        return rule with { Amount = e.Amount, Category = e.Category, Subcategory = e.Subcategory, From = e.From, To = e.To, Note = e.Note };
    }

    private NewEntry Proposal(Rule r, DateOnly date) => new(date, r.Amount, Data.Categories.Show(r.Category), Data.Categories.Show(r.Category, r.Subcategory), r.From, r.To, r.Note);

    public void NewRule(Window owner)
    {
        var window = new EntryWindow(owner, Data, new(Today, 0, "", "", UsualAccount(), "", ""), isNew: true, use: EntryUse.NewRule);
        if (window.ShowDialog() == true) Apply(EditsOf(window, null), L.T("Recurring payment saved"));
    }

    public void EditRule(string key, Window owner)
    {
        var old = Data.Rules[key];
        var window = new EntryWindow(owner, Data, Proposal(old, old.Start), isNew: false, use: EntryUse.Rule, rule: old);
        if (window.ShowDialog() != true) return;
        if (window.Action == EntryAction.Delete) { DeleteRule(key, owner); return; }
        // what was due until now still has the old amount
        if (_day != Today && !ReloadInPlace()) return;
        var rule = Recurring.Revise(old, WithEntry(window.Repeat!.Value.Rule, window.Result), Today);
        if (rule == old) return;
        if (Recurring.NeedsAnswers(old, rule) && ToConfirm().Any(p => p.Key == key)) { MessageBox.Show(owner, L.T("Confirm or skip what is due first"), Title); return; }
        Apply([Edit.Of(new RuleChange(key, old, rule))], L.T("Recurring payment saved"));
    }

    public void PauseRule(string key)
    {
        var old = Data.Rules[key];
        Apply([Edit.Of(new RuleChange(key, old, Recurring.Revise(old, old with { Paused = !old.Paused }, Today)))], L.T("Recurring payment saved"));
    }

    public void DeleteRule(string key, Window owner)
    {
        if (MessageBox.Show(owner, L.T("Delete this recurring payment? Entries it already added stay."), Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Apply([Edit.Of(new RuleChange(key, Data.Rules[key], null))], L.T("Recurring payment deleted"));
    }

    /// <summary>Without undo: taking the entry back would count as skipping it.</summary>
    public void ConfirmPayment(Payment p, Window owner)
    {
        var window = new EntryWindow(owner, Data, Proposal(p.Rule, p.Date) with { Uid = p.Id }, isNew: true, use: EntryUse.Payment);
        if (window.ShowDialog() != true) return;
        if (window.Action == EntryAction.Skip) SkipPayment(p, owner);
        else Apply([new(null, window.Result)], L.T("Entry added"), canUndo: false);
    }

    public void SkipPayment(Payment p, Window owner)
    {
        if (MessageBox.Show(owner, L.T("Skip this payment? It will not be added on any device."), Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Apply([new(null, null) { Skip = p.Id }], L.T("Skipped"), canUndo: false);
    }
}
