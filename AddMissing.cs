using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MoneyAppDesktop;

/// <summary>What a booking can be entered as: a known category, or a transfer with another account.</summary>
public sealed record EntryChoice(string Category, string Subcategory, string OtherAccount, bool Outgoing)
{
    public string Text => OtherAccount.Length > 0 ? (Outgoing ? L.F("Transfer to {0}", OtherAccount) : L.F("Transfer from {0}", OtherAccount))
        : string.Join(" / ", new[] { Category, Subcategory }.Where(x => x.Length > 0));

    /// <summary>Transfers first, then categories by how often they occur in this direction, then those set up but not used yet.</summary>
    public static List<EntryChoice> For(Ledger ledger, string account, bool outgoing)
    {
        var transfer = ledger.Entries.Where(t => t.Kind == Kind.Transfer).GroupBy(t => (t.Category, t.Subcategory)).MaxBy(g => g.Count())?.Key ?? ledger.Categories.Defined(2).Append(("Transfer", "")).First();
        return ledger.Balances(ledger.Last).Keys.Where(a => a != account).Order().Select(a => new EntryChoice(transfer.Item1, transfer.Item2, a, outgoing))
            .Concat(ledger.Entries.Where(t => t.Kind != Kind.Transfer && (t.From.Length > 0) == outgoing).GroupBy(t => (t.Category, t.Subcategory))
                .OrderByDescending(g => g.Count()).Select(g => g.Key).Where(k => !ledger.Categories.Hidden(k.Category, k.Subcategory))
                .Union(ledger.Categories.Defined(outgoing ? 0 : 1)).Select(k => new EntryChoice(k.Category, k.Subcategory, "", outgoing))).ToList();
    }
}

public sealed class MissingRow(Finding finding, List<EntryChoice> choices, EntryChoice? suggestion) : INotifyPropertyChanged
{
    private bool _add;
    private EntryChoice? _choice = suggestion;
    public event PropertyChangedEventHandler? PropertyChanged;

    public DateTime When => finding.When;
    public decimal Amount => finding.BankAmount!.Value;
    public string BankText => finding.BankText;
    public string Details => finding.Bookings[0].Details;
    public List<EntryChoice> Choices => choices;
    public string Note { get; set; } = "";
    public Booking Booking => finding.Bookings[0];
    /// <summary>Transfers, and the rest of a payment that was partly entered, do not follow from the shop.</summary>
    public bool Suggestable => _choice == null && finding.Part == null && finding.Other == null;
    /// <summary>The choice is a model's guess that the user has not confirmed.</summary>
    public bool IsGuess { get; private set; }
    public EntryChoice? Second { get; private set; }
    public string SecondText => Second == null ? "" : L.F("or {0}", Second.Text);
    public string Origin { get; private set; } = suggestion != null ? L.T("Your entries") : "";

    /// <summary>Takes over a model's guess, unless the user was faster. Nothing is ticked.</summary>
    public bool Suggest(EntryChoice best, EntryChoice? second, bool sure)
    {
        if (!Suggestable) return false;
        (_choice, Second, IsGuess, Origin) = (best, second, true, sure ? L.T("AI") : L.T("AI, unsure"));
        foreach (string name in new[] { nameof(Choice), nameof(Ready), nameof(Second), nameof(SecondText), nameof(Origin) }) Changed(name);
        return true;
    }
    public bool Ready => _choice != null;
    public bool Add { get => _add; set { _add = value && Ready; Changed(nameof(Add)); } }
    public EntryChoice? Choice
    {
        get => _choice;
        set
        {
            if (value == _choice) return; // the list only shows what was suggested
            (_choice, Second, IsGuess, Origin) = (value, null, false, "");
            foreach (string name in new[] { nameof(Choice), nameof(Ready), nameof(SecondText), nameof(Origin) }) Changed(name);
            Add = value != null; // choosing is confirming
        }
    }
    private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));

    public NewEntry ToEntry(string account, CurrencyBook? rates = null)
    {
        bool outgoing = Amount < 0;
        return (rates ?? CurrencyBook.Empty).Fill(new(DateOnly.FromDateTime(When), Math.Abs(Amount), _choice!.Category, _choice.Subcategory,
            outgoing ? account : _choice.OtherAccount, outgoing ? _choice.OtherAccount : account, Note.Trim()), account, Math.Abs(Amount));
    }
}

