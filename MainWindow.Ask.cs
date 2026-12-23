using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace MoneyAppDesktop;

/// <summary>The Ask tab: questions to a language model on this PC. It only reads; see AssistantTools for what it can ask for.</summary>
public partial class MainWindow
{
    private static string SameLanguage => L.T("Same as the question");
    private static readonly string AskFile = SettingsFile("assistant.json");
    private static readonly string[] Examples =
    [
        "Why did we spend more or less last month than the month before?",
        "What do our subscriptions cost per month?",
        "What were our largest expenses this year?",
        "How have our grocery costs changed compared with last year?",
        "How much is left over per month this year, and how much of it did we invest?",
    ];

    private readonly AssistantSettings _ask = AssistantSettings.Load(AskFile);
    private Assistant? _assistant;
    private CancellationTokenSource? _asking;
    private Func<Transaction, bool>? _behind; // the entries behind a figure, shown in the Transactions tab
    private string _behindText = "";

    private async void OnAskTab(object sender, RoutedEventArgs e) { if (e.OriginalSource == AskTab) await ShowAsk(); }

    private async Task ShowAsk()
    {
        AskOff.Visibility = _ask.On ? Visibility.Collapsed : Visibility.Visible;
        AskPanel.Visibility = _ask.On ? Visibility.Visible : Visibility.Collapsed;
        if (!_ask.On) return;
        if (AskLanguage.Items.Count == 0)
        {
            AskLanguage.ItemsSource = new[] { SameLanguage, "English", "German" };
            AskLanguage.SelectedItem = _ask.Language.Length > 0 ? _ask.Language : SameLanguage;
        }
        if (AskList.Children.Count == 0) ShowExamples();
        if (_asking == null) await FindModels();
        AskBox.Focus();
    }

    private async Task<bool> FindModels()
    {
        _assistant ??= _ask.Connect();
        try
        {
            var models = await _assistant.LoadedModels();
            bool was = _busy;
            _busy = true;
            AskModel.ItemsSource = models;
            AskModel.SelectedItem = models.Contains(_ask.Model) ? _ask.Model : models.FirstOrDefault();
            _busy = was;
            AskState.Text = models.Count > 0 ? L.T("Runs on this PC. It can read your data, but not change it.") : L.F("No model is loaded in {0}. Load one there, then click Refresh.", _ask.Name);
            return models.Count > 0;
        }
        catch (AssistantException ex)
        {
            AskModel.ItemsSource = null;
            AskState.Text = ex.Message;
            return false;
        }
    }

    private async void OnAskTurnOn(object sender, RoutedEventArgs e)
    {
        _ask.On = true;
        _ask.Save(AskFile);
        await ShowAsk();
    }

    private async void OnAskTurnOff(object sender, RoutedEventArgs e)
    {
        _asking?.Cancel();
        _ask.On = false;
        _ask.Save(AskFile);
        ForgetAnswers();
        _assistant = null;
        await ShowAsk();
    }

    private async void OnAskServer(object sender, RoutedEventArgs e)
    {
        if (new AskServerWindow(this, _ask).ShowDialog() != true) return;
        _asking?.Cancel();
        _ask.Save(AskFile);
        ForgetAnswers();
        _assistant = null;
        AskModel.ItemsSource = null;
        await ShowAsk();
        if (_ask.On && _asking != null) await FindModels(); // the stopped question is still ending
    }

    private async void OnAskRefresh(object sender, RoutedEventArgs e) => await FindModels();

