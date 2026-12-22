using System.IO; using System.Reflection; using System.Windows; using System.Windows.Automation.Peers; using System.Windows.Automation.Provider; using System.Windows.Controls;
using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;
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
    var guard = new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Send, (s, _) => { Check("dialog stayed open: " + string.Join(" ", Find(w.OwnedWindows.Count > 0 ? w.OwnedWindows[0] : w).OfType<TextBlock>().Select(t => t.Text).TakeLast(8)), false); foreach (Window d in w.OwnedWindows) d.Close(); }, w.Dispatcher);
    open(); timer.Stop(); guard.Stop(); Idle(); }
  static void Shot(Window v, string n) { v.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); var rt = (FrameworkElement)v.Content; double m = rt.Margin.Left; var bm = new RenderTargetBitmap((int)(rt.ActualWidth + 2 * m), (int)(rt.ActualHeight + 2 * m), 96, 96, PixelFormats.Pbgra32); var dv = new DrawingVisual(); using (var dc = dv.RenderOpen()) { dc.DrawRectangle(v.Background, null, new Rect(0, 0, 3000, 3000)); dc.DrawRectangle(new VisualBrush(rt) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(m, m, rt.ActualWidth, rt.ActualHeight)); } bm.Render(dv); var en = new PngBitmapEncoder(); en.Frames.Add(BitmapFrame.Create(bm)); using var fs = File.Create(Path.Combine(shots, n + ".png")); en.Save(fs); }
  [STAThread] static int Main(string[] a) {
    Console.OutputEncoding = System.Text.Encoding.UTF8; string box = a[0]; shots = a[1]; var bankFiles = a[2..]; const string pw = "test-password-123";
    foreach (var (t, v) in new (string, decimal?)[] { ("12,50", 12.5m), ("12.5", 12.5m), ("1.234,56", 1234.56m), ("1,234.56", 1234.56m), ("1.234", 1234), ("0,07", .07m), ("1 500", 1500), ("", null), ("12,345,6", null), ("1.2.3", null), ("-5", null), ("abc", null) }) Check($"amount '{t}'", AmountText.Parse(t) == v, AmountText.Parse(t));
    Check("signed amount", AmountText.ParseSigned("-1.234,50") == -1234.5m && AmountText.ParseSigned("−2") == -2);
    string copies = (string)typeof(MainWindow).GetMethod("SettingsFile", Any)!.Invoke(null, ["copies"])!; bool had = Directory.Exists(copies); var existing = had ? Directory.GetFiles(copies).ToHashSet() : [];
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (_, x) => { Check("UI " + x.Exception, false); x.Handled = true; };
    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) => { if (o is Window { Owner: not null } d) d.Left = -6000; })); // keep test dialogs off the screen
    Theme.Apply(app, false);
    w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false }; typeof(MainWindow).GetField("_bankRestored", Any)!.SetValue(w, true);
    typeof(MainWindow).GetField("_password", Any)!.SetValue(w, pw); w.Show(); w.Load(box); w.LoadBank(bankFiles, remember: false); Idle(); Shot(w, "edit-bank");
    Ledger L() => F<Ledger>(w, "_ledger"); BankResult R() => F<BankResult>(w, "_result"); decimal Bal(string n) => L().Balances(DateOnly.MaxValue)[n];
    var grid = (DataGrid)w.FindName("Findings"); var tx = (DataGrid)w.FindName("Transactions"); int n0 = L().Entries.Count; var start = L().All.ToList(); decimal visa = Bal("Blaue Karte"), giro = Bal("Girokonto");
    try {
      // wrong accounts, date, amount: the bank's values are filled in, saving is enough
      int steps = R().Findings.Count(f => f.Issue is Issue.Account or Issue.Date or Issue.Amount); Check("the planned mistakes are found", steps == 5, steps); const decimal moved = 91.15m, typo = 9; // see tests/sample.mjs
      foreach (var issue in new[] { Issue.Account, Issue.Date, Issue.Amount }) for (int left = R().Findings.Count(f => f.Issue == issue); left > 0; left--) {
        grid.SelectedItem = R().Findings.First(f => f.Issue == issue);
        Dialog(() => Call("OnCorrectFinding", null, null), d => { if (left == 1) Shot(d, "edit-" + issue); Press(d, "Save"); });
        Check($"{issue} corrected, {left - 1} left", R().Findings.Count(f => f.Issue == issue) == left - 1, R().Findings.Count(f => f.Issue == issue)); }
      Check("money moved between accounts", Bal("Blaue Karte") == visa + moved && Bal("Girokonto") == giro - moved - typo, $"{Bal("Blaue Karte") - visa} {Bal("Girokonto") - giro}");
      int undo = F<System.Collections.ICollection>(w, "_undo").Count; Check("a step to undo for each", undo == steps, undo);
      // a missing booking with a new category
      var miss = R().Findings.First(f => f.Issue == Issue.Missing && f.BankText.Contains("Buchversand")); grid.SelectedItem = miss;
      Dialog(() => Call("OnCorrectFinding", null, null), d => { Press(d, "Save"); Check("category required", w.OwnedWindows.Count == 1); F<ComboBox>(d, "_category").Text = "Neues"; F<ComboBox>(d, "_sub").Text = "Probe"; Press(d, "Save"); });
      Check("missing one added with new category", L().Entries.Any(t => t.Category == "Neues" && t.Subcategory == "Probe" && t.To == "Girokonto" && t.Kind == Kind.Income) && R().Findings.All(f => f.Key != miss.Key));
      // plain new entry, keeping filters
      ((TextBox)w.FindName("SearchBox")).Text = "Lebensmittel"; int shown = tx.Items.Count;
      Dialog(() => Call("OnNewEntry", null, null), d => { F<TextBox>(d, "_amount").Text = "12,50"; F<ComboBox>(d, "_category").Text = "Essen und Trinken"; F<ComboBox>(d, "_sub").Text = "Lebensmittel"; Check("usual account suggested", (string)F<ComboBox>(d, "_from").SelectedItem == "Blaue Karte", F<ComboBox>(d, "_from").SelectedItem); Shot(d, "edit-new"); Press(d, "Save"); });
      Check("newest first after reload", ((Transaction)tx.Items[0]).Date >= ((Transaction)tx.Items[^1]).Date); Check("new entry shown, filter kept", tx.Items.Count == shown + 1 && tx.SelectedItem is Transaction { Amount: 12.5m } && ((TextBox)w.FindName("SearchBox")).Text == "Lebensmittel", $"{shown} {tx.Items.Count} {tx.SelectedItem}");
      var fresh = (Transaction)tx.SelectedItem; Check("number follows", fresh.Id == L().All.Max(t => t.Id));
      Dialog(() => Call("OnEditEntry", null, null), d => { F<ComboBox>(d, "_type").SelectedIndex = 2; Check("transfer category", F<ComboBox>(d, "_category").Text == "Umbuchung", F<ComboBox>(d, "_category").Text); Press(d, "Save"); Check("target account required", w.OwnedWindows.Count == 1); F<ComboBox>(d, "_to").SelectedItem = "Cash"; Press(d, "Save"); });
      Check("turned into a transfer", L().Entries.Single(t => t.Uid == fresh.Uid) is { Kind: Kind.Transfer, To: "Cash" }); ((TextBox)w.FindName("SearchBox")).Text = "";
      tx.SelectedItem = L().Entries.Single(t => t.Uid == fresh.Uid); Dialog(() => Call("OnEditEntry", null, null), d => Press(d, "Delete")); Check("deleted", L().Entries.All(t => t.Uid != fresh.Uid));
      Call("OnUndo", null, null); Check("deletion undone", L().Entries.Any(t => t.Uid == fresh.Uid && t.Kind == Kind.Transfer));
      // balances
      var sums = L().Sum(L().Periods()[2], Flow.Expense); var accounts = (DataGrid)w.FindName("Accounts"); accounts.SelectedItem = accounts.Items.Cast<AccountRow>().First(x => x.Name == "Girokonto");
      Dialog(() => Call("OnCorrectBalance", null, null), d => { F<TextBox>(d, "_balance").Text = "2.345,67"; Shot(d, "edit-balance"); Press(d, "Save"); }); Check("balance corrected", Bal("Girokonto") == 2345.67m && L().Sum(L().Periods()[2], Flow.Expense) == sums, Bal("Girokonto"));
      accounts.SelectedItem = accounts.Items.Cast<AccountRow>().First(x => x.Name == "Cash"); Dialog(() => Call("OnCorrectBalance", null, null), d => { F<TextBox>(d, "_balance").Text = "-20000"; Press(d, "Save"); }); Check("negative balance", Bal("Cash") == -20000m, Bal("Cash"));
      Dialog(() => Call("OnAddAccount", null, null), d => { F<TextBox>(d, "_name").Text = "Cash"; F<TextBox>(d, "_balance").Text = "5"; Press(d, "Save"); Check("duplicate account refused", w.OwnedWindows.Count == 1); F<TextBox>(d, "_name").Text = "Test"; Press(d, "Save"); }); Check("account added", Bal("Test") == 5);
      // another device changes the entry meanwhile
      var victim = L().Entries.Single(t => t.Uid == fresh.Uid); string side = Path.Combine(shots, "side"); BackupFile.Save(box, pw, [new(NewEntry.Of(victim), NewEntry.Of(victim) with { Amount = 99 })], side); File.SetLastWriteTimeUtc(box, DateTime.UtcNow.AddSeconds(5));
      var held = File.ReadAllBytes(box); try { BackupFile.Save(box, pw, [new(NewEntry.Of(victim), null)], side); Check("conflict", false); } catch (InvalidDataException x) { Check("conflict refused, file untouched", x.Message.Contains("another device") && held.AsSpan().SequenceEqual(File.ReadAllBytes(box))); }
      Call("OnReturn", null, EventArgs.Empty); Check("outside change picked up", L().Entries.Single(t => t.Uid == fresh.Uid).Amount == 99);
      BackupFile.Save(box, pw, [new(NewEntry.Of(victim) with { Amount = 99 }, NewEntry.Of(victim))], side); Call("OnReturn", null, EventArgs.Empty); Call("OnReload", null, null);
      Shot(w, "edit-after"); ((TabControl)w.FindName("Tabs")).SelectedIndex = 0; Idle(); Thread.Sleep(300); Shot(w, "edit-overview"); ((TabControl)w.FindName("Tabs")).SelectedIndex = 1; Idle(); Shot(w, "edit-transactions");
      File.Copy(box, box + ".changed", true); // for the phone's code
      for (int i = 0; i < 40 && F<System.Collections.ICollection>(w, "_undo").Count > 0; i++) Call("OnUndo", null, null);
      var end = L().All.ToList(); Check("undoing everything restores the data", end.Count == start.Count && end.ToHashSet().SetEquals(start), $"{start.Count} {end.Count} {string.Join(" / ", end.Except(start).Take(3))}");
      int kept = Directory.GetFiles(copies).Count(f => !existing.Contains(f)); Check("copies limited", kept is > 0 and <= 31, kept);
    } catch (Exception x) { Check(x.ToString(), false); }
    foreach (var f in Directory.GetFiles(copies)) if (!existing.Contains(f)) File.Delete(f); if (!had) Directory.Delete(copies); // only what this test made
    Console.WriteLine($"failures {fails}"); w.Close(); return fails; } }
