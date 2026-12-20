using System.Globalization; using System.IO; using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;
class P { [STAThread] static int Main(string[] a) {
  Console.OutputEncoding = System.Text.Encoding.UTF8; CultureInfo I = CultureInfo.InvariantCulture; var l = CsvImporter.Load(a[0]); string shots = a[1]; string[] br = [a[2], a[3]], bk = [a[4], a[5]];
  var p = Portfolio.Load(br); Console.WriteLine($"moves {p.Moves.Count} skipped {p.Skipped}; again with overlap {Portfolio.Load([.. br, br[0]]).Moves.Count}");
  foreach (var h in p.Holdings.OrderBy(h => h.Broker).ThenBy(h => h.Isin)) Console.WriteLine(string.Create(I, $"H|{h.Broker}|{h.Isin}|{h.Shares:0.######}|{h.Cost:0.00}|{h.Realised:0.00}|{h.Dividends:0.00}|{(h.Estimated ? "est" : "")}|{h.Name}"));
  foreach (var b in p.Brokers) Console.WriteLine(p.Summary(b, l));
  var bank = BankImporter.Load(bk); var acc = BankCheck.BestAccount(l, bank); var (known, ibans) = MainWindow.Proofs(l, [(bank, acc)], p); Console.WriteLine("ibans " + string.Join(",", ibans.Values));
  foreach (var (name, data) in new[] { (acc, bank), ("Wald Depot", p.TransfersOf("Wald Depot")!), ("Sonnen Broker", p.TransfersOf("Sonnen Broker")!) }) {
    var r = BankCheck.Run(l, data, name, known, ibans); Console.WriteLine($"=== {name}: {r.Matched} of {data.Bookings.Count}; " + string.Join(", ", r.Findings.GroupBy(f => f.Title).Select(g => $"{g.Key} {g.Count()}")));
    var rows = MainWindow.MissingRows(l, r, r.Findings.Where(f => f.Issue == Issue.Missing)); Console.WriteLine($"  suggestions {rows.Count(x => x.Ready)} of {rows.Count}");
    foreach (var f in r.Findings.Where(f => f.Issue is Issue.Account or Issue.NotAtBank or Issue.Amount or Issue.Date || f.Other != null || name != acc)) { var q = f.Issue == Issue.Missing ? MainWindow.MissingRows(l, r, [f])[0].Choice?.Text ?? "?" : f.Entries.Count == 1 ? MainWindow.Proposal(f, name, l) is var e ? $"{e.From}→{e.To} {e.Category}" : "" : ""; Console.WriteLine($"  {f.When:dd.MM.yy} {f.Title,-16} {f.BankAmount,9} {f.AppAmount,9} | {(f.BankText.Length > 30 ? f.BankText[..30] : f.BankText)} | {f.AppText} | {f.Hint} | => {q}"); } }
  { // RETTEST
    var d = new DateOnly(2026, 5, 25); Booking Bk(decimal m, string r, string x = "", int o = 0) => new(d.AddDays(o), d.AddDays(o), m, "X", "p", 0, $"X End-to-End-Ref.: {r} Kundenreferenz: 1 {x}", $"{m}{r}{x}{o}");
    Transaction Tr(long i, decimal m, int o = 0) => new(i, m < 0 ? Kind.Expense : Kind.Income, "EUR", Math.Abs(m), "A", "B", d.AddDays(o), null, m < 0 ? "G" : "", m < 0 ? "" : "G", "", "", "");
    string Go(Booking[] b, params Transaction[] t) { var r = BankCheck.Run(Ledger.Create([.. t], 0), new BankData(b, [], 0) { Until = d.AddDays(30) }, "G"); return r.Matched + ": " + string.Join(", ", r.Findings.Select(f => f.Title).Order()); }
    void T(string n, string got, string want) => Console.WriteLine($"{(got == want ? "ok  " : "FAIL")} {n}: {got}");
    T("failed and retried", Go([Bk(-100, "R2"), Bk(100, "R1", "Rückgabegrund: x"), Bk(-100, "R1")], Tr(1, -100)), "3: Returned payment");
    T("retry not entered", Go([Bk(-100, "R2"), Bk(100, "R1", "Rückgabegrund: x"), Bk(-100, "R1")], Tr(1, -7)), "2: Missing in app, Not at the bank, Returned payment");
    T("both entered", Go([Bk(100, "R1", "Rückgabegrund: x"), Bk(-100, "R1")], Tr(1, -100), Tr(2, 100)), "2: ");
    T("only the failed one entered", Go([Bk(100, "R1", "Rückgabegrund: x"), Bk(-100, "R1")], Tr(1, -100)), "2: Not at the bank, Returned payment");
    T("no reference", Go([Bk(100, "NOTPROVIDED"), Bk(-100, "NOTPROVIDED")], Tr(1, -100)), "1: Missing in app");
    T("returned later", Go([Bk(-30, "R1"), Bk(30, "R1", "", 20)], Tr(1, -5)), "2: Not at the bank, Returned payment"); }
  System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; int bad = 0; app.DispatcherUnhandledException += (_, x) => { bad++; Console.WriteLine("UI " + x.Exception); x.Handled = true; };
  foreach (bool dark in new[] { false, true }) { Theme.Apply(app, dark); var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
    foreach (var n in new[] { "_bankRestored", "_brokersRestored" }) typeof(MainWindow).GetField(n, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(w, true);
    w.Show(); w.Load(a[0]); w.LoadBank(bk, false); w.LoadBrokers(br, false); void Idle() { for (int i = 0; i < 3; i++) { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(120); } }
    void Shot(string n) { Idle(); var r = (FrameworkElement)w.Content; var bm = new RenderTargetBitmap((int)r.ActualWidth, (int)r.ActualHeight, 96, 96, PixelFormats.Pbgra32); bm.Render(r); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(bm)); using var f = File.Create(Path.Combine(shots, $"{n}-{(dark ? "dark" : "light")}.png")); e.Save(f); }
    Shot("invest"); ((TabControl)w.FindName("Tabs")).SelectedIndex = 0; Shot("invest-overview"); ((ComboBox)w.FindName("BankAccountBox")).SelectedItem = "Wald Depot"; ((TabControl)w.FindName("Tabs")).SelectedItem = w.FindName("BankTab"); Shot("invest-bank"); ((ComboBox)w.FindName("BankAccountBox")).SelectedItem = "Rote Karte"; Idle(); w.Close(); }
  Console.WriteLine($"ui problems {bad}"); return bad; } }