    private void OnAskModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_busy || AskModel.SelectedItem is not string model) return;
        _ask.Model = model;
        _ask.Save(AskFile);
    }

    private void OnAskLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        string language = AskLanguage.SelectedItem is string s && s != SameLanguage ? s : "";
        if (language == _ask.Language) return;
        _ask.Language = language;
        _ask.Save(AskFile);
    }

    private void OnAskNew(object sender, RoutedEventArgs e)
    {
        _asking?.Cancel();
        ForgetAnswers();
        ShowExamples();
        AskBox.Focus();
    }

    /// <summary>Conversations are never saved; this also drops them from memory.</summary>
    private void ForgetAnswers()
    {
        _assistant?.Forget();
        AskList.Children.Clear();
    }

    private void ShowExamples()
    {
        AskList.Children.Clear();
        AskList.Children.Add(Quiet(L.T("Ask about your entries, for example:"), new(6, 4, 6, 6)));
        foreach (string raw in Examples)
        {
            string text = L.T(raw);
            var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(6, 3, 6, 3) };
            button.Click += async (_, _) => await Ask(text);
            AskList.Children.Add(button);
        }
    }

    private async void OnAskKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers == ModifierKeys.Shift) return;
        e.Handled = true;
        if (_asking == null) await Ask(AskBox.Text);
    }

    private async void OnAskClick(object sender, RoutedEventArgs e)
    {
        if (_asking != null) _asking.Cancel();
        else await Ask(AskBox.Text);
    }

    public async Task Ask(string question)
    {
        question = question.Trim();
        if (question.Length == 0 || _asking != null || !_ask.On) return;
        if (_ledger is not { } ledger) { MessageBox.Show(this, L.T("Open your MoneyApp file first."), Title); return; }
        using var asking = _asking = new CancellationTokenSource();
        AskButton.Content = L.T("Stop");
        try
        {
            if (AskModel.SelectedItem is not string && !await FindModels()) return;
            if (AskModel.SelectedItem is not string model || _assistant is not { } assistant || asking.IsCancellationRequested) return;
            if (AskList.Children.Count > 0 && AskList.Children[0] is TextBlock) AskList.Children.Clear(); // the examples
            AskBox.Text = "";
            var asked = new Border
            {
                Background = Theme.Get("Grid"), CornerRadius = new(8), Padding = new(12, 8, 12, 8), Margin = new(80, 10, 6, 6), HorizontalAlignment = HorizontalAlignment.Right,
                Child = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Get("Ink") },
            };
            AskList.Children.Add(asked);
            var answer = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Get("Ink2"), Margin = new(8, 6, 60, 4), LineHeight = 20, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
            AskList.Children.Add(answer);
            AskScroll.ScrollToEnd();

            var banks = BankAccounts(ledger);
            var tools = new AssistantTools(ledger, banks, _portfolio, DateOnly.FromDateTime(DateTime.Today));
            void Progress(string text, bool isAnswer)
            {
                if (asking.IsCancellationRequested) return;
                bool atEnd = AskScroll.VerticalOffset >= AskScroll.ScrollableHeight - 30;
                answer.Foreground = Theme.Get(isAnswer ? "Ink" : "Ink2");
                if (isAnswer) Write(answer, text, []); else answer.Text = text;
                if (atEnd) AskScroll.ScrollToEnd();
            }
            try
            {
                string text = await assistant.Ask(model, question, _ask.Language, tools, AssistantTools.Definitions(banks.Count > 0, _portfolio != null), Progress, asking.Token);
                if (asking.IsCancellationRequested) { answer.Text = L.T("Stopped."); return; }
                ShowAnswer(answer, text, tools);
            }
            catch (OperationCanceledException) { (answer.Text, answer.Foreground) = (L.T("Stopped."), Theme.Get("Ink2")); }
            catch (AssistantException ex) { (answer.Text, answer.Foreground) = (ex.Message, Theme.Get("Bad")); }
            // the beginning of the answer, not the figures at its end
            AskScroll.UpdateLayout();
            AskScroll.ScrollToVerticalOffset(asked.TranslatePoint(new(0, 0), AskList).Y - 10);
        }
        finally
        {
            _asking = null;
            AskButton.Content = L.T("Ask");
        }
    }

    private void ShowAnswer(TextBlock answer, string text, AssistantTools tools)
    {
        text = Plain(text);
        var doubtful = tools.Unconfirmed(text);
        answer.Foreground = Theme.Get("Ink");
        Write(answer, text, doubtful);
        if (doubtful.Count > 0)
            AskList.Children.Add(new TextBlock
            {
                Text = L.F("⚠ Not confirmed by the app: {0}. The model may have worked these out itself, so do not rely on them.", string.Join(", ", doubtful.Select(d => text.Substring(d.Start, d.Length).Trim()).Distinct())),
                Foreground = Theme.Get("Bad"), TextWrapping = TextWrapping.Wrap, Margin = new(8, 0, 60, 4),
            });
        var copy = new Button { Content = L.T("Copy"), Padding = new(10, 2, 10, 2), Margin = new(8, 2, 0, 6), HorizontalAlignment = HorizontalAlignment.Left, FontSize = 12 };
        copy.Click += (_, _) => { try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.ExternalException) { /* another program is using the clipboard */ } };
        AskList.Children.Add(copy);
        // the same question to the app twice is one figure
        var figures = tools.Evidence.GroupBy(e => (e.Title, e.Value)).Select(g => g.MaxBy(e => e.Rows.Count)!).ToList();
        if (figures.Count == 0) { AskList.Children.Add(Quiet(L.T("The model used no figures from your data for this answer."), new(8, 0, 6, 8))); return; }
        var list = new StackPanel();
        foreach (var f in figures) list.Children.Add(Card(f));
        AskList.Children.Add(new Expander
        {
            Header = figures.Count == 1 ? L.T("Figure from the app") : L.F("{0} figures from the app", figures.Count), Content = list, IsExpanded = figures.Sum(f => f.Rows.Count) <= 12, Margin = new(8, 0, 60, 12),
            MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinWidth = 480,
        });
    }

    private static TextBlock Quiet(string text, Thickness margin) => new() { Text = text, Foreground = Theme.Get("Ink2"), TextWrapping = TextWrapping.Wrap, Margin = margin };

    private Border Card(Evidence f)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        void Row(string name, string value, bool bold)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var weight = bold ? FontWeights.SemiBold : FontWeights.Normal;
            var left = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, FontWeight = weight, Foreground = Theme.Get(bold ? "Ink" : "Ink2"), Margin = new(0, 1, 16, 1) };
            var right = new TextBlock { Text = value, FontWeight = weight, Foreground = Theme.Get("Ink"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 1, 0, 1) };
            System.Windows.Documents.Typography.SetNumeralAlignment(right, FontNumeralAlignment.Tabular);
            Grid.SetRow(left, row);
            Grid.SetRow(right, row);
            Grid.SetColumn(right, 1);
            grid.Children.Add(left);
            grid.Children.Add(right);
        }
        Row(f.Title, f.Value, true);
        foreach (var r in f.Rows) Row(r.Name, r.Value, false);
        var panel = new StackPanel { Children = { grid } };
        if (f.Filter is { } filter)
        {
            var show = new Button { Content = L.T("Show entries"), Margin = new(0, 6, 0, 0), Padding = new(10, 2, 10, 2), HorizontalAlignment = HorizontalAlignment.Left, FontSize = 12 };
            show.Click += (_, _) => ShowBehind(f.Title, filter);
            panel.Children.Add(show);
        }
        return new() { BorderBrush = Theme.Get("Border"), BorderThickness = new(1), CornerRadius = new(6), Padding = new(12, 8, 12, 8), Margin = new(0, 4, 0, 4), Child = panel };
    }

    private void ShowBehind(string title, Func<Transaction, bool> filter)
    {
        PeriodBox.SelectedItem = PeriodBox.Items.Cast<Period>().First(p => p.Name == L.T("All time"));
        ResetFilters();
        (_behind, _behindText) = (filter, title);
        RefreshTransactions();
        Tabs.SelectedItem = TransactionsTab;
    }

    [GeneratedRegex(@"^\s*#{1,6}\s*", RegexOptions.Multiline)] private static partial Regex Heading();
    [GeneratedRegex(@"^(\s*)[-*]\s+", RegexOptions.Multiline)] private static partial Regex Bullet();

    private static string Plain(string text) => Bullet().Replace(Heading().Replace(text, ""), "$1•  ").Replace("`", "");

    /// <summary>Shows **bold** text and marks doubtful numbers. Everything else is plain text, so links stay text, too.</summary>
    private static void Write(TextBlock block, string text, IReadOnlyList<(int Start, int Length)> doubtful)
    {
        if (doubtful.Count == 0) text = Plain(text);
        block.Inlines.Clear();
        bool bold = false;
        int at = 0;
        void Add(int end)
        {
            while (at < end)
            {
                var mark = doubtful.FirstOrDefault(d => d.Start + d.Length > at && d.Start < end);
                bool inside = mark.Length > 0 && mark.Start <= at;
                int stop = mark.Length == 0 ? end : inside ? Math.Min(end, mark.Start + mark.Length) : mark.Start;
                var run = new Run(text[at..stop]) { FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
                if (inside) (run.Foreground, run.TextDecorations, run.ToolTip) = (Theme.Get("Bad"), TextDecorations.Underline, "Not confirmed by the app");
                block.Inlines.Add(run);
                at = stop;
            }
        }
        for (int next; (next = text.IndexOf("**", at, StringComparison.Ordinal)) >= 0;)
        {
            Add(next);
            at = next + 2;
            bold = !bold;
        }
        Add(text.Length);
    }
}
