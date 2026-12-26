using System.Globalization; using System.IO; using System.Windows; using System.Windows.Controls;
using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;
class P {
  static int fails = 0;
  static void Check(string n, object a, object b) { bool ok = a.Equals(b); if (!ok) fails++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {n}: {a}{(ok ? "" : " expected " + b)}"); }
  [STAThread] static int Main(string[] a) {
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var l = CsvImporter.Load(a[0]);
    using var want = System.Text.Json.JsonDocument.Parse(File.ReadAllText(a[6])); decimal Want(System.Text.Json.JsonElement e, string n) => e.GetProperty(n).GetDecimal(); var x = want.RootElement;
    Check("entries", l.Entries.Count, x.GetProperty("entries").GetInt32()); Check("skipped", l.Skipped, 0);
    var b = l.Balances(l.Last); Check("total", b.Values.Sum(), Want(x, "total")); foreach (var account in x.GetProperty("balances").EnumerateObject()) Check(account.Name, b[account.Name], account.Value.GetDecimal());
    var exp = x.GetProperty("years").EnumerateObject().ToDictionary(y => y.Name, y => (Want(y.Value, "income"), Want(y.Value, "expense"), Want(y.Value, "invested")));
    var grouped = BackupFile.Load(a[4], a[5]); // the same entries with groups, which a CSV export does not have
    foreach (var p in l.Periods()) {
      if (exp.TryGetValue(p.Name, out var e)) { Check(p.Name+" income", grouped.Sum(p,Flow.Income), e.Item1); Check(p.Name+" expense", grouped.Sum(p,Flow.Expense), e.Item2); Check(p.Name+" invested", grouped.Sum(p,Flow.Investment), e.Item3); }
      var m = l.Months(p); Check(p.Name+" month-end = balance", m[^1].NetWorth, l.Balances(p.To).Values.Sum());
      Check(p.Name+" months add up", m.Sum(x=>x.Income), l.Sum(p,Flow.Income));
    }
    var rows = CsvImporter.Parse("a,\"b,\"\"c\"\"\nd\",e\r\nf,,\n"); Check("csv quoting", rows[0][1], "b,\"c\"\nd"); Check("csv rows", rows.Count, 2); Check("csv empty fields", rows[1].Count, 3);
    try { var old = CsvImporter.Load(a[1]); Console.WriteLine($"old file: {old.Entries.Count} entries, {old.Skipped} skipped, {old.First} to {old.Last}"); } catch (Exception bad) { fails++; Console.WriteLine("FAIL old file: " + bad.Message); }
    try { CsvImporter.Load(a[2]); fails++; Console.WriteLine("FAIL: .db accepted"); } catch (InvalidDataException) { Console.WriteLine("ok   .db rejected"); }
    var m2 = BackupFile.Load(a[4], a[5]);
    Check("backup entries", m2.Entries.Count, l.Entries.Count);
    var kinds = m2.All.OrderBy(t=>t.Id).Zip(l.All.OrderBy(t=>t.Id)).Where(z => z.First.Kind != z.Second.Kind).ToList();
    Check("only the groups change what entries count as", kinds.Count > 0 && kinds.All(z => z.First.Category == "Erstattungen" && z.First.Kind == Kind.Refund && z.Second.Kind == Kind.Income || z.First.Category == "Geldanlage" && z.First.Kind == Kind.Investment && z.Second.Kind == Kind.Expense), true);
    Check("backup identical", m2.All.OrderBy(t=>t.Id).Zip(l.All.OrderBy(t=>t.Id)).Count(z => z.First with { Kind = z.Second.Kind, Date = z.Second.Date, Category = z.First.Kind == Kind.Opening ? z.Second.Category : z.First.Category, Subcategory = z.First.Kind == Kind.Opening ? z.Second.Subcategory : z.First.Subcategory } != z.Second || (z.First.Kind != Kind.Opening && z.First.Date != z.Second.Date)), 0);
    Check("backup total", m2.Balances(m2.Last).Values.Sum(), l.Balances(l.Last).Values.Sum());
    try { BackupFile.Load(a[4], "wrong"); fails++; Console.WriteLine("FAIL wrong password accepted"); } catch (WrongPasswordException) { Console.WriteLine("ok   wrong password rejected"); }
    try { BackupFile.Load(a[0], "x"); fails++; Console.WriteLine("FAIL csv accepted as backup"); } catch (InvalidDataException) { Console.WriteLine("ok   non-backup rejected"); }
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
    app.DispatcherUnhandledException += (_, x) => { fails++; Console.WriteLine("UI EXCEPTION " + x.Exception); x.Handled = true; };
    // App.OnStartup never runs here because app.Run is not called
    foreach (bool dark in new[]{false,true}) {
      Theme.Apply(app, dark);
      var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
      w.Show(); w.Load(a[0]); var tabs = (TabControl)w.FindName("Tabs"); var box = (ComboBox)w.FindName("PeriodBox");
      void Shot(string n) { for (int i=0;i<3;i++) w.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle); Thread.Sleep(350); w.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
        var root = (FrameworkElement)w.Content; var r = new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32); r.Render(root);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(r)); using var f = File.Create(Path.Combine(a[3], (dark?"dark-":"light-")+n+".png")); enc.Save(f); }
      Shot("0-overview");
      if (!dark) { SavedPassword.Write(a[5]); w.Load(a[4]); ((TextBlock)w.FindName("Status")).Text = ""; Shot("guide"); w.Load(a[0]); } // with groups and without the path
      if (dark) { tabs.SelectedIndex = 2; Shot("2-categories"); }
      else { for (int i=1;i<tabs.Items.Count;i++) { tabs.SelectedIndex=i; Shot(i+"-tab"); }
        void Check(string what, bool ok, object? got = null) { if (!ok) fails++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(ok ? "" : $": {got}")}"); }
        // the top of the overview is about now; the period counts for everything below it and is the same on all tabs that use it
        static IEnumerable<ComboBox> Boxes(DependencyObject o) => LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().SelectMany(c => c is ComboBox b ? [b] : Boxes(c));
        string Now() => string.Join(" | ", ((ItemsControl)w.FindName("HeroTiles")).Items.Cast<Tile>()); string Below() => string.Join(" | ", ((ItemsControl)w.FindName("Tiles")).Items.Cast<Tile>());
        var all = tabs.Items.Cast<TabItem>().Select(t => Boxes(t).Where(b => b.ItemsSource is IReadOnlyList<Period>).ToList()).ToList();
        Check("the first four tabs show the period, the others do not", all.Select(b => b.Count).SequenceEqual([1, 1, 1, 1, 0, 0, 0]), string.Join(",", all.Select(b => b.Count)));
        var (now, below, last) = (Now(), Below(), box.Items.Count - 1); all[2][0].SelectedIndex = last;
        Check("a period chosen on one tab counts on all", all.Take(4).All(b => b[0].SelectedIndex == last), string.Join(",", all.Take(4).Select(b => b[0].SelectedIndex)));
        Check("an earlier period changes only what is below", Now() == now && Below() != below, Now());
        w.Load(a[0]); Check("the period stays after loading again", all.Take(4).All(b => b[0].SelectedIndex == last), string.Join(",", all.Take(4).Select(b => b[0].SelectedIndex)));
        tabs.SelectedIndex = 0; ((ComboBox)w.FindName("ChartBox")).SelectedIndex = 1; Shot("6-earlier"); ((ComboBox)w.FindName("ChartBox")).SelectedIndex = 0;
        // entries from outside the period are shown without changing it
        bool Seen(string n) => ((UIElement)w.FindName(n)).Visibility == Visibility.Visible; var list = (DataGrid)w.FindName("Transactions"); var nov = new DateOnly(2026, 11, 1);
        w.ShowTransactions(month: nov); Check("a month outside the period", list.Items.Count > 0 && list.Items.Cast<Transaction>().All(t => t.Date.Year == 2026 && t.Date.Month == 11) && box.SelectedIndex == last && Seen("WideButton") && !Seen("TransactionsPeriod"), list.Items.Count); Shot("7-outside");
        ((Button)w.FindName("WideButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Check("back to the period", list.Items.Count > 0 && list.Items.Cast<Transaction>().All(t => ((Period)box.SelectedItem).Contains(t.Date)) && !Seen("WideButton") && Seen("TransactionsPeriod"));
        w.ShowTransactions(month: nov); box.SelectedIndex = 0; Check("choosing a period ends it", !Seen("WideButton") && list.Items.Cast<Transaction>().Any(t => t.Date.Month != 11));
        w.ShowTransactions(month: nov); Check("a month inside the period needs nothing", list.Items.Count > 0 && !Seen("WideButton"));
        tabs.SelectedItem = w.FindName("HistoryTab"); var history = (ComboBox)w.FindName("HistoryBox"); Check("history by month, with the period", Seen("MonthsGrid") && Seen("HistoryPeriod") && !Seen("YearsGrid"));
        history.SelectedIndex = 1; Check("history by year, without it", !Seen("MonthsGrid") && !Seen("HistoryPeriod") && Seen("YearsGrid") && Seen("YearsNote") && ((DataGrid)w.FindName("YearsGrid")).Items.Count > 4); Shot("3-years"); history.SelectedIndex = 0;
        box.SelectedIndex = 2; tabs.SelectedIndex = 0; Shot("6-alltime");
        var cats = (DataGrid)w.FindName("Categories"); cats.SelectedIndex = cats.Items.Count - 1; tabs.SelectedIndex = 2; Shot("8-refunds");
        ((ComboBox)w.FindName("FlowBox")).SelectedIndex = 2; Shot("9-invest");
        w.ShowTransactions(Kind.Expense, "Essen und Trinken", "Lebensmittel", null, new DateOnly(2026,11,1));
        Shot("7-drill"); Console.WriteLine(((TextBlock)w.FindName("FilterSummary")).Text); 
        ((TextBox)w.FindName("SearchBox")).Text = "lebensm"; Console.WriteLine("search: "+((TextBlock)w.FindName("FilterSummary")).Text); }
      w.Close();
    }
    Console.WriteLine($"culture {CultureInfo.CurrentCulture.Name}; failures {fails}"); return fails;
  }
}
