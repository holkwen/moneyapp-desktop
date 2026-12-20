using System.IO; using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;
class P {
  static int fails; static void Check(string n, bool ok, string info = "") { if (!ok) fails++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {n} {info}"); }
  static Transaction T(long id, string cat, decimal a, string d, string from, string to = "") => new(id, CategoryBook.Empty.KindOf(cat, from, to), "EUR", a, cat, "s", DateOnly.Parse(d, System.Globalization.CultureInfo.InvariantCulture), null, from, to, "", "", "");
  [STAThread] static int Main(string[] a) {
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var l = CsvImporter.Load(a[0]); var files = a[2..]; var bank = BankImporter.Load(files); var acc = BankCheck.BestAccount(l, bank); var r = BankCheck.Run(l, bank, acc);
    foreach (var c in r.Checkpoints) Console.WriteLine($"  {c.Date:d} bank {c.Bank} app {c.App} diff {c.Difference} {c.Source}");
    Console.WriteLine(string.Join(", ", r.Findings.GroupBy(f => f.Title).Select(g => $"{g.Key} {g.Count()}")));
    Check("account", acc == "Girokonto"); Check("bookings complete", r.BankComplete);
    Check("overlapping files change nothing", BankImporter.Load([.. files, files[0]]).Bookings.Count == bank.Bookings.Count);
    // the findings must explain the whole change in difference between first and last balance
    var (hi, lo) = (r.Checkpoints[0], r.Checkpoints[^1]); decimal explained = 0;
    foreach (var f in r.Findings) { var day = f.Bookings.Count > 0 ? f.Bookings.Max(b => b.Date) : f.Entries[0].Date; if (day <= lo.Date || day > hi.Date) continue;
      explained += f.Issue switch { Issue.Missing or Issue.Account => -f.BankAmount!.Value, Issue.NotAtBank or Issue.Twice or Issue.Pending => f.AppAmount!.Value, Issue.Amount => f.AppAmount!.Value - f.BankAmount!.Value, _ => 0 }; }
    Check("findings explain the difference", explained == hi.Difference - lo.Difference, $"{explained} vs {hi.Difference - lo.Difference}");
    // invented data with known mistakes
    string tmp = Path.Combine(a[1], "fake-bank.csv");
    File.WriteAllText(tmp, "Tag;Text;Umsatz;An;Von;Zweck\n02.03.2026;x;-10,00;Shop;;a\n03.03.2026;x;-54,30;Markt;;b\n05.03.2026;Bargeld 50,00 EUR;-80,00;Laden;;c\n10.03.2026;x;1.234,56;;Firma;d\n12.03.2026;x;-33,33;Kino;;e\n20.03.2026;x;-7,77;Bar;;f\n31.03.2026;Endstand 1.000,00 EUR;0;;;\n", System.Text.Encoding.Latin1);
    var fl = Ledger.Create([T(1,"A",10,"2026-03-02","G"),T(2,"A",10,"2026-03-02","G"),T(3,"B",45.30m,"2026-03-03","G"),T(4,"C",30,"2026-03-05","G"),T(5,"D",1234.56m,"2026-03-10","","G"),T(6,"E",33.33m,"2026-03-12","Karte"),T(7,"F",5,"2026-03-15","G")], 0);
    var fr = BankCheck.Run(fl, BankImporter.Load([tmp]), "G"); string got = string.Join(" ", fr.Findings.OrderBy(f => f.When).ThenBy(f => f.Issue).Select(f => $"{f.Issue}:{f.BankAmount ?? f.AppAmount}"));
    Check("known mistakes", got == "Twice:-10 Amount:-54,30 Missing:-50,00 Account:-33,33 NotAtBank:-5 Missing:-7,77", got);
    try { BankImporter.Load([a[0]]); Check("AndroMoney csv rejected", false); } catch (InvalidDataException) { Check("AndroMoney csv rejected", true); }
    // add every missing booking to a throwaway file; nothing may be missing afterwards
    string box = Path.Combine(a[1], "t.moneyapp"), copies = Path.Combine(a[1], "copies"); const string pw = "test-password-123"; var orig = File.ReadAllBytes(box);
    var rows = MainWindow.MissingRows(l, r, r.Findings.Where(f => f.Issue == Issue.Missing));
    foreach (var x in rows) Console.WriteLine($"   {x.When:dd.MM.yy} {x.Amount,9} {(x.BankText.Length > 34 ? x.BankText[..34] : x.BankText),-34} -> {x.Choice?.Text ?? "?"}");
    Check("nothing ticked at first", rows.All(x => !x.Add)); Check("suggestions", rows.Count(x => x.Ready) > 0, $"{rows.Count(x => x.Ready)} of {rows.Count}");
    foreach (var x in rows) if (x.Choice == null) x.Choice = x.Choices[0]; else x.Add = true;
    try { BackupFile.Save(box, "wrong", [new(null, rows[0].ToEntry(acc))], copies); Check("wrong password", false); } catch (WrongPasswordException) { Check("wrong password changes nothing", File.ReadAllBytes(box).AsSpan().SequenceEqual(orig) && !Directory.Exists(copies)); }
    using (File.Open(box, FileMode.Open, FileAccess.Read, FileShare.Read)) try { BackupFile.Save(box, pw, [new(null, rows[0].ToEntry(acc))], copies); Check("locked", false); } catch (IOException) { Check("locked file changes nothing", !Directory.Exists(copies)); }
    try { BackupFile.Save(box, pw, [new(null, rows[0].ToEntry(acc) with { From = "", To = "" })], copies); Check("bad entry", false); } catch (InvalidDataException) { Check("bad entry changes nothing", File.ReadAllBytes(box).AsSpan().SequenceEqual(orig)); }
    BackupFile.Save(box, pw, rows.Select(x => new Edit(null, x.ToEntry(acc))).ToList(), copies);
    Check("safety copy", File.ReadAllBytes(Directory.GetFiles(copies).Single()).AsSpan().SequenceEqual(orig));
    var l2 = BackupFile.Load(box, pw); var r2 = BankCheck.Run(l2, bank, acc);
    Check("entries added", l2.Entries.Count == l.Entries.Count + rows.Count); Check("none missing", r2.Findings.All(f => f.Issue != Issue.Missing), string.Join(", ", r2.Findings.Where(f => f.NeedsAttention).GroupBy(f => f.Title).Select(g => $"{g.Key} {g.Count()}")));
    Console.WriteLine($"   difference now {r2.Checkpoints[0].Difference}, at start {r2.Start!.Difference}");
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (_, x) => { Check("UI " + x.Exception, false); x.Handled = true; };
    foreach (bool dark in new[] { false, true }) { Theme.Apply(app, dark);
      var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false }; w.Show(); w.Load(a[0]); w.LoadBank(files, remember: false);
      for (int i = 0; i < 3; i++) { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(150); }
      var grid = (DataGrid)w.FindName("Findings"); Check("rows shown", grid.Items.Count == r.Findings.Count(f => f.NeedsAttention), grid.Items.Count.ToString());
      var show = (ComboBox)w.FindName("BankShowBox"); show.SelectedItem = "Wrong account?"; Check("filter", grid.Items.Count == 3); show.SelectedIndex = 0;
      w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
      void Save(Window v, string n) { v.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(200); v.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); var rt = (FrameworkElement)v.Content; var bm = new RenderTargetBitmap((int)rt.ActualWidth + 32, (int)rt.ActualHeight + 32, 96, 96, PixelFormats.Pbgra32); var dv = new DrawingVisual(); using (var dc = dv.RenderOpen()) { dc.DrawRectangle(v.Background, null, new Rect(0, 0, 3000, 3000)); dc.DrawRectangle(new VisualBrush(rt) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(16, 16, rt.ActualWidth, rt.ActualHeight)); } bm.Render(dv); var en = new PngBitmapEncoder(); en.Frames.Add(BitmapFrame.Create(bm)); using var fs = File.Create(Path.Combine(a[1], n)); en.Save(fs); }
      var fresh = MainWindow.MissingRows(l, r, r.Findings.Where(f => f.Issue == Issue.Missing)); var d = new AddMissingWindow(w, fresh, acc) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowActivated = false };
      d.Show(); fresh[0].Choice = fresh[0].Choices[0]; Check("choosing ticks", d.Chosen.Count == 1); Save(d, $"add-{(dark ? "dark" : "light")}.png"); d.Close();
      ((TabControl)w.FindName("Tabs")).SelectedItem = w.FindName("BankTab"); ((TextBlock)w.FindName("Status")).Text = ""; w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(200); // also for the guide
      var root = (FrameworkElement)w.Content; var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32); bmp.Render(root);
      var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp)); using (var f = File.Create(Path.Combine(a[1], $"bank-{(dark ? "dark" : "light")}.png"))) enc.Save(f); w.Close(); }
    Console.WriteLine($"failures {fails}"); return fails; } }
