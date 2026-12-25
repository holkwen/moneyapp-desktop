using System.IO; using System.Net; using System.Net.Http; using System.Reflection; using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using MoneyAppDesktop;
class RouteFake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler { public List<HttpRequestMessage> Seen = []; protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) { Seen.Add(r); return Task.FromResult(answer(r)); } }
class P { static int fails; static void Check(string n, bool ok, object? i = null) { if (!ok) fails++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {n} {(ok ? "" : i)}"); }
  static HttpResponseMessage R(string body, int code = 200) => new((HttpStatusCode)code) { Content = new StringContent(body) };
  [STAThread] static int Main(string[] a) { Console.OutputEncoding = System.Text.Encoding.UTF8; const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    Check("reads EODHD quote", PriceService.ReadEodhdQuote("""{"close":12.5,"timestamp":1766088000}""", "EUR") is { Value: 12.5m, Currency: "EUR" } x && x.Time.Day == 18);
    foreach (var (j, n) in new[] { ("""{"close":"NA"}""", "no price"), ("""{"close":0}""", "zero"), ("<html>", "web page"), ("{}", "empty"), ("[]", "list") }) Check("refuses " + n, PriceService.ReadEodhdQuote(j, "EUR") == null);
    string sources = Path.Combine(Environment.GetEnvironmentVariable("MONEYAPP_DESKTOP_SETTINGS")!, "price-source.txt");
    File.WriteAllLines(sources, ["http://not-encrypted.example/{isin}", "https://legacy-custom.example/x?isin={isin}", "unknown:abc", "eodhd:", "", "eodhd:demo-key"]);
    string kept0 = Path.ChangeExtension(sources, ".bin");
    Check("only valid BYOK sources", PriceService.Sources.Count == 1 && PriceService.Host == "eodhd.com" && PriceService.ActiveName == "EODHD", string.Join(" ", PriceService.Sources));
    Check("keys taken over and encrypted", !File.Exists(sources) && File.Exists(kept0) && !System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(kept0)).Contains("demo-key")); sources = kept0;
    string shots = a[1]; string[] br = [a[3], a[4]]; var p = Portfolio.Load(br); var ledger = CsvImporter.Load(a[2]); var open = p.Holdings.Where(h => h.IsOpen).ToList();
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (_, e) => { Check("UI " + e.Exception, false); e.Handled = true; };
    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher)); MainWindow w = null!; void Wait(Task t) { while (!t.IsCompleted) { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(5); } }
    void Shot(string n) { for (int i = 0; i < 3; i++) { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(100); } var r = (FrameworkElement)w.Content; var bm = new RenderTargetBitmap((int)r.ActualWidth, (int)r.ActualHeight, 96, 96, PixelFormats.Pbgra32); bm.Render(r); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(bm)); using var f = File.Create(Path.Combine(shots, n + ".png")); e.Save(f); }
    foreach (bool dark in new[] { false, true }) { Theme.Apply(app, dark); w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
      foreach (var n in new[] { "_bankRestored", "_brokersRestored" }) typeof(MainWindow).GetField(n, Any)!.SetValue(w, true);
      List<Tile> T(string n) => ((ItemsControl)w.FindName(n)).ItemsSource.Cast<Tile>().ToList();
      w.Show(); w.Load(a[2]); Check("no wealth without exports", T("HeroTiles").All(t => t.Label != "Total wealth")); w.LoadBrokers(br, false);
      Check("button only with a source", ((Button)w.FindName("PricesButton")).Visibility == Visibility.Visible); File.Move(sources, sources + "x"); typeof(MainWindow).GetMethod("ShowInvestments", Any)!.Invoke(w, null); Check("none without", ((Button)w.FindName("PricesButton")).Visibility == Visibility.Collapsed); File.Move(sources + "x", sources); typeof(MainWindow).GetMethod("ShowInvestments", Any)!.Invoke(w, null);
      var seen = new List<HttpRequestMessage>();
      if (!dark) { Check("at cost first", T("HeroTiles")[1].Note.Contains("at cost"), T("HeroTiles")[1]); Shot("price-none"); Check("nothing asked before the button", seen.Count == 0); }
      string none = open[3].Isin;
      PriceService.Connection = () => new RouteFake(r => {
        seen.Add(r);
        string path = r.RequestUri!.AbsolutePath;
        if (path.StartsWith("/api/search/")) {
          string isin = path["/api/search/".Length..];
          return isin == none ? R("[]") : R($"[{{\"Code\":\"{isin}\",\"Exchange\":\"XETRA\",\"Currency\":\"EUR\",\"ISIN\":\"{isin}\"}}]");
        }
        string sym = path["/api/real-time/".Length..].Split('.')[0];
        decimal px = open.First(h => h.Isin == sym).Average!.Value * 1.1m;
        return R($"{{\"code\":\"{sym}.XETRA\",\"close\":{px.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"timestamp\":1766088000}}");
      });
      var run = w.UpdatePrices(); Wait(run); Check("missing one is named", run.Result?.Contains(open[3].Name) == true, run.Result);
      Check("only eodhd.com contacted", seen.All(r => !r.Headers.Any() && r.Method == HttpMethod.Get && r.RequestUri!.Host == "eodhd.com"));
      var now = (Portfolio)typeof(MainWindow).GetField("_portfolio", Any)!.GetValue(w)!; var (total, other, brokers) = now.Wealth(ledger); decimal want = open.Sum(h => h.Isin == none ? h.Cost : h.Cost * 1.1m);
      Check("worth", Math.Abs(brokers.Sum(b => b.Securities) - want) < 0.01m, $"{brokers.Sum(b => b.Securities)} {want}"); Check("total adds up", T("HeroTiles")[1].Value == Money.Whole(total) && total == other + brokers.Sum(b => b.Total)); Shot(dark ? "price-dark" : "price-light");
      ((TabControl)w.FindName("Tabs")).SelectedIndex = 0; Shot(dark ? "wealth-dark" : "wealth-light");
      decimal kept = now.Wealth(ledger).Total; foreach (var (n, f) in new (string, Func<HttpRequestMessage, HttpResponseMessage>)[] { ("offline", _ => throw new HttpRequestException("No connection")), ("timeout", _ => throw new TaskCanceledException()), ("blocked", _ => R("", 429)), ("quota 402", _ => R("", 402)), ("changed service", _ => R("<html>")) }) { PriceService.Connection = () => new RouteFake(f); run = w.UpdatePrices(); Wait(run); Check($"{n}: reported, old prices kept", run.Result != null && now.Wealth(ledger).Total == kept && ((Button)w.FindName("PricesButton")).IsEnabled, run.Result); }
      w.Close(); }
    // BYOK providers: EODHD cache, EOD fallback, USD->EUR FX, Twelve Data + OpenFIGI, Finnhub + OpenFIGI + ECB FX, multi-provider fallback & EODHD daily limit
    PriceService.PaceRequests = false;
    Dictionary<string, Price> FetchSync(string isin) { var t = PriceService.Fetch([isin], _ => { }); Wait(t); return t.Result; }
    Money.Use("EUR");
    PriceService.SaveSources(["eodhd:demo-key"]);
    var rf = new RouteFake(r => r.RequestUri!.AbsolutePath.StartsWith("/api/search/")
      ? R("""[{"Code":"IWDA","Exchange":"XETRA","Currency":"EUR","ISIN":"IE00B4L5Y983"}]""")
      : R("""{"code":"IWDA.XETRA","close":98.75,"timestamp":1766088000}"""));
    PriceService.Connection = () => rf;
    var got = FetchSync("IE00B4L5Y983");
    Check("eodhd fetches price with source", got.TryGetValue("IE00B4L5Y983", out var ep) && ep.Value == 98.75m && ep.Currency == "EUR" && ep.Source == "EODHD" && rf.Seen.Count == 2, rf.Seen.Count);
    rf.Seen.Clear();
    got = FetchSync("IE00B4L5Y983");
    Check("eodhd uses cached symbol (1 request)", got["IE00B4L5Y983"].Value == 98.75m && rf.Seen.Count == 1, rf.Seen.Count);

    rf = new RouteFake(r => r.RequestUri!.AbsolutePath.StartsWith("/api/search/")
      ? R("""[{"Code":"ABC","Exchange":"STU","Currency":"EUR","ISIN":""},{"Code":"ABC","Exchange":"XETRA","Currency":"EUR","ISIN":""}]""")
      : r.RequestUri.AbsolutePath.StartsWith("/api/real-time/")
        ? R("""{"code":"ABC.XETRA","close":"NA","previousClose":"NA"}""")
        : R("""[{"date":"2026-12-18","close":42.25}]"""));
    PriceService.Connection = () => rf;
    got = FetchSync("DE0001234567");
    Check("eodhd prefers XETRA and falls back to EOD", got.TryGetValue("DE0001234567", out var eodp) && eodp.Value == 42.25m && rf.Seen[1].RequestUri!.AbsolutePath.Contains("ABC.XETRA"), rf.Seen.Count);

    rf = new RouteFake(r => r.RequestUri!.AbsolutePath.StartsWith("/api/search/")
      ? R("""[{"Code":"RKLB","Exchange":"US","Currency":"USD","ISIN":"US7731221062"}]""")
      : r.RequestUri.AbsolutePath.Contains("USDEUR.FOREX")
        ? R("""{"code":"USDEUR.FOREX","close":0.95,"timestamp":1766088000}""")
        : R("""{"code":"RKLB.US","close":20.00,"timestamp":1766088000}"""));
    PriceService.Connection = () => rf;
    got = FetchSync("US7731221062");
    Check("eodhd converts USD-only stock to EUR", got.TryGetValue("US7731221062", out var fxP) && fxP.Value == 19.00m && fxP.Currency == "EUR", fxP);

    Money.Use("USD");
    PriceService.SaveSources(["twelvedata:td-key"]);
    Check("twelvedata hosts", PriceService.Host == "api.openfigi.com, api.twelvedata.com", PriceService.Host);
    rf = new RouteFake(r => r.RequestUri!.Host == "api.openfigi.com"
      ? R("""[{"data":[{"ticker":"AAPL","exchCode":"US"}]}]""")
      : R("""{"symbol":"AAPL","currency":"USD","close":"234.50","timestamp":1766088000}"""));
    PriceService.Connection = () => rf;
    got = FetchSync("US0378331005");
    Check("twelvedata + openfigi fetches USD", got.TryGetValue("US0378331005", out var tp) && tp.Value == 234.50m && tp.Currency == "USD" && tp.Source == "Twelve Data");

    // Multi-provider fallback in EUR: Finnhub + Frankfurter FX for US stock, EODHD fallback for EU ETF, and EODHD daily limit respected
    Money.Use("EUR");
    int usedBefore = PriceService.UsedToday("eodhd");
    PriceService.SaveSources(["finnhub:fh-key", $"eodhd:demo-key|limit={usedBefore + 2}"]);
    Check("multi-provider active name", PriceService.ActiveName == "Finnhub, EODHD", PriceService.ActiveName);
    rf = new RouteFake(r => r.RequestUri!.Host == "api.openfigi.com"
      ? R("""[{"data":[{"ticker":"EUNL","exchCode":"GY"}]},{"data":[{"ticker":"EUN2","exchCode":"GY"}]}]""")
      : r.RequestUri.Host == "finnhub.io"
        ? R("""{"c":200.00,"t":1766088000}""")
        : r.RequestUri.Host == "api.frankfurter.dev"
          ? R("""{"base":"USD","rates":{"EUR":0.92}}""")
          : r.RequestUri.AbsolutePath.StartsWith("/api/search/")
            ? R("""[{"Code":"EUNL","Exchange":"XETRA","Currency":"EUR","ISIN":"IE00B4L5Y984"}]""")
            : R("""{"code":"EUNL.XETRA","close":101.20,"timestamp":1766088000}"""));
    PriceService.Connection = () => rf;
    var multiTask = PriceService.Fetch(["US0378331005", "IE00B4L5Y984", "IE00B4L5Y985"], _ => { }); Wait(multiTask);
    got = multiTask.Result;
    Check("finnhub + frankfurter converts US stock to EUR", got.TryGetValue("US0378331005", out var fhp) && fhp.Value == 184.00m && fhp.Currency == "EUR" && fhp.Source == "Finnhub", fhp);
    Check("EU ETF skips finnhub and falls back to EODHD", got.TryGetValue("IE00B4L5Y984", out var eup) && eup.Value == 101.20m && eup.Source == "EODHD", eup);
    Check("EODHD daily limit stops extra calls", !got.ContainsKey("IE00B4L5Y985") && PriceService.UsedToday("eodhd") == usedBefore + 2, PriceService.UsedToday("eodhd"));
    // a refusal or a dead connection of one provider does not stop the others, and loses no price already found
    Dictionary<string, Price> Mixed(Func<HttpRequestMessage, HttpResponseMessage> finnhub, List<string> refused, params string[] isins)
    {
        rf = new RouteFake(r => r.RequestUri!.Host switch
        {
            "api.openfigi.com" => R("[" + string.Join(",", isins.Select((_, i) => $"{{\"data\":[{{\"ticker\":\"T{i}\",\"exchCode\":\"US\"}}]}}")) + "]"),
            "finnhub.io" => finnhub(r), "api.frankfurter.dev" => R("""{"rates":{"EUR":0.5}}"""),
            _ => r.RequestUri.AbsolutePath.StartsWith("/api/search/") ? R("""[{"Code":"X","Exchange":"XETRA","Currency":"EUR","ISIN":""}]""") : R("""{"close":7,"timestamp":1766088000}"""),
        });
        PriceService.Connection = () => rf;
        var t = PriceService.Fetch(isins, _ => { }, refused.Add); Wait(t); return t.Result;
    }
    PriceService.SaveSources(["finnhub:fh-key", "eodhd:demo-key"]);
    int Asked(string host) => rf.Seen.Count(r => r.RequestUri!.Host == host);
    var said = new List<string>();
    got = Mixed(r => r.RequestUri!.Query.Contains("T0") ? R("""{"c":10,"t":1766088000}""") : R("", 429), said, "US0000000001", "US0000000002", "US0000000003");
    Check("429: earlier price kept, others from the next provider", got.Count == 3 && got["US0000000001"].Value == 5m && got["US0000000003"].Source == "EODHD", string.Join(" ", got));
    Check("429: not asked again, and reported", Asked("finnhub.io") == 2 && said.Count == 1 && said[0].StartsWith("Finnhub: "), string.Join(" ", said));
    got = Mixed(r => r.RequestUri!.Query.Contains("T0") ? R("", 403) : R("""{"c":10,"t":1766088000}"""), [], "US0000000011", "US0000000012");
    Check("403: only that security goes to the next provider", got["US0000000011"].Source == "EODHD" && got["US0000000012"].Source == "Finnhub", string.Join(" ", got));
    got = Mixed(_ => throw new TaskCanceledException(), [], "US0000000021", "US0000000022");
    Check("timeout: the next provider is used", got.Count == 2 && Asked("finnhub.io") == 1, got.Count);
    PriceService.SaveSources(["eodhd:demo-key"]); int calls = PriceService.UsedToday("eodhd"); PriceService.Connection = () => new RouteFake(_ => R("", 429));
    var refusedAll = PriceService.Fetch(["US0000000031"], _ => { }); try { Wait(refusedAll); _ = refusedAll.Result; Check("nothing at all is an error", false); } catch (AggregateException x2) { Check("nothing at all is an error", x2.InnerException is HttpRequestException, x2); }
    Check("refused calls count", PriceService.UsedToday("eodhd") == calls + 1, PriceService.UsedToday("eodhd"));

    // the right exchange, and pence
    PriceService.SaveSources(["twelvedata:td-key"]);
    Dictionary<string, Price> Twelve(string exchange, string currency, string isin) { rf = new RouteFake(r => r.RequestUri!.Host == "api.openfigi.com" ? R($"[{{\"data\":[{{\"ticker\":\"ABC\",\"exchCode\":\"{exchange}\"}}]}}]") : R($"{{\"currency\":\"{currency}\",\"close\":\"250\",\"timestamp\":1766088000}}")); PriceService.Connection = () => rf; return FetchSync(isin); }
    got = Twelve("GY", "EUR", "DE0000000041"); Check("Xetra ticker asked at Xetra", got.Count == 1 && rf.Seen[^1].RequestUri!.Query.Contains("mic_code=XETR"), rf.Seen[^1].RequestUri);
    got = Twelve("QQ", "EUR", "DE0000000042"); Check("unknown exchange is not guessed", got.Count == 0 && rf.Seen.Count == 1, rf.Seen.Count);
    Money.Use("GBP");
    foreach (var (code, i) in new[] { ("GBp", 1), ("GBX", 2) }) { got = Twelve("LN", code, $"GB000000005{i}"); Check($"{code} is pence", got.Values.SingleOrDefault() is { Value: 2.5m, Currency: "GBP" }, string.Join(" ", got)); }
    got = Twelve("LN", "GBP", "GB0000000053"); Check("GBP is pounds", got.Values.SingleOrDefault()?.Value == 250m, string.Join(" ", got));
    PriceService.SaveSources(["eodhd:demo-key"]);
    PriceService.Connection = () => new RouteFake(r => r.RequestUri!.AbsolutePath.StartsWith("/api/search/") ? R("""[{"Code":"ABC","Exchange":"LSE","Currency":"GBX","ISIN":""}]""") : R("""{"close":250,"timestamp":1766088000}"""));
    got = FetchSync("GB0000000054"); Check("EODHD pence", got.Values.SingleOrDefault() is { Value: 2.5m, Currency: "GBP" }, string.Join(" ", got));
    PriceService.SaveSources([]);
    Check("saving empty clears sources", PriceService.Sources.Count == 0 && !File.Exists(sources));
    Console.WriteLine($"failures {fails}"); return fails; } }
