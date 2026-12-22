using System.IO; using System.Reflection; using System.Windows; using System.Windows.Controls; using System.Windows.Controls.Primitives; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;
class P {
  const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
  static int fails; static MainWindow w = null!; static string shots = "";
  static void Check(string n, bool ok, object? info = null) { if (!ok) fails++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {n} {(ok ? "" : info)}"); }
  static T F<T>(object o, string n) { for (var t = o.GetType(); ; t = t.BaseType!) if (t.GetField(n, Any) is { } f) return (T)f.GetValue(o)!; }
  static object? Call(object o, string n, params object?[] a) => o.GetType().GetMethod(n, Any)!.Invoke(o, a);
  static void Idle() => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
  static IEnumerable<DependencyObject> Find(DependencyObject o) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); yield return c; foreach (var x in Find(c)) yield return x; } }
  static void Press(Window d, string text) => Find(d).OfType<Button>().First(x => (x.Content as string) == text).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
  static void Dialog(Window owner, Action open, Action<Window> act) {
    bool done = false; var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.ApplicationIdle, (_, _) => { if (done || owner.OwnedWindows.Count == 0) return; done = true; var d = owner.OwnedWindows[0]; try { act(d); } catch (Exception x) { Check("dialog " + x, false); d.Close(); } }, w.Dispatcher);
    var guard = new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Send, (_, _) => { if (owner.OwnedWindows.Count > 0) { Check("dialog stayed open", false); owner.OwnedWindows[0].Close(); } }, w.Dispatcher);
    open(); timer.Stop(); guard.Stop(); Idle(); }
  static void Shot(Window v, string n) { v.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); var rt = (FrameworkElement)v.Content; double m = rt.Margin.Left; var bm = new RenderTargetBitmap((int)(rt.ActualWidth + 2 * m), (int)(rt.ActualHeight + 2 * m), 96, 96, PixelFormats.Pbgra32); bm.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(bm)); using var f = File.Create(Path.Combine(shots, n + ".png")); e.Save(f); }
  static Ledger L() => F<Ledger>(w, "_ledger");
  static void Language(string code) { typeof(MainWindow).GetField("_language", Any)!.SetValue(w, code); Call(w, "ReloadInPlace"); Idle(); }
  static string Totals(Ledger l) => string.Join(" ", Enum.GetValues<Flow>().Where(f => f != Flow.None).Select(f => l.Sum(l.Periods()[2], f)));
  [STAThread] static int Main(string[] a) {
    Console.OutputEncoding = System.Text.Encoding.UTF8; string box = a[0]; shots = a[1]; const string pw = "test-password-123";
    string copies = (string)typeof(MainWindow).GetMethod("SettingsFile", Any)!.Invoke(null, ["copies"])!; bool had = Directory.Exists(copies); var existing = had ? Directory.GetFiles(copies).ToHashSet() : [];
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (_, x) => { Check("UI " + x.Exception, false); x.Handled = true; };
    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) => { if (o is Window { Owner: not null } d) d.Left = -6000; }));
    Theme.Apply(app, a.Length > 2);
    w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
    foreach (var n in new[] { "_bankRestored", "_brokersRestored" }) typeof(MainWindow).GetField(n, Any)!.SetValue(w, true);
    typeof(MainWindow).GetField("_password", Any)!.SetValue(w, pw); typeof(MainWindow).GetField("_language", Any)!.SetValue(w, ""); w.Show(); w.Load(box); Idle();
    var start = L().All.ToList(); string totals = Totals(L()); Console.WriteLine("totals " + totals);
    try {
      var unknown = L().Entries.SelectMany(t => new[] { t.Category, t.Subcategory }).Where(x => x.Length > 0).Distinct().Where(x => Translations.Find(x) == null).ToList(); Console.WriteLine("not translated: " + string.Join(", ", unknown));
      Dialog(w, () => Call(w, "OnEditCategories", null, null), d => { Check("nothing changes by looking", ((CategoriesWindow)d).Changes.Count == 0); Press(d, "Fill in translations"); Shot(d, "cat-editor"); Press(d, "Save"); });
      Check("translating changes no entry", L().All.ToHashSet().SetEquals(start) && Totals(L()) == totals, Totals(L()));
      Language("en"); Check("English names, same totals", L().Entries.Any(t => t.Category == "Food" && t.Subcategory == "Groceries") && Totals(L()) == totals, Totals(L()));
      foreach (var lang in new[] { "en", "de" }) { var l = BackupFile.Load(box, pw, lang); var book = l.Categories; Check($"{lang}: every name leads back to its own category", l.Entries.All(t => { var e = book.ToFile(NewEntry.Of(t)); return $"{e.Category}|{e.Subcategory}" == t.Key; })); }
      Check("hobby stays apart", L().Entries.Select(t => t.Key.Split('|')[0]).Distinct().Count() == L().Entries.Select(t => t.Category).Distinct().Count());
      ((TabControl)w.FindName("Tabs")).SelectedItem = w.FindName("CategoriesTab"); Thread.Sleep(200); Shot(w, "cat-tab");
      // enter something while the names are English
      Dialog(w, () => Call(w, "OnNewEntry", null, null), d => { F<TextBox>(d, "_amount").Text = "5"; F<ComboBox>(d, "_category").Text = "Food"; F<ComboBox>(d, "_sub").Text = "Groceries"; F<TextBox>(d, "_note").Text = "cat-test"; Press(d, "Save"); });
      var mine = L().Entries.Single(t => t.Note == "cat-test"); Check("saved under the original name", mine.Key == "Essen und Trinken|Lebensmittel", mine.Key);
      Dialog(w, () => Call(w, "EditEntry", mine, null, null), d => { F<TextBox>(d, "_amount").Text = "6"; Press(d, "Save"); }); Check("edited in English", L().Entries.Single(t => t.Uid == mine.Uid) is { Amount: 6, Key: "Essen und Trinken|Lebensmittel" });
      Language(""); Check("original names again", L().Entries.Single(t => t.Uid == mine.Uid).Category == "Essen und Trinken");
      // a Correction category, used in both directions
      Dialog(w, () => Call(w, "OnEditCategories", null, null), d => {
        Dialog(d, () => Press(d, "Add category…"), n => { F<TextBox>(n, "_name").Text = "Essen und Trinken"; Press(n, "Add"); Check("duplicate refused", d.OwnedWindows.Count == 1); F<TextBox>(n, "_name").Text = "Korrektur"; F<ComboBox>(n, "_group").SelectedValue = "correction"; Shot(n, "cat-new"); Press(n, "Add"); });
        Shot(d, "cat-added"); Press(d, "Save"); });
      string before = Totals(L()); decimal cash = L().Balances(DateOnly.MaxValue)["Cash"];
      foreach (var (type, side, sum) in new[] { (0, "_from", "100"), (1, "_to", "30") })
        Dialog(w, () => Call(w, "OnNewEntry", null, null), d => { F<ComboBox>(d, "_type").SelectedIndex = type; Check("correction offered", F<ComboBox>(d, "_category").Items.Contains("Korrektur")); F<TextBox>(d, "_amount").Text = sum; F<ComboBox>(d, "_category").Text = "Korrektur"; F<ComboBox>(d, side).SelectedItem = "Cash"; Press(d, "Save"); });
      Check("correction changes only the balance", Totals(L()) == before && L().Balances(DateOnly.MaxValue)["Cash"] == cash - 70 && L().Entries.Count(t => t.Kind == Kind.Correction) == 2, Totals(L()));
      var months = L().Months(L().Periods()[2]); Check("net worth curve includes it", months[^1].NetWorth == L().Balances(L().Last).Values.Sum(), $"{months[^1].NetWorth} {L().Balances(L().Last).Values.Sum()}");
      // renaming and regrouping
      decimal refunds = L().Entries.Where(t => t.Kind == Kind.Refund).Sum(t => t.Amount), invested = L().Sum(L().Periods()[2], Flow.Investment);
      Dialog(w, () => Call(w, "OnEditCategories", null, null), d => { foreach (var l in F<List<CategoryLine>>(d, "_lines")) { if (l.Key == "Erstattungen") l.Name = "Back"; if (l.Key == "Geldanlage") l.Name = "Depot"; if (l.Key == "Sport") l.Hidden = true; } Press(d, "Save"); });
      Check("renamed, still refund and investment", L().Entries.Where(t => t.Category == "Back").All(t => t.Kind == Kind.Refund) && L().Entries.Where(t => t.Kind == Kind.Refund).Sum(t => t.Amount) == refunds && L().Sum(L().Periods()[2], Flow.Investment) == invested && L().Entries.Any(t => t.Category == "Depot"));
      Check("hidden one not offered", EntryChoice.For(L(), "Cash", true).All(c => c.Category != "Sport") && L().Entries.Any(t => t.Category == "Sport"));
      Dialog(w, () => Call(w, "OnEditCategories", null, null), d => { F<List<CategoryLine>>(d, "_lines").Single(l => l.Key == "Geldanlage").Group = "expense"; Press(d, "Save"); });
      Check("another group counts differently", L().Sum(L().Periods()[2], Flow.Investment) == 0); Call(w, "OnUndo", null, null); Check("undone", L().Sum(L().Periods()[2], Flow.Investment) == invested);
      File.Copy(box, box + ".changed", true);
      for (int i = 0; i < 40 && F<System.Collections.ICollection>(w, "_undo").Count > 0; i++) Call(w, "OnUndo", null, null);
      Check("undoing everything restores the data", L().All.ToHashSet().SetEquals(start) && Totals(L()) == totals, Totals(L()));
    } catch (Exception x) { Check(x.ToString(), false); }
    foreach (var f in Directory.GetFiles(copies)) if (!existing.Contains(f)) File.Delete(f); if (!had) Directory.Delete(copies);
    Console.WriteLine($"failures {fails}"); w.Close(); return fails; } }
