using System.IO; using System.Reflection; using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;

/// <summary>Starting without data: a new file, its first entry, and every tab while there is nothing to show.</summary>
class P {
  const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public; const string Pw = "test-password-123"; static int fails;
  static void Check(string n, bool ok, object? i = null) { if (!ok) fails++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {n} {(ok ? "" : i)}"); }
  static T F<T>(object o, string n) { for (var t = o.GetType(); ; t = t.BaseType!) if (t.GetField(n, Any) is { } f) return (T)f.GetValue(o)!; }
  static void Press(Window d, string t) { foreach (var b in F<DockPanel>(d, "<Buttons>k__BackingField").Children.OfType<Button>()) if (b.Content as string == t) b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
  static void Shot(Window v, string path) { v.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); var rt = (FrameworkElement)v.Content; double m = rt.Margin.Left; var bm = new RenderTargetBitmap((int)(rt.ActualWidth + 2 * m), (int)(rt.ActualHeight + 2 * m), 96, 96, PixelFormats.Pbgra32); var dv = new DrawingVisual(); using (var dc = dv.RenderOpen()) { dc.DrawRectangle((Brush)v.FindResource("Viz.Page"), null, new Rect(0, 0, 3000, 3000)); dc.DrawRectangle(new VisualBrush(rt) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(m, m, rt.ActualWidth, rt.ActualHeight)); } bm.Render(dv); var en = new PngBitmapEncoder(); en.Frames.Add(BitmapFrame.Create(bm)); using var fs = File.Create(path); en.Save(fs); }

  [STAThread] static int Main(string[] a)
  {
    Console.OutputEncoding = System.Text.Encoding.UTF8; string shots = a[0], path = Path.GetFullPath(Path.Combine(shots, "new.moneyapp")); File.Delete(path); string settings = Environment.GetEnvironmentVariable("MONEYAPP_DESKTOP_SETTINGS") ?? throw new("needs its own settings folder");
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (_, x) => { Check("UI " + x.Exception, false); x.Handled = true; }; Theme.Apply(app, false);
    MainWindow Open() { var v = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false }; v.Show(); return v; }
    var w = Open(); Check("offered at first", ((Button)w.FindName("NewFileButton")).IsVisible); string? problem = "not run";
    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) => { if (o is NewFileWindow d) d.Left = -6000; }));
    var form = new NewFileWindow(w); form.ContentRendered += (_, _) =>
    {
      void Refused(string n) { Press(form, "Choose place…"); Check(n, form.IsVisible && F<TextBlock>(form, "_problem").IsVisible); }
      Refused("no password"); F<PasswordBox>(form, "_password").Password = Pw; Refused("typed only once"); F<PasswordBox>(form, "_again").Password = Pw; F<TextBox>(form, "_balance").Text = "abc"; Refused("bad balance"); F<TextBox>(form, "_balance").Text = "-1.234,50"; F<TextBox>(form, "_account").Text = " "; Refused("no account");
      F<TextBox>(form, "_account").Text = "Giro"; F<ComboBox>(form, "_currency").SelectedItem = "EUR"; F<TextBlock>(form, "_problem").Visibility = Visibility.Collapsed; Shot(form, Path.Combine(shots, "new-form.png")); Press(form, "Choose place…");
    };
    Check("form accepted", form.ShowDialog() == true && form.Balance == -1234.5m); problem = w.CreateFile(path, form); Check("file made and opened", problem == null && F<Ledger>(w, "_ledger") is { Entries.Count: 0, All.Count: 1 }, problem);
    var l = BackupFile.Load(path, Pw); Check("opening balance below zero", l.Balances(DateOnly.MaxValue)["Giro"] == -1234.5m); Check("nothing readable in the file", !File.ReadAllText(path).Contains("Giro")); try { BackupFile.Load(path, "wrong-password"); Check("needs the password", false); } catch (WrongPasswordException) { Check("needs the password", true); }
    byte[] before = File.ReadAllBytes(path); Check("never replaces a file", w.CreateFile(path, form) != null && File.ReadAllBytes(path).AsSpan().SequenceEqual(before)); Check("button gone", !((Button)w.FindName("NewFileButton")).IsVisible); Check("password and file remembered", SavedPassword.Read() == Pw && File.ReadAllText(Path.Combine(settings, "lastfile.txt")) == path);
    var tabs = (TabControl)w.FindName("Tabs"); var periods = (ComboBox)w.FindName("PeriodBox"); int known = fails; for (int p = 0; p < periods.Items.Count; p++) { periods.SelectedIndex = p; for (int i = 0; i < tabs.Items.Count; i++) { tabs.SelectedIndex = i; w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); } } tabs.SelectedIndex = 0; Shot(w, Path.Combine(shots, "new-empty.png")); Check("every tab opens without entries", fails == known);
    var offered = EntryChoice.For(l, "Giro", true).Select(c => c.Category).ToList(); Check("starter categories offered", offered.Contains("Groceries") && offered.Contains("Investments") && !offered.Contains("Salary"), string.Join(",", offered));
    var day = DateOnly.FromDateTime(DateTime.Today); foreach (var e in new NewEntry[] { new(day, 20, "Groceries", "", "Giro", "", ""), new(day, 5, "Refunds", "", "", "Giro", ""), new(day, 50, "Investments", "", "Giro", "", "") }) Check("saved " + e.Category, w.Apply([new(null, e)], "Saved"));
    l = F<Ledger>(w, "_ledger"); Check("groups count", l.Sum(l.Periods()[2], Flow.Expense) == 15 && l.Sum(l.Periods()[2], Flow.Investment) == 50 && l.Sum(l.Periods()[2], Flow.Income) == 0); Check("balance", l.Balances(day)["Giro"] == -1299.5m); w.Close();
    var w2 = Open(); w2.OpenInitial(null); Check("opens by itself next time", F<Ledger>(w2, "_ledger") is { Entries.Count: 3 }); w2.Close(); File.Copy(path, Path.Combine(shots, "new-for-phone.moneyapp"), true);
    L.Set("fr"); var fr = BackupFile.Load(path, Pw); var frOffered = EntryChoice.For(fr, "Giro", true).Select(c => c.Category).ToList();
    Check("starter categories in the app's language", fr.Entries.Any(t => t.Category == "Courses") && frOffered.Contains("Investissements") && !frOffered.Contains("Groceries"), string.Join(",", frOffered));
    Check("chosen category language wins", BackupFile.Load(path, Pw, "de").Entries.Any(t => t.Category == "Lebensmittel") && BackupFile.Load(path, Pw, "en").Entries.Any(t => t.Category == "Groceries"));
    Check("same key in the file", fr.Categories.ToFile(new NewEntry(DateOnly.FromDateTime(DateTime.Today), 1, "Courses", "", "Giro", "", "")).Category == "Groceries"); L.Set("en");
    Console.WriteLine($"failures {fails}"); return fails;
  }
}
