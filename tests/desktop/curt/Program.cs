using System.IO; using System.Reflection; using System.Windows; using System.Windows.Automation.Peers; using System.Windows.Automation.Provider; using System.Windows.Controls;
using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;
/// <summary>Accounts in several currencies: rates, transfers, corrections, undo. The file goes on to the phone's code and back. Args: folder; or: read, file from the phone.</summary>
class P {
  const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
  static int fails; static MainWindow w = null!; static string shots = "";
  static void Check(string n, bool ok, object? info = null) { if (!ok) fails++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {n} {(ok ? "" : info)}"); }
  static T F<T>(object o, string n) { for (var t = o.GetType(); ; t = t.BaseType!) if (t.GetField(n, Any) is { } f) return (T)f.GetValue(o)!; }
  static void Call(string n, params object?[] a) { try { typeof(MainWindow).GetMethod(n, Any)!.Invoke(w, a); } catch (TargetInvocationException x) { Check(n + " threw " + x.InnerException, false); } }
  static void Idle() => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
  static void Press(Window d, string text) { var b = Find(d).OfType<Button>().First(x => (x.Content as string) == text); b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
  static IEnumerable<DependencyObject> Find(DependencyObject o) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); yield return c; foreach (var x in Find(c)) yield return x; } }
  // opens a dialog and operates it; a safety timer closes it if the test gets stuck
  static void Dialog(Action open, Action<Window> act) {
    bool done = false; var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.ApplicationIdle, (s, _) => { if (done || w.OwnedWindows.Count == 0) return; done = true; var d = w.OwnedWindows[0]; try { act(d); } catch (Exception x) { Check("dialog " + x, false); d.Close(); } }, w.Dispatcher);
    var guard = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Send, (s, _) => { Check("dialog stayed open: " + string.Join(" ", Find(w.OwnedWindows.Count > 0 ? w.OwnedWindows[0] : w).OfType<TextBlock>().Select(t => t.Text).TakeLast(8)), false); foreach (Window d in w.OwnedWindows) d.Close(); }, w.Dispatcher);
    open(); timer.Stop(); guard.Stop(); Idle(); }
  static void Shot(Window v, string n) { v.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); var rt = (FrameworkElement)v.Content; double m = rt.Margin.Left; var bm = new RenderTargetBitmap((int)(rt.ActualWidth + 2 * m), (int)(rt.ActualHeight + 2 * m), 96, 96, PixelFormats.Pbgra32); var dv = new DrawingVisual(); using (var dc = dv.RenderOpen()) { dc.DrawRectangle(v.Background, null, new Rect(0, 0, 3000, 3000)); dc.DrawRectangle(new VisualBrush(rt) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(m, m, rt.ActualWidth, rt.ActualHeight)); } bm.Render(dv); var en = new PngBitmapEncoder(); en.Frames.Add(BitmapFrame.Create(bm)); using var fs = File.Create(Path.Combine(shots, n + ".png")); en.Save(fs); }
  static Ledger L => F<Ledger>(w, "_ledger");
  static decimal Bal(string n) => L.Balances(DateOnly.MaxValue)[n];
  static decimal Worth(string n) => L.Worth(DateOnly.MaxValue)[n];
  static string Text(object d, string n) => F<TextBox>(d, n).Text;
  static void Type(object d, string n, string v) => F<TextBox>(d, n).Text = v;
  static void Pick(object d, string n, string v) { var b = F<ComboBox>(d, n); b.SelectedItem = b.Items.Cast<object>().First(x => x.ToString()!.StartsWith(v)); }
  static RateField Rate(object d) => F<RateField>(d, "_rate");
  static string Problem(object d) => F<TextBlock>(d, "_problem") is { IsVisible: true } t ? t.Text : "";
  static void Entry(int type, string amount, string from, string to, string category, Action<Window> more) => Dialog(() => Call("OnNewEntry", null, null), d => {
    F<ComboBox>(d, "_type").SelectedIndex = type; Type(d, "_amount", amount); if (from != "") F<ComboBox>(d, "_from").SelectedItem = from; if (to != "") F<ComboBox>(d, "_to").SelectedItem = to; F<ComboBox>(d, "_category").Text = category; more(d); if (d.IsVisible) Press(d, "Save"); });
  static void Account(string name, string currency, string balance, string rate, Action<Window>? more = null) => Dialog(() => Call("OnAddAccount", null, null), d => {
    Type(d, "_name", name); Pick(d, "_currency", currency); Type(d, "_balance", balance); more?.Invoke(d); if (rate != "") Type(Rate(d), "_text", rate); Press(d, "Save"); });
  static void Dump(string to) => File.WriteAllText(to, System.Text.Json.JsonSerializer.Serialize(new { balances = L.Balances(DateOnly.MaxValue), worth = L.Worth(DateOnly.MaxValue), expense = L.Sum(L.Periods().First(p => p.Name == L_("All time")), Flow.Expense) }));
  static string L_(string s) => MoneyAppDesktop.L.T(s);

  [STAThread] static int Main(string[] a) {
    Console.OutputEncoding = System.Text.Encoding.UTF8; const string pw = "test-password-123"; bool reading = a[0] == "read"; shots = reading ? "" : a[0];
    var en = System.Globalization.CultureInfo.GetCultureInfo("en-US"); System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentCulture = en;
    if (reading && !File.Exists(a[1])) { Check("a file from the phone", false, a[1]); return 1; }
    if (reading) { var l = BackupFile.Load(a[1], pw); var b = l.Balances(DateOnly.MaxValue);
      Check("the phone's entries", b["Wallet"] == 0.52m && b["Tokens"] == 5.123456m && l.Rates.Of("Tokens") == "ABC", string.Join(", ", b)); Check("the phone's rates", l.Rates.Rate("BTC", DateOnly.MaxValue)?.Rate == 90000 && l.Rates.Rate("ABC", DateOnly.MaxValue)?.Rate == 0.00000012m);
      string copies = Path.GetDirectoryName(a[1])! + "/curt-copies"; var change = l.Categories.Keys.First(k => !k.Contains('\n')); var info = l.Categories.Info(change);
      BackupFile.Save(a[1], pw, [Edit.Of(new CategoryChange(change, info, info with { English = "Renamed" })), Edit.Of(new RecordChange("x|1", null, new System.Text.Json.Nodes.JsonObject { ["source"] = "x", ["type"] = "Unknown", ["broker"] = "B", ["when"] = "2026-12-01T10:00:00", ["isin"] = "", ["name"] = "", ["shares"] = "0", ["cash"] = "0", ["fee"] = "0", ["tax"] = "0", ["price"] = "0", ["value"] = "0", ["partner"] = "", ["partnerAccount"] = "", ["text"] = "", ["planned"] = false, ["original"] = new System.Text.Json.Nodes.JsonObject() }))], copies);
      Check("other changes keep the currencies", BackupFile.Load(a[1], pw) is var again && again.Balances(DateOnly.MaxValue)["Wallet"] == 0.52m && again.Records.Count == 1); Console.WriteLine($"failures {fails}"); return fails; }

    foreach (var (t, n, v) in new (string, int, decimal?)[] { ("0,00012345", 8, .00012345m), ("1.234", 8, 1.234m), ("1.234,5", 8, 1234.5m), ("1.234.567", 8, 1234567), ("0.123456789", 8, null), ("100000000", 8, null), ("12,5", 2, 12.5m), ("1.234", 2, 1234), ("x", 8, null) }) Check($"amount '{t}' with {n} decimals", AmountText.Parse(t, n) == v, AmountText.Parse(t, n));
    foreach (var (t, k, p, v) in new (string, decimal?, string, decimal?)[] { ("1,085", null, ",", 1.085m), ("1.085", null, ",", 1085), ("1.085", 1.1m, ",", 1.085m), ("88.000", 90000, ".", 88000), ("88.000,5", null, ".", 88000.5m), ("0", 1, ",", null), ("0,000", 1, ",", null), ("-1", 1, ",", null), ("abc", 1, ",", null) }) Check($"rate '{t}'", RateText.Parse(t, k, p) == v, RateText.Parse(t, k, p));
    Check("rates for the file", string.Join(" ", new[] { 0.0061m, 0.000000001m, 88000.5m, 1m / 3, 123456789012m }.Select(RateText.ForFile)) == "0.0061 0.000000001 88000.5 0.3333333333 123456789000", string.Join(" ", new[] { 1m / 3, 123456789012m }.Select(RateText.ForFile)));
    string box = Path.GetFullPath(Path.Combine(shots, "currencies.moneyapp")); File.Delete(box); BackupFile.Create(box, pw, "EUR", "Giro", 10000);
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (_, x) => { Check("UI " + x.Exception, false); x.Handled = true; };
    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) => { if (o is Window { Owner: not null } d) d.Left = -6000; }));
    Theme.Apply(app, false);
    w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false }; typeof(MainWindow).GetField("_bankRestored", Any)!.SetValue(w, true); typeof(MainWindow).GetField("_password", Any)!.SetValue(w, pw); w.Show(); w.Load(box); Idle();
    var undo = F<Stack<IReadOnlyList<Edit>>>(w, "_undo"); var button = (Button)w.FindName("RatesButton");
    try {
      Check("nothing about rates with one currency", !button.IsVisible && ((DataGridColumn)w.FindName("WorthColumn")).Visibility != Visibility.Visible);
      Account("Dollars", "USD", "0", "", d => { Press(d, "Save"); Check("a rate is needed", Problem(d).Contains("exchange rate"), Problem(d)); Check("dollars are quoted per euro", (string)F<Button>(Rate(d), "_swap").Content == "1 EUR =", F<Button>(Rate(d), "_swap").Content); Type(Rate(d), "_text", "1.25"); });
      Account("Wallet", "BTC", "0.5", "80,000", d => Shot(d, "cur-account")); Check("a coin with its value", Bal("Wallet") == 0.5m && Worth("Wallet") == 40000, Worth("Wallet"));
      Account("Vault", "Other currency", "2", "", d => { Type(d, "_code", "x"); Press(d, "Save"); Check("the code is checked", Problem(d).Contains("short code"), Problem(d)); Type(d, "_code", "xgo"); Type(d, "_codeName", "Gold coins"); Type(Rate(d), "_text", "3000"); });
      Check("own currency", Bal("Vault") == 2 && Worth("Vault") == 6000 && L.Rates.Title("XGO") == "XGO – Gold coins", L.Rates.Title("XGO")); Check("rates are offered now", button.Visibility == Visibility.Visible && L.OtherCurrencies.SequenceEqual(["BTC", "USD", "XGO"]));

      Entry(2, "1000", "Giro", "Dollars", "Transfer", d => { Check("received amount from the last rate", Text(d, "_got") == "1250.00", Text(d, "_got")); Type(Rate(d), "_text", "1.2"); Check("a new rate changes it", Text(d, "_got") == "1200.00", Text(d, "_got")); Shot(d, "cur-transfer"); Type(d, "_got", "1190"); Check("or the amount gives the rate", Text(Rate(d), "_text") == "1.19", Text(Rate(d), "_text")); });
      Check("both balances", Bal("Giro") == 9000 && Bal("Dollars") == 1190 && Worth("Dollars") == 1000, $"{Bal("Giro")} {Bal("Dollars")} {Worth("Dollars")}");
      Entry(2, "595", "Dollars", "Wallet", "Transfer", d => { Type(d, "_got", "0.005"); Check("between two others", F<TextBlock>(d, "_worth").Text.Contains("500.00"), F<TextBlock>(d, "_worth").Text); });
      Check("the coin follows its new rate", Bal("Wallet") == 0.505m && Worth("Wallet") == 50500, Worth("Wallet"));
      Entry(0, "119", "Dollars", "", "Groceries", d => { Check("an expense is valued", F<TextBlock>(d, "_worth").Text.Contains("100.00") && F<TextBlock>(d, "_worth").Text.Contains("Your rate of"), F<TextBlock>(d, "_worth").Text); Shot(d, "cur-expense"); F<Button>(Rate(d), "_swap").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Check("the rate can be turned round", (string)F<Button>(Rate(d), "_swap").Content == "1 USD ="); });
      decimal Spent() => L.Sum(L.Periods()[2], Flow.Expense); Check("reports are in euros", Spent() == 100, Spent());
      Dialog(() => Call("OnRates", null, null), d => { Shot(d, "cur-rates"); Type(Find(d).OfType<RateField>().ElementAt(1), "_text", "2"); Press(d, "Save"); }); Check("a new rate values the balance, not past expenses", Worth("Dollars") == 238 && Spent() == 100, $"{Worth("Dollars")} {Spent()}");
      var row = ((DataGrid)w.FindName("Accounts")).Items.Cast<AccountRow>().First(r => r.Name == "Dollars"); Check("list of accounts", row is { Balance: 476, Worth: 238 } && row.BalanceText.Contains("$476.00"), row); w.UpdateLayout(); Shot(w, "cur-main");
      var months = L.Months(L.Periods()[1]); Check("the curve ends at the total", months[^1].NetWorth == L.Worth(L.Last).Values.Sum(), months[^1].NetWorth);
      var food = L.Entries.Single(t => t.Category == "Groceries"); Dialog(() => Call("EditEntry", food, null, null), d => { Type(d, "_note", "Lunch"); Press(d, "Save"); }); Check("changing a note keeps the value", L.Entries.Single(t => t.Uid == food.Uid) is { Amount: 100, FromAmount: 119, Note: "Lunch" });
      var trade = L.Entries.Single(t => t.To == "Dollars"); Dialog(() => Call("EditEntry", trade, null, null), d => { Check("an entry shows its own rate", Text(d, "_got") == "1190.00" && Text(Rate(d), "_text") == "1.19", Text(Rate(d), "_text")); d.Close(); });

      var accounts = (DataGrid)w.FindName("Accounts"); accounts.SelectedItem = accounts.Items.Cast<AccountRow>().First(x => x.Name == "Wallet"); Dialog(() => Call("OnCorrectBalance", null, null), d => { Type(d, "_balance", "0.51"); Press(d, "Save"); }); Check("correction in the coin", Bal("Wallet") == 0.51m && Worth("Wallet") == 51000, Bal("Wallet"));
      string state() => string.Join(",", L.Balances(DateOnly.MaxValue)) + string.Join(",", L.Worth(DateOnly.MaxValue)); string then = state(); int steps = undo.Count;
      Entry(0, "10", "Dollars", "", "Groceries", d => Type(Rate(d), "_text", "4")); Check("rate saved with the entry", undo.Count == steps + 1 && Worth("Dollars") != 238); Call("OnUndo", null, null); Check("undo also takes the rate back", state() == then, state());
      Account("Yen", "JPY", "10000", "160"); Call("OnUndo", null, null); Check("undo of an account", !L.Balances(DateOnly.MaxValue).ContainsKey("Yen") && L.Rates.Of("Yen") == "" && state() == then);
      Account("Yen", "EUR", "5", ""); Check("the name can be used for another currency", Bal("Yen") == 5 && Worth("Yen") == 5); Call("OnUndo", null, null);

      // the bank check works in the account's own currency
      var rates = L.Rates; var day = DateOnly.FromDateTime(DateTime.Today); var filled = rates.Fill(new(day, 0, "x", "", "Dollars", "Wallet", ""), "Dollars", 200); Check("a booking in dollars", filled is { Amount: 100, FromAmount: 200, ToAmount: 0.001m }, filled);
      var fixedOne = rates.Correct(NewEntry.Of(food), "Dollars", 238); Check("another amount keeps the entry's rate", fixedOne is { Amount: 200, FromAmount: 238 }, fixedOne); Check("one side of a transfer", rates.Correct(NewEntry.Of(trade), "Dollars", 1200) is { Amount: 1000, ToAmount: 1200 }); Check("without other currencies nothing else changes", rates.Correct(new(day, 5, "x", "", "Giro", "", ""), "Giro", 7) == new NewEntry(day, 7, "x", "", "Giro", "", ""));
      try { BackupFile.Save(box, pw, [new(null, new(day, 5, "x", "", "Giro", "", "") { FromAmount = 5 })], Path.Combine(shots, "curt-copies")); Check("an amount for the wrong account is refused", false); } catch (InvalidDataException) { Check("an amount for the wrong account is refused", true); }
      var csv = MainWindow.ToCsv(L.Entries); Check("CSV has both", csv.Contains("From currency") && csv.Contains("\"0.005\",\"BTC\""), csv); Check("CSV unchanged otherwise", !MainWindow.ToCsv(L.Entries.Where(t => t.FromCode.Length + t.ToCode.Length == 0)).Contains("From currency"));
      ((TabControl)w.FindName("Tabs")).SelectedItem = w.FindName("TransactionsTab"); Idle(); Shot(w, "cur-transactions");
      Dump(Path.Combine(shots, "currencies.json"));
    } catch (Exception x) { Check("stopped " + x, false); }
    w.Close(); Console.WriteLine($"failures {fails}"); return fails;
  }
}