/// <summary>Lets the user decide how each missing booking is entered. Nothing is added unless its box is ticked.</summary>
public sealed class AddMissingWindow : Window
{
    private readonly List<MissingRow> _rows;
    private readonly Button _ok = new() { MinWidth = 120, Margin = new(0, 0, 8, 0) };

    public IReadOnlyList<MissingRow> Chosen => _rows.Where(r => r.Add).ToList();

    public AddMissingWindow(Window owner, IEnumerable<MissingRow> rows, string account, Func<IReadOnlyList<MissingRow>, Action<string>, CancellationToken, Task<(int Found, int Asked)>>? suggest = null)
    {
        _rows = rows.ToList();
        (Owner, Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation, ShowInTaskbar, FontFamily, FontSize) =
            (owner, L.F("Add missing entries to {0}", account), 1180, 640, 800, 400, WindowStartupLocation.CenterOwner, false, owner.FontFamily, owner.FontSize);
        SetResourceReference(BackgroundProperty, "Viz.Page");
        Style Find(string name) => (Style)owner.FindResource(name);

        var grid = new DataGrid { Style = Find("Table"), IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false, RowHeight = 36, ItemsSource = _rows };
        DataGridTemplateColumn Column(string header, double width, FrameworkElementFactory content, DataGridLengthUnitType unit = DataGridLengthUnitType.Pixel) =>
            new() { Header = header, Width = new(width, unit), CellTemplate = new DataTemplate { VisualTree = content } };
        FrameworkElementFactory Text(string path, string style, string? format = null, string? tip = null)
        {
            var f = new FrameworkElementFactory(typeof(TextBlock));
            f.SetValue(StyleProperty, Find(style));
            f.SetBinding(TextBlock.TextProperty, new Binding(path) { StringFormat = format, Mode = BindingMode.OneWay, ConverterCulture = System.Globalization.CultureInfo.CurrentCulture });
            if (tip != null) f.SetBinding(ToolTipProperty, new Binding(tip) { Mode = BindingMode.OneWay });
            return f;
        }
        Binding Live(string path) => new(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };

        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Live("Add"));
        check.SetBinding(IsEnabledProperty, new Binding("Ready"));
        check.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        check.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        check.SetValue(MinWidthProperty, 0.0);
        var combo = new FrameworkElementFactory(typeof(ComboBox));
        combo.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Choices"));
        combo.SetValue(ItemsControl.DisplayMemberPathProperty, "Text");
        combo.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, Live("Choice"));
        combo.SetValue(MarginProperty, new Thickness(4, 1, 4, 1));
        var note = new FrameworkElementFactory(typeof(TextBox));
        note.SetBinding(TextBox.TextProperty, Live("Note"));
        note.SetValue(MarginProperty, new Thickness(4, 1, 4, 1));

        grid.Columns.Add(Column(L.T("Add"), 55, check));
        grid.Columns.Add(Column(L.T("Date"), 95, Text("When", "Cell", "d")));
        grid.Columns.Add(Column(L.T("Amount"), 100, Text("Amount", "Num", "N2")));
        grid.Columns.Add(Column(L.T("Booking at the bank"), 1, Text("BankText", "Cell", tip: "Details"), DataGridLengthUnitType.Star));
        grid.Columns.Add(Column(L.T("Enter as"), 310, combo));
        if (suggest != null)
        {
            var origin = Text("Origin", "Cell");
            origin.SetResourceReference(TextBlock.ForegroundProperty, "Viz.Ink2");
            grid.Columns.Add(Column(L.T("Suggested by"), 105, origin));
            var second = new FrameworkElementFactory(typeof(Button));
            second.SetBinding(ContentProperty, new Binding("SecondText"));
            second.SetBinding(ToolTipProperty, new Binding("SecondText"));
            second.SetValue(MarginProperty, new Thickness(4, 2, 4, 2));
            second.SetValue(PaddingProperty, new Thickness(8, 2, 8, 2));
            second.SetValue(HorizontalContentAlignmentProperty, HorizontalAlignment.Left);
            second.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            second.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((s, _) => { if (s is Button { DataContext: MissingRow r }) r.Choice = r.Second; }));
            var hide = new Style(typeof(Button), Application.Current?.TryFindResource(typeof(Button)) as Style);
            hide.Triggers.Add(new DataTrigger { Binding = new Binding("SecondText"), Value = "", Setters = { new Setter(VisibilityProperty, Visibility.Collapsed) } });
            second.SetValue(StyleProperty, hide);
            grid.Columns.Add(Column(L.T("Second suggestion"), 250, second));
            Width = 1400;
        }
        grid.Columns.Add(Column(L.T("Note"), suggest != null ? 130 : 200, note));

        var all = new Button { Content = L.T("Tick all with a choice"), Margin = new(0, 0, 8, 0), ToolTip = suggest != null ? L.T("Leaves out the AI's suggestions: tick those one by one") : null };
        all.Click += (_, _) => _rows.ForEach(r => r.Add = r.Add || (r.Ready && !r.IsGuess));
        _ok.Click += (_, _) => DialogResult = true;
        foreach (var r in _rows) r.PropertyChanged += (_, _) => Count();
        Count();

        var buttons = new DockPanel { LastChildFill = false, Margin = new(0, 12, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { _ok, new Button { Content = L.T("Cancel"), IsCancel = true, MinWidth = 90 } } };
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);
        buttons.Children.Add(all);
        if (suggest != null) AddSuggest(buttons, suggest);
        var intro = new TextBlock
        {
            Style = Find("Quiet"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10),
            Text = suggest != null
                ? L.T("Choose what each booking is. Suggestions come from your earlier entries or, if you click Suggest categories, from the AI model, and are not ticked yet. Point at a booking to see all its details. Only ticked rows are added.")
                : L.T("Choose what each booking is. Suggestions come from your earlier entries and are not ticked yet. Point at a booking to see all its details. Only ticked rows are added."),
        };
        DockPanel.SetDock(intro, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        Content = new DockPanel { Margin = new(16), Children = { intro, buttons, grid } };
    }

    private void AddSuggest(DockPanel buttons, Func<IReadOnlyList<MissingRow>, Action<string>, CancellationToken, Task<(int Found, int Asked)>> suggest)
    {
        CancellationTokenSource? running = null;
        var button = new Button { Content = L.T("Suggest categories"), Margin = new(0, 0, 12, 0), IsEnabled = _rows.Any(r => r.Suggestable), ToolTip = L.T("The model in LM Studio or Strata on this PC suggests a category for the rows without a choice") };
        var state = new TextBlock { Style = (Style)Owner.FindResource("Quiet"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 620 };
        void Say(string text) => (state.Text, state.ToolTip) = (text, text);
        button.Click += async (_, _) =>
        {
            if (running != null) { running.Cancel(); return; }
            using var now = running = new CancellationTokenSource();
            button.Content = L.T("Stop");
            try
            {
                var (found, asked) = await suggest(_rows, text => { if (!now.IsCancellationRequested) Say(text); }, now.Token);
                Say(asked == 0 ? L.T("No rows are left to suggest a category for.") : L.F("Suggestions for {0} of {1} rows. Check each one before you tick it.", found, asked));
            }
            catch (OperationCanceledException) { Say(L.T("Stopped. Suggestions made so far are kept.")); }
            catch (AssistantException ex) { Say(ex.Message); }
            running = null;
            button.Content = L.T("Suggest categories");
            button.IsEnabled = _rows.Any(r => r.Suggestable);
        };
        Closed += (_, _) => running?.Cancel();
        buttons.Children.Add(button);
        buttons.Children.Add(state);
    }

    private void Count()
    {
        int n = _rows.Count(r => r.Add);
        _ok.Content = n == 1 ? L.T("Add 1 entry") : L.F("Add {0} entries", n);
        _ok.IsEnabled = n > 0;
    }
}
