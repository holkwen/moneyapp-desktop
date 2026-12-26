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

    static void Shot(Window v, string path)
    {
        var r = (FrameworkElement)v.Content;
        int w = (int)r.ActualWidth + 40, h = (int)r.ActualHeight + 40;
        var picture = new System.Windows.Media.DrawingVisual();
        using (var dc = picture.RenderOpen())
        {
            dc.DrawRectangle(v.Background, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(r) { Stretch = System.Windows.Media.Stretch.None }, null, new Rect(20, 20, r.ActualWidth, r.ActualHeight));
        }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(picture);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = System.IO.File.Create(path);
        png.Save(file);
    }

    static IEnumerable<TextBlock> Texts(DependencyObject o)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(o, i);
            if (c is TextBlock t) yield return t;
            foreach (var x in Texts(c)) yield return x;
        }
    }

    [STAThread]
    static int Main(string[] a)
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

        var assembly = typeof(App).Assembly.GetName().Version!;
        Check("version is the assembly's", AboutWindow.Version == assembly.ToString(3), AboutWindow.Version);
        foreach (var lang in L.Languages)
        {
            L.Set(lang.Code, save: false);
            var about = new AboutWindow(w) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowActivated = false };
            about.Show();
            Idle();
            var grid = ((StackPanel)about.Content).Children.OfType<Grid>().Single();
            Check($"about window in {lang.Code} shows the version", about.Title == L.T("About") && grid.Children.OfType<TextBox>().Any(t => t.Text == AboutWindow.Version), about.Title);
            if (a.Length > 0) Shot(about, System.IO.Path.Combine(a[0], $"about-{lang.Code}.png"));
            about.Close();
        }
        // the settings menu
        var (menu, choice) = ((System.Windows.Controls.Primitives.Popup)w.FindName("SettingsPopup"), (ComboBox)w.FindName("UiLanguageBox"));
        ((System.Windows.Controls.Primitives.ToggleButton)w.FindName("SettingsButton")).IsChecked = true;
        Idle();
        Check("settings menu opens", menu.IsOpen && choice.IsVisible && choice.Items.Count == L.Languages.Count() + 1, choice.Items.Count);
        if (a.Length > 0)
        {
            var face = (FrameworkElement)menu.Child;
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)face.ActualWidth + 16, (int)face.ActualHeight + 16, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            picture.Render(face);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
            using var stream = System.IO.File.Create(System.IO.Path.Combine(a[0], "settings-menu.png"));
            png.Save(stream);
        }
        menu.IsOpen = false;
        Idle();
        Check("settings menu closes", ((System.Windows.Controls.Primitives.ToggleButton)w.FindName("SettingsButton")).IsChecked == false);
        Check("page does not inherit the tab's bold type", ((ItemsControl)w.FindName("TopCategories")).FontWeight == FontWeights.Normal);
        // eight figures are the most there are; nothing in them may be cut off, also in the smallest window
        var (hero, tiles) = ((ItemsControl)w.FindName("HeroTiles"), (ItemsControl)w.FindName("Tiles"));
        var bars = (ItemsControl)w.FindName("TopCategories");
        bars.ItemsSource = Enumerable.Range(1, 10).Select(i => new BarItem($"Category {i}", "1.234 €", "", new(11 - i, GridUnitType.Star), new(i, GridUnitType.Star))).ToList();
        // the page gets its size directly, as Windows makes no window larger than the screen, and GitHub's is small
        var page = (FrameworkElement)w.Content;
        (page.HorizontalAlignment, page.VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Top);
        (w.Width, w.Height) = (w.MinWidth, w.MinHeight);
        foreach (double width in new[] { w.MinWidth, 1320 })
            foreach (var lang in L.Languages)
            {
                L.Set(lang.Code, save: false);
                (page.Width, page.Height) = (width - 16, (width == 1320 ? 880 : w.MinHeight) - 39); // without the frame
                var ink = Theme.Get("Ink2");
                string down = L.F("{0} {1:P1} vs a year earlier", "▼", 0.123);
                hero.ItemsSource = new Tile[]
                {
                    new(L.T("Total wealth"), "123.456 €", L.T("securities at cost, no prices yet"), ink), new(L.T("Total balance"), "-123.456 €", L.F("on {0:d}", DateTime.Today), ink),
                    new(L.T("Expected"), "≈ -123.456 €", L.F("on {0:d}", DateTime.Today), ink),
                };
                tiles.ItemsSource = new Tile[]
                {
                    new(L.T("Income"), "123.456 €", down, ink),
                    new(L.T("Expenses"), "123.456 €", L.T("No earlier year to compare"), ink), new(L.T("Saved"), "-123.456 €", L.F("{0:P1} of income", 0.234), ink),
                    new(L.T("Invested"), "123.456 €", L.T("part of what you saved"), ink), new(L.T("Average spent per day"), "1.234,56 €", L.F("after {0} refunds", "1.234 €"), ink),
                };
                Idle();
                var cut = Texts(hero).Concat(Texts(tiles)).Where(t => System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(t) != null).Select(t => t.Text).ToList();
                Check($"tiles in {lang.Code} at {width}", Texts(hero).Count() == 9 && Texts(tiles).Count() == 15 && cut.Count == 0, string.Join(" | ", cut));
                var seen = Texts(bars).Where(t => t.IsVisible).ToList();
                var (scroll, chart, accounts) = ((ScrollViewer)w.FindName("OverviewScroll"), (FrameworkElement)w.FindName("FlowChart"), (FrameworkElement)w.FindName("Accounts"));
                Check($"chart and accounts have room in {lang.Code} at {width}", chart.ActualHeight >= 80 && accounts.ActualHeight >= 100 && scroll.ScrollableHeight > 0 == (width != 1320), $"chart {chart.ActualHeight}, accounts {accounts.ActualHeight}, scrolls {scroll.ScrollableHeight}");
                double bottom = seen.Count == 0 ? 0 : seen.Max(t => t.TranslatePoint(new(0, t.ActualHeight), bars).Y);
                Check($"largest categories in {lang.Code} at {width}", (width == 1320 ? seen.Count == 20 : seen.Count >= 4) && bottom <= bars.ActualHeight + 0.5 && seen.All(t => System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(t) == null), $"{seen.Count / 2} bars, {bottom} of {bars.ActualHeight}");
                if (a.Length > 0 && lang.Code is "de" or "en" or "el") Shot(w, System.IO.Path.Combine(a[0], $"tiles-{lang.Code}-{width}.png"));
            }
        (page.Width, page.Height) = (double.NaN, double.NaN);
        (page.HorizontalAlignment, page.VerticalAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Stretch);
        (w.Width, w.Height) = (1320, 880);
        L.Set("en", save: false);
        if (a.Length > 0) Shot(w, System.IO.Path.Combine(a[0], "about-button.png"));

        w.Close();
        Console.WriteLine($"failures {fails}");
        return fails;
    }
}
