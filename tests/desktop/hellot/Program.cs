using System.IO; using System.Reflection; using System.Security.Cryptography; using System.Text; using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;

/// <summary>Behaves like Windows Hello, but answers by itself.</summary>
sealed class FakeHello : IHelloKey
{
    RSA? _key; public int Asked; public bool Cancel, Missing; public List<nint> Windows = []; public bool OnUiThread; public int Ui;
    public bool Available => !Missing; public bool HasKey => _key != null;
    void Ask(nint w) { Asked++; Windows.Add(w); OnUiThread |= Environment.CurrentManagedThreadId == Ui; Thread.Sleep(60); if (Cancel) throw new HelloCancelledException(); }
    public void Create(nint w, string m) { Ask(w); _key = RSA.Create(2048); }
    public byte[] Encrypt(byte[] d) => (_key ?? throw new CryptographicException("no key")).Encrypt(d, RSAEncryptionPadding.Pkcs1);
    public byte[] Decrypt(byte[] d, nint w, string m) { if (_key == null) throw new CryptographicException("no key"); Ask(w); return _key.Decrypt(d, RSAEncryptionPadding.Pkcs1); }
    public void Delete() => _key = null;
}

class P {
  const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public; const string Pw = "test-password-123";
  static int fails; static string box = "", shots = "";
  static void Check(string n, bool ok, object? info = null) { if (!ok) fails++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {n} {(ok ? "" : info)}"); }
  static IEnumerable<DependencyObject> Find(DependencyObject o) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); yield return c; foreach (var x in Find(c)) yield return x; } }
  static void Press(Window d, string t) => Find(d).OfType<Button>().First(x => x.Content as string == t && x.IsVisible).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
  static string Text(Window d) => string.Join("\n", Find(d).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));
  static void Idle(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
  static void Shot(Window v, string n) { Idle(v); var rt = (FrameworkElement)v.Content; double m = rt.Margin.Left; var bm = new RenderTargetBitmap((int)(rt.ActualWidth + 2 * m), (int)(rt.ActualHeight + 2 * m), 96, 96, PixelFormats.Pbgra32); var dv = new DrawingVisual(); using (var dc = dv.RenderOpen()) { dc.DrawRectangle((Brush)v.FindResource("Viz.Page"), null, new Rect(0, 0, 3000, 3000)); dc.DrawRectangle(new VisualBrush(rt) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(m, m, rt.ActualWidth, rt.ActualHeight)); } bm.Render(dv); var en = new PngBitmapEncoder(); en.Frames.Add(BitmapFrame.Create(bm)); using var fs = File.Create(Path.Combine(shots, n + ".png")); en.Save(fs); }
  /// <summary>Opens something modal; act gets the first owned window of type T. Without one, act is not called.</summary>
  static bool With<T>(Window w, Action open, Action<T> act) where T : Window { bool met = false; var t = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.ApplicationIdle, (_, _) => { if (met || w.OwnedWindows.OfType<T>().FirstOrDefault(x => x.IsLoaded) is not { } d) return; met = true; try { act(d); } catch (Exception x) { Check("dialog " + x, false); d.Close(); } }, w.Dispatcher); var guard = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Send, (_, _) => { Check("a dialog stayed open", false); Environment.Exit(1); }, w.Dispatcher); open(); t.Stop(); guard.Stop(); return met; }
  static MainWindow Start() { var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false }; typeof(MainWindow).GetField("_bankRestored", Any)!.SetValue(w, true); w.Show(); return w; }
  static bool IsOpen(MainWindow w) => typeof(MainWindow).GetField("_ledger", Any)!.GetValue(w) != null;

  [STAThread] static int Main(string[] a)
  {
    Console.OutputEncoding = Encoding.UTF8; (box, shots) = (a[0], a[1]); string dir = Environment.GetEnvironmentVariable("MONEYAPP_DESKTOP_SETTINGS") ?? throw new("needs its own settings folder"); Directory.CreateDirectory(dir); string plain = Path.Combine(dir, "backup-password.bin"), guarded = Path.Combine(dir, "backup-password-hello.bin"); File.Delete(plain); File.Delete(guarded);
    Console.WriteLine($"     real Windows Hello available here: {new WindowsHelloKey().Available}"); // only looks, asks nothing
    var made = (CngKeyCreationParameters)typeof(WindowsHelloKey).GetMethod("Settings", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, ["NgcCacheType", (nint)1, "x"])!; Check("no setting with a flag that Windows Hello refuses", made.KeyUsage == null && made.ExportPolicy == null && made.UIPolicy == null && made.ParentWindowHandle == 0 && made.Parameters.Count == 5 && made.Parameters.All(p => p.Options == CngPropertyOptions.None));
    var fake = new FakeHello { Ui = Environment.CurrentManagedThreadId }; SavedPassword.Hello = fake;
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (_, x) => { Check("UI " + x.Exception, false); x.Handled = true; };
    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) => { if (o is Window { Owner: not null } d) d.Left = -6000; })); Theme.Apply(app, false);
    void Type(PasswordWindow d, string pw) { ((PasswordBox)typeof(PasswordWindow).GetField("_box", Any)!.GetValue(d)!).Password = pw; Press(d, "Open"); }
    void Security(MainWindow w, Action<SecurityWindow> act) => With<SecurityWindow>(w, () => typeof(MainWindow).GetMethod("OnSecurity", Any)!.Invoke(w, [null, null]), d => { act(d); d.Close(); });

    // off by default: as before
    var w = Start(); Check("asks for the password at first", With<PasswordWindow>(w, () => w.Load(box), d => { Check("says how it is saved", Find(d).OfType<CheckBox>().Single().Content.ToString()!.Contains("Windows login")); Type(d, Pw); }) && IsOpen(w)); w.Close();
    w = Start(); Check("then opens without a question, and without Hello", !With<PasswordWindow>(w, () => w.Load(box), d => d.Close()) && IsOpen(w) && fake.Asked == 0 && File.Exists(plain) && !SavedPassword.HelloOn);
    var empty = Start(); Security(empty, d => Check("needs an open file", !Find(d).OfType<Button>().First(b => (string)b.Content == "Turn on").IsEnabled && Text(d).Contains("Open your MoneyApp file first"))); empty.Close();
    fake.Missing = true; Security(w, d => Check("not set up is explained", !Find(d).OfType<Button>().First(b => (string)b.Content == "Turn on").IsEnabled && Text(d).Contains("not set up"))); fake.Missing = false;
    fake.Cancel = true; Security(w, d => { Shot(d, "hello-off"); Press(d, "Turn on"); Check("cancelled: nothing changed", Text(d).Contains("Nothing was changed") && Text(d).Contains("Hello is off") && File.Exists(plain) && !SavedPassword.HelloOn && !fake.HasKey, Text(d)); }); fake.Cancel = false; fake.Asked = 0;
    // on
    Security(w, d => { Press(d, "Turn on"); Check("turned on, tested once", Text(d).Contains("Hello is on") && SavedPassword.HelloOn && fake.Asked == 2, Text(d)); Shot(d, "hello-on"); });
    Check("the weaker copy is gone", !File.Exists(plain) && SavedPassword.Read() == null); var raw = ProtectedData.Unprotect(File.ReadAllBytes(guarded), null, DataProtectionScope.CurrentUser); Check("the Windows login alone does not show it", !Encoding.UTF8.GetString(raw).Contains(Pw) && !Encoding.Latin1.GetString(raw).Contains("test-pass"));
    fake.Asked = 0; w.Load(box); typeof(MainWindow).GetMethod("ReloadInPlace", Any)!.Invoke(w, null); Check("no question while it is open", fake.Asked == 0 && IsOpen(w)); w.Close();
    w = Start(); bool typed = With<PasswordWindow>(w, () => w.Load(box), d => d.Close()); Check("one question when opening", !typed && IsOpen(w) && fake.Asked == 1 && fake.Windows.All(x => x != 0) && !fake.OnUiThread); w.Close();
    // cancelled: the password works instead
    fake.Cancel = true; w = Start(); Check("cancel leads to the password", With<PasswordWindow>(w, () => w.Load(box), d => { Check("nothing shown before", !IsOpen(w)); Check("says Hello", Find(d).OfType<CheckBox>().Single().Content.ToString()!.Contains("Windows Hello")); Type(d, Pw); }) && IsOpen(w)); Check("never saved the weaker way", !File.Exists(plain) && SavedPassword.HelloOn);
    Security(w, d => { Press(d, "Turn off"); Check("cannot be turned off without it", Text(d).Contains("stays on") && SavedPassword.HelloOn && !File.Exists(plain)); }); w.Close(); w = Start(); Check("cancelling both opens nothing", With<PasswordWindow>(w, () => w.Load(box), d => d.Close()) && !IsOpen(w)); w.Close(); fake.Cancel = false;
    // a damaged file, then a lost key
    var good = File.ReadAllBytes(guarded); raw[^1] ^= 1; File.WriteAllBytes(guarded, ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser)); w = Start(); Check("damaged: asks for the password and repairs it", With<PasswordWindow>(w, () => w.Load(box), d => Type(d, Pw)) && IsOpen(w)); w.Close(); w = Start(); Check("repaired", !With<PasswordWindow>(w, () => w.Load(box), d => d.Close()) && IsOpen(w)); w.Close();
    File.WriteAllBytes(guarded, good[..40]); w = Start(); Check("cut off: asks for the password", With<PasswordWindow>(w, () => w.Load(box), d => Type(d, Pw)) && IsOpen(w)); w.Close();
    fake.Delete(); w = Start(); Check("lost key: the password works", With<PasswordWindow>(w, () => w.Load(box), d => Type(d, Pw)) && IsOpen(w) && !File.Exists(plain));
    Security(w, d => { Press(d, "Turn off"); Check("lost key is explained", Text(d).Contains("could not open")); Shot(d, "hello-lost"); Press(d, "Forget the saved password"); Check("forgotten", Text(d).Contains("Hello is off") && !File.Exists(guarded) && !File.Exists(plain)); Press(d, "Turn on"); Check("can be turned on again", SavedPassword.HelloOn); Press(d, "Turn off"); Check("turned off after a confirmation", !SavedPassword.HelloOn && SavedPassword.Read() == Pw && !fake.HasKey); }); w.Close();
    Theme.Apply(app, true); w = Start(); w.Load(box); Security(w, d => Shot(d, "hello-dark")); Shot(w, "hello-main"); w.Close(); Console.WriteLine($"failures {fails}"); return fails;
  }
}
