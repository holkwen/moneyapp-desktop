// Draws the pictures of the README and the guide with US formats, and checks how amounts are written in several currencies and regions.
using System.Globalization; using System.IO; using System.Reflection; using System.Windows; using System.Windows.Controls; using System.Windows.Controls.Primitives; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;
class P
{
  const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
  static int fails; static void Check(string n, bool ok, object? i = null) { if (!ok) fails++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {n} {(ok ? "" : i)}"); }
  static T F<T>(object o, string n) => (T)(o.GetType().GetField(n, Any) ?? o.GetType().BaseType!.GetField(n, Any))!.GetValue(o)!;
  static void Shot(Window v, string path, int margin)
  {
    for (int i = 0; i < 3; i++) { v.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(150); }
    var r = (FrameworkElement)v.Content; int w = (int)r.ActualWidth + margin, h = (int)r.ActualHeight + margin; var dv = new DrawingVisual();
    using (var dc = dv.RenderOpen()) { dc.DrawRectangle(v.Background, null, new Rect(0, 0, w, h)); dc.DrawRectangle(new VisualBrush(r) { Stretch = Stretch.None }, null, new Rect(margin / 2, margin / 2, r.ActualWidth, r.ActualHeight)); }
    var bm = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); bm.Render(dv); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(bm)); using var f = File.Create(path); e.Save(f);
  }
  static void Region(string name) => CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = new CultureInfo(name, false);

  [STAThread] static int Main(string[] a)
  {
    Console.OutputEncoding = System.Text.Encoding.UTF8; string box = a[0], password = a[1], shots = a[2]; string[] banks = a[3..];
    foreach (var (region, code, want, minus) in new[] { ("en-US", "USD", "$1,234.50", "-$1,234.50"), ("en-US", "EUR", "€1,234.50", "-€1,234.50"), ("en-US", "CAD", "CA$1,234.50", "-CA$1,234.50"), ("en-US", "CHF", "CHF 1,234.50", "-CHF 1,234.50"), ("en-GB", "GBP", "£1,234.50", "-£1,234.50"),
      ("en-GB", "USD", "$1,234.50", "-$1,234.50"), ("en-CA", "CAD", "$1,234.50", "-$1,234.50"), ("en-CA", "USD", "US$1,234.50", "-US$1,234.50"), ("en-AU", "AUD", "$1,234.50", "-$1,234.50"), ("de-DE", "EUR", "1.234,50 €", "-1.234,50 €"), ("de-DE", "GBP", "1.234,50 £", "-1.234,50 £"), ("de-DE", "USD", "1.234,50 $", "-1.234,50 $") })
    { Region(region); Money.Use(code); string got = Money.Full(1234.5m), neg = Money.Full(-1234.5m); Check($"{code} in {region}", got == want && neg == minus, $"{got} {neg}"); Check("  can be typed again", !(code is "EUR" or "USD" or "GBP") || region == "en-CA" || AmountText.ParseSigned(neg) == -1234.5m, neg); }
    Region("en-US"); Money.Use(""); Check("several currencies: no symbol", Money.Full(5) == "5.00");
    string Json(string c) => $$"""{"symbol":"KO","currency":"{{c}}","close":"61.5","timestamp":1766088000}""";
    Money.Use("USD"); Check("prices keep their currency", PriceService.ReadTwelveDataQuote(Json("USD")) is { Currency: "USD", Value: 61.5m } && PriceService.ReadTwelveDataQuote(Json("EUR")) is { Currency: "EUR", Value: 61.5m });

    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (_, x) => { Check("UI " + x.Exception, false); x.Handled = true; }; Theme.Apply(app, false);
    File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("MONEYAPP_DESKTOP_SETTINGS")!, "prices.json"), """{"US1912161007":{"Value":55,"Time":"2026-12-18T20:00:00"}}""");
    var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false }; SavedPassword.Write(password); w.Show(); Check("opens", w.Load(box)); Check("euro prices are not used for dollars", F<Dictionary<string, Price>>(w, "_prices").Count == 0);
    var status = (TextBlock)w.FindName("Status"); status.Text = ""; Shot(w, Path.Combine(shots, "guide-1-overview.png"), 0);
    var tiles = ((ItemsControl)w.FindName("Tiles")).Items.Cast<Tile>().ToList(); Check("tiles in dollars", tiles.Count(t => t.Value.StartsWith('$')) >= 5, string.Join(" | ", tiles.Select(t => t.Value)));
    Check("bank files read", w.LoadBank(banks, false)); ((TabControl)w.FindName("Tabs")).SelectedItem = w.FindName("BankTab"); status.Text = ""; Shot(w, Path.Combine(shots, "guide-3-bank.png"), 0);
    var form = new NewFileWindow(w) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0 }; form.Show(); Check("dollar proposed or chosen", F<ComboBox>(form, "_currency").Items.Contains("USD")); F<ComboBox>(form, "_currency").SelectedItem = "USD"; F<PasswordBox>(form, "_password").Password = F<PasswordBox>(form, "_again").Password = "not a real one"; F<TextBox>(form, "_account").Text = "Checking"; F<TextBox>(form, "_balance").Text = "1,500.00"; Shot(form, Path.Combine(shots, "guide-2-new.png"), 32); form.Close();

    // an unknown bank's file
    var bank = BankImporter.Load(banks[..1]); var inv = CultureInfo.InvariantCulture; decimal run = 5000; var lines = new List<string>(); foreach (var b in bank.Bookings) { run += b.Amount; lines.Add(string.Create(inv, $"{b.Date:MM/dd/yyyy},\"{b.Payee}\",\"{b.Purpose}\",{b.Amount:0.00},\"{run:N2}\"")); } lines.Reverse();
    string other = Path.Combine(shots, "my-bank.csv"); File.WriteAllText(other, "Posting Date,Payee,Description,Amount,Balance\n" + string.Join("\n", lines) + "\n"); bool seen = false;
    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) => { if (o is not BankRuleWindow d) return; d.Left = -6000; d.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => { try { seen = true; Shot(d, Path.Combine(shots, "guide-4-columns.png"), 32); } finally { d.Close(); } }); }));
    w.LoadBank([other]); Check("asks for the columns", seen); w.Close();
    Console.WriteLine($"failures {fails}"); return fails;
  }
}
