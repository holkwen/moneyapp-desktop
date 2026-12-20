// Checks all 18 UI languages (excluding Russian), embedded locale completeness, format placeholders, and live switching in MainWindow.
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MoneyAppDesktop;

class P
{
    static int fails;
    static void Check(string name, bool ok, object? info = null)
    {
        if (!ok) fails++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name} {(ok ? "" : info)}");
    }

    static List<string> Placeholders(string s) =>
        Regex.Matches(s, @"\{\d+(?::[^}]+)?\}").Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToList();

    [STAThread]
    static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Check("18 languages configured", L.Languages.Length == 18, L.Languages.Length);
        Check("Russian is excluded", !L.Languages.Any(l => l.Code.Equals("ru", StringComparison.OrdinalIgnoreCase)));
        Check("ru-RU falls back to en", L.Detect(new CultureInfo("ru-RU")) == "en", L.Detect(new CultureInfo("ru-RU")));
        Check("nb-NO maps to no", L.Detect(new CultureInfo("nb-NO")) == "no", L.Detect(new CultureInfo("nb-NO")));
        Check("nn-NO maps to no", L.Detect(new CultureInfo("nn-NO")) == "no", L.Detect(new CultureInfo("nn-NO")));
        Check("uk-UA maps to uk", L.Detect(new CultureInfo("uk-UA")) == "uk", L.Detect(new CultureInfo("uk-UA")));
        Check("de-DE maps to de", L.Detect(new CultureInfo("de-DE")) == "de", L.Detect(new CultureInfo("de-DE")));
        Check("ja-JP falls back to en", L.Detect(new CultureInfo("ja-JP")) == "en", L.Detect(new CultureInfo("ja-JP")));

        var allLocales = L.Languages.Where(l => l.Code != "en").ToDictionary(l => l.Code, l => L.Load(l.Code));
        var referenceKeys = allLocales["de"].Keys.ToHashSet();
        Check("de locale loaded with keys", referenceKeys.Count >= 400, referenceKeys.Count);

        foreach (var (code, dict) in allLocales)
        {
            var missing = referenceKeys.Except(dict.Keys).ToList();
            var empty = dict.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();
            var badPlaceholders = dict.Where(kv => !Placeholders(kv.Key).SequenceEqual(Placeholders(kv.Value))).Select(kv => kv.Key).ToList();
            bool ok = missing.Count == 0 && empty.Count == 0 && badPlaceholders.Count == 0;
            Check($"locale {code} complete and valid", ok, $"missing={missing.Count} empty={empty.Count} badPlaceholders={badPlaceholders.Count} ({string.Join(" | ", badPlaceholders.Take(3))})");
        }

        // Verify live switching in MainWindow updates XAML bindings without exceptions
        L.Set("en", save: false);
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, x) => { Check("UI " + x.Exception, false); x.Handled = true; };
        Theme.Apply(app, false);

        var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
        w.Show();
        void Idle() => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Idle();

        var tabs = (TabControl)w.FindName("Tabs");
        var overview = (TabItem)tabs.Items[0];
        Check("initial English tab header", (string)overview.Header == "Overview", overview.Header);

        L.Set("de", save: false);
        Idle();
        Check("live switch to de updates XAML", (string)overview.Header == L.T("Overview") && (string)overview.Header != "Overview", overview.Header);

        L.Set("uk", save: false);
        Idle();
        Check("live switch to uk updates XAML", (string)overview.Header == L.T("Overview") && (string)overview.Header != "Overview", overview.Header);

        L.Set("el", save: false);
        Idle();
        Check("live switch to el updates XAML", (string)overview.Header == L.T("Overview") && (string)overview.Header != "Overview", overview.Header);

        L.Set("en", save: false);
        Idle();
        Check("live switch back to en", (string)overview.Header == "Overview", overview.Header);

        w.Close();
        Console.WriteLine($"failures {fails}");
        return fails;
    }
}
