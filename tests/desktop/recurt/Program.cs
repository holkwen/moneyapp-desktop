// Recurring payments: dates, the file, the windows, and the same file in the phone's code. Invented data only.
// Args: folder, recurring-cases.json; or: read, file from the phone, its dump
using System.IO; using System.Reflection; using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading;
using System.Runtime.InteropServices; using System.Text.Json.Nodes; using MoneyAppDesktop;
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
  // presses OK in message boxes, and remembers their texts
  delegate bool Each(nint window, nint data);
  [DllImport("user32.dll")] static extern bool EnumWindows(Each each, nint data);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(nint parent, Each each, nint data);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, System.Text.StringBuilder text, int size);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint window, System.Text.StringBuilder text, int size);
  [DllImport("user32.dll")] static extern bool PostMessage(nint window, uint message, nint w, nint l);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
  static readonly List<string> asked = [];
  static int early; // boxes met while Windows was still building them
  static void AnswerBoxes() => new Thread(() => { for (; ; Thread.Sleep(150)) EnumWindows((h, _) => {
      var s = new System.Text.StringBuilder(500); GetClassName(h, s, 500); GetWindowThreadProcessId(h, out int id); if (id != Environment.ProcessId || s.ToString() != "#32770") return true;
      var texts = new List<string>(); nint ok = 0; bool said = false; EnumChildWindows(h, (c, _) => { var t = new System.Text.StringBuilder(500); GetClassName(c, t, 500); bool button = t.ToString() == "Button"; if (ok == 0 && button) ok = c; GetWindowText(c, t, 500); texts.Add(t.ToString()); said |= !button && t.Length > 0; return true; }, 0);
      if (ok == 0 || !said || !IsWindowVisible(h)) { early++; return true; } // not complete yet: its text would be missed
      lock (asked) asked.Add(string.Join(" ", texts)); PostMessage(ok, 0xF5, 0, 0); Thread.Sleep(300); return false; }, 0); }) { IsBackground = true }.Start();
  static bool Asked(string part) { lock (asked) { bool yes = asked.Any(x => x.Contains(part)); asked.Clear(); return yes; } }

  static long? Cents(decimal? v) => (long?)(v * 100);
  static JsonObject Dump(Ledger l, DateOnly today) => new() {
    ["today"] = today.ToString("yyyy-MM-dd"), ["balances"] = new JsonObject(l.Balances(DateOnly.MaxValue).Select(b => KeyValuePair.Create(b.Key, (JsonNode?)JsonValue.Create(b.Value)))),
    ["due"] = new JsonArray(Recurring.Due(l, today).Select(p => (JsonNode)$"{p.Id} {p.Date:yyyy-MM-dd}").ToArray()), ["upcoming"] = new JsonArray(Outlook.Of(l, today).Moves.Select(m => (JsonNode)$"{m.Id} {m.Date:yyyy-MM-dd} {Cents(m.FromAfter)} {Cents(m.ToAfter)}").ToArray()) };

  [STAThread] static int Main(string[] a) {
    Console.OutputEncoding = System.Text.Encoding.UTF8; const string pw = "test-password-123"; var inv = System.Globalization.CultureInfo.InvariantCulture;
    DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", inv);
    if (a[0] == "read") {
      var want = JsonNode.Parse(File.ReadAllText(a[2]))!; var got = Dump(BackupFile.Load(a[1], pw), D((string)want["today"]!));
      foreach (var part in new[] { "balances", "due", "upcoming" }) Check("same " + part + " as the phone", part == "balances" ? want[part]!.AsObject().All(b => (decimal)b.Value! == (decimal)got[part]![b.Key]!) : JsonNode.DeepEquals(want[part], got[part]), $"{want[part]!.ToJsonString()} {got[part]!.ToJsonString()}");
      return fails; }
    shots = a[0];
    foreach (var c in JsonNode.Parse(File.ReadAllText(a[1]))!.AsArray()) {
      var o = c!["rule"]!.DeepClone().AsObject(); foreach (var (k, v) in new (string, JsonNode)[] { ("since", (string)o["start"]!), ("end", ""), ("ask", false), ("paused", false), ("cents", 100L), ("category", "x"), ("subcategory", ""), ("from", "A"), ("to", ""), ("note", "") }) if (!o.ContainsKey(k)) o[k] = v;
      var r = Rule.Read(o); var today = D((string)c["today"]!); string currency = (string)c["currency"]!, name = (string)c["name"]!;
      string due = string.Join(",", Recurring.Due(new Dictionary<string, Rule> { ["a"] = r }, new HashSet<string>(), today, currency).Select(p => $"{p.Planned:yyyy-MM-dd}>{p.Date:yyyy-MM-dd}")), next = string.Join(",", Recurring.Next(r, today, currency, Math.Max(1, c["next"]!.AsArray().Count)).Select(d => d.ToString("yyyy-MM-dd")));
      Check($"dates: {name}", due == string.Join(",", c["due"]!.AsArray().Select(p => $"{p![0]}>{p[1]}")) && next == string.Join(",", c["next"]!.AsArray().Select(x => (string)x!)), $"{due} | {next}"); }

    foreach (var c in JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(a[1])!, "outlook-cases.json")))!.AsArray()) {
      var today = D((string)c!["today"]!); string S(JsonNode? o, string n) => (string?)o![n] ?? ""; var known = c["deleted"]?.AsArray().Select(x => (string)x!).ToHashSet() ?? [];
      var list = c["entries"]!.AsArray().Select((e, i) => new Transaction(i, (bool?)e!["opening"] == true ? Kind.Opening : S(e, "from").Length > 0 ? Kind.Expense : Kind.Income, "EUR", (long)e["cents"]! / 100m, "", "", S(e, "date") is { Length: > 0 } d ? D(d) : default, null, S(e, "from"), S(e, "to"), "", "", "") { Uid = S(e, "id") }).ToList();
      var rules = c["rules"]!.AsObject().ToDictionary(r => r.Key, r => new Rule(D(S(r.Value, "start")), 1, S(r.Value, "unit") is { Length: > 0 } u ? u : Rule.Month, false, Rule.Keep, D(S(r.Value, "start")), null, (bool?)r.Value!["ask"] == true, (bool?)r.Value["paused"] == true, (long)r.Value["cents"]! / 100m, "", "", S(r.Value, "from"), S(r.Value, "to"), "", (bool?)r.Value["owed"] == true));
      var o = Outlook.Of(Ledger.Create(list, 0, rules: rules, known: known), today); string? Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", inv);
      var moves = new JsonArray(o.Moves.Select(m => (JsonNode)new JsonArray(m.Id, Day(m.Date), Cents(m.FromAfter), Cents(m.ToAfter))).ToArray()); var accounts = new JsonArray(o.Accounts.Select(x => (JsonNode)new JsonArray(x.Account, Cents(x.Now), Cents(x.Lowest), Day(x.After?.Date), x.After?.Id, x.About, Day(x.Below))).ToArray());
      Check($"outlook: {(string)c["name"]!}", moves.ToJsonString() == c["moves"]!.ToJsonString() && accounts.ToJsonString() == c["accounts"]!.ToJsonString(), $"{moves.ToJsonString()} {accounts.ToJsonString()}");
      if (c["end"] is JsonObject end) Check($"month end: {(string)c["name"]!}", end.Count == o.Expected.Count && end.All(e => (long)e.Value! == Cents(o.Expected[e.Key])), string.Join(" ", o.Expected)); }

    { var t = D("2026-09-20"); var r = new Rule(D("2026-08-01"), 1, Rule.Month, false, Rule.Next, D("2026-08-01"), null, false, false, 900, "x", "", "A", "", ""); var over = r with { End = D("2026-08-31") };
      Check("changed rules count from the right day", Recurring.Revise(over, r, t).Since == t && Recurring.Revise(over, over with { Amount = 1 }, t).Since == r.Since && Recurring.Revise(r, r with { End = D("2026-12-31") }, t).Since == r.Since && Recurring.Revise(r, r with { Start = D("2026-08-10") }, t).Since == t);
      Check("open questions come first", Recurring.NeedsAnswers(r with { Ask = true }, r) && !Recurring.NeedsAnswers(r, r with { Ask = true, Amount = 1 }) && Recurring.NeedsAnswers(r, r with { Since = t })); }
    // the file
    var now = DateOnly.FromDateTime(DateTime.Today); string box = Path.Combine(shots, "recurring-pc.moneyapp"), side = Path.Combine(shots, "side"); File.Delete(box); BackupFile.Create(box, pw, "EUR", "Giro", 10000);
    var rent = new Rule(now.AddDays(-70), 5, Rule.Week, false, Rule.Keep, now.AddDays(-70), null, false, false, 900, "Housing", "", "Giro", "", "Flat");
    var undo = BackupFile.Save(box, pw, [Edit.Of(new RuleChange("rent", null, rent))], side); var l = BackupFile.Load(box, pw); Check("rule saved and read", l.Rules["rent"] == rent);
    Check("refuses an outdated change", Throws(() => BackupFile.Save(box, pw, [Edit.Of(new RuleChange("rent", rent with { Amount = 1 }, null))], side)));
    BackupFile.Save(box, pw, undo, side); Check("undone", BackupFile.Load(box, pw).Rules.Count == 0); BackupFile.Save(box, pw, [Edit.Of(new RuleChange("rent", null, rent))], side);
    BackupFile.Save(box, pw, [new(null, null) { Rate = new("USD", "Dollar", now, null, 0.9m) }], side); Check("a rate keeps the rules", BackupFile.Load(box, pw).Rules["rent"] == rent);
    var gone = Recurring.Due(BackupFile.Load(box, pw), now)[0]; BackupFile.Save(box, pw, [new(null, null) { Skip = gone.Id }], side); Check("skipped", Recurring.Due(BackupFile.Load(box, pw), now).Count == 2);

    string copies = (string)typeof(MainWindow).GetMethod("SettingsFile", Any)!.Invoke(null, ["copies"])!;
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (_, x) => { Check("UI " + x.Exception, false); x.Handled = true; };
    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) => { if (o is Window { Owner: not null } d) d.Left = -6000; }));
    Theme.Apply(app, false); AnswerBoxes();
    w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false }; typeof(MainWindow).GetField("_bankRestored", Any)!.SetValue(w, true); typeof(MainWindow).GetField("_password", Any)!.SetValue(w, pw); w.Show();
    Ledger L() => F<Ledger>(w, "_ledger"); decimal Bal(string n = "Giro") => L().Balances(DateOnly.MaxValue)[n]; string Status() => ((TextBlock)w.FindName("Status")).Text; int Undos() => F<System.Collections.ICollection>(w, "_undo").Count;
    try {
      Directory.CreateDirectory(copies); string safety = Path.Combine(copies, "money 2020-01-01 000000-000.moneyapp"); File.Copy(box, safety, true); var bytes = File.ReadAllBytes(safety); w.Load(safety); Check("a safety copy is not changed", File.ReadAllBytes(safety).SequenceEqual(bytes)); File.Delete(safety);
      w.Load(box); Idle(); Check("due payments added on opening", Bal() == 8200 && Status().StartsWith("Recurring entries added: 2"), $"{Bal()} {Status()}"); Check("not on the undo list", Undos() == 0);
      w.Load(box); Check("only once", Bal() == 8200 && !Status().StartsWith("Recurring"));
      var raw = Entries(box, pw).First(e => ((string)e["id"]!).StartsWith("r|rent|")); Check("fixed time of change", (string)raw["modified"]! == ((string)raw["id"]!)[^10..] + "T00:00:00.000Z", raw.ToJsonString());

      // a new entry that repeats, with past payments
      Dialog(() => Call("OnNewEntry", null, null), d => { var r = F<RepeatFields>(d, "_repeat"); F<TextBox>(d, "_amount").Text = "10"; F<ComboBox>(d, "_category").Text = "Subscriptions"; F<DatePicker>(d, "_date").SelectedDate = DateTime.Today.AddDays(-15); Check("off at first", !r.On && r.Every.Visibility != Visibility.Visible);
        r.Kind.SelectedIndex = 1; r.Shift.SelectedIndex = 2; Check("hint", r.Hint.Text.StartsWith("Every week. Next: ") && r.Hint.Text.EndsWith("added now: 2"), r.Hint.Text); r.Every.Text = "0"; Press(d, "Save"); Check("interval is checked", w.OwnedWindows.Count == 1); r.Every.Text = "1"; Shot(d, "recur-entry"); Press(d, "Save"); });
      Check("entry and two later ones", Bal() == 8170 && L().Rules.Count == 2, Bal()); Call("OnUndo", null, null); Check("one step to undo", Bal() == 8200 && L().Rules.Count == 1, Bal());
      // salary on the last working day, from the list
      Dialog(() => w.NewRule(w), d => { F<ComboBox>(d, "_type").SelectedIndex = 1; var r = F<RepeatFields>(d, "_repeat"); Check("starts monthly, income early", r.Kind.SelectedIndex == 2 && r.Shift.SelectedIndex == 1); r.Kind.SelectedIndex = 3; Check("no choice of days for the last one", r.Shift.Visibility != Visibility.Visible); F<TextBox>(d, "_amount").Text = "3.000"; F<ComboBox>(d, "_category").Text = "Salary"; F<DatePicker>(d, "_date").SelectedDate = DateTime.Today.AddMonths(1); Press(d, "Save"); });
      var pay = L().Rules.Single(r => r.Value.Category == "Salary"); Check("only the rule", pay.Value is { Last: true, Unit: Rule.Month, To: "Giro", Amount: 3000 } && Bal() == 8200, $"{pay.Value} {Bal()}");
      // confirm and skip
      Dialog(() => w.NewRule(w), d => { var r = F<RepeatFields>(d, "_repeat"); r.Kind.SelectedIndex = 1; r.Shift.SelectedIndex = 2; r.Ask.IsChecked = true; F<TextBox>(d, "_amount").Text = "80"; F<ComboBox>(d, "_category").Text = "Utilities"; F<DatePicker>(d, "_date").SelectedDate = DateTime.Today.AddDays(-14); Press(d, "Save"); });
      var due = (Button)w.FindName("DueButton"); Check("reminder", Bal() == 8120 && due.Visibility == Visibility.Visible && (string)due.Content == "Recurring payments to confirm: 2", $"{Bal()} {due.Content}");
      var power = L().Rules.Single(r => r.Value.Category == "Utilities"); var window = new RecurringWindow(w) { ShowActivated = false }; window.Show(); Idle(); Shot(window, "recur-window"); Check("list", F<DataGrid>(window, "_confirm").Items.Count == 2 && F<DataGrid>(window, "_rules").Items.Count == 3 && F<DataGrid>(window, "_soon").Items.Count >= 4); window.Close();
      Dialog(() => w.ConfirmPayment(Recurring.Due(L(), now)[0], w), d => { Check("no schedule while confirming", F<RepeatFields?>(d, "_repeat") == null); Shot(d, "recur-payment"); F<TextBox>(d, "_amount").Text = "95"; Press(d, "Save"); }); Check("confirmed with another amount", Bal() == 8025, Bal());
      Dialog(() => w.EditRule(power.Key, w), d => { F<DatePicker>(d, "_date").SelectedDate = DateTime.Today.AddDays(-13); Shot(d, "recur-rule"); Press(d, "Save"); }); Check("open question first", Asked("Confirm or skip what is due first") && L().Rules[power.Key] == power.Value);
      w.SkipPayment(Recurring.Due(L(), now).Single(), w); Idle(); Check("skipped, after asking", Asked("Skip this payment?") && Bal() == 8025 && due.Visibility != Visibility.Visible);
      // changing, pausing, resuming, deleting
      Dialog(() => w.EditRule("rent", w), d => { F<TextBox>(d, "_amount").Text = "950"; Press(d, "Save"); }); Check("dearer from now on", L().Rules["rent"] == rent with { Amount = 950 } && Bal() == 8025, L().Rules["rent"]);
      w.PauseRule("rent"); Check("paused", L().Rules["rent"].Paused); w.PauseRule("rent"); Check("resumed from today on", L().Rules["rent"] is { Paused: false } r2 && r2.Since == now && Bal() == 8025);
      Dialog(() => w.EditRule(pay.Key, w), d => Press(d, "Delete")); Check("rule deleted, after asking", Asked("Delete this recurring payment?") && !L().Rules.ContainsKey(pay.Key)); Call("OnUndo", null, null); Check("and back", L().Rules[pay.Key] == pay.Value);
      // an old entry becomes recurring
      var tx = (DataGrid)w.FindName("Transactions"); BackupFile.Save(box, pw, [new(null, new(now.AddDays(-200), 12, "Leisure", "", "Giro", "", ""))], side); w.Load(box); decimal was = Bal(); tx.SelectedItem = L().Entries.First(t => t.Amount == 12);
      Dialog(() => Call("OnEditEntry", null, null), d => { F<RepeatFields>(d, "_repeat").Kind.SelectedIndex = 1; Press(d, "Save"); }); int made = L().Entries.Count(t => t.Amount == 12); Check("without the weeks since", made <= 2 && L().Rules.Values.Any(r => r.Category == "Leisure" && r.Since == now), made);
      tx.SelectedItem = L().Entries.First(t => Recurring.IsFromRule(t.Uid)); Dialog(() => Call("OnEditEntry", null, null), d => { Check("no schedule on an added entry", F<RepeatFields?>(d, "_repeat") == null); Press(d, "Delete"); }); int after = L().Entries.Count; w.Load(box); Check("a deleted one does not come back", L().Entries.Count == after);
      // coming back on another day
      typeof(MainWindow).GetField("_day", Any)!.SetValue(w, now.AddDays(-1)); Call("OnReturn", null, EventArgs.Empty); Check("looks again on a new day", F<DateOnly>(w, "_day") == now);
      // an entry with a later date that is more than there is
      var warning = (Button)w.FindName("LowButton"); Check("no warning while there is enough", warning.Visibility != Visibility.Visible);
      w.Apply([new(null, new(now.AddDays(10), 20000, "Leisure", "", "Giro", "", "Boat"))], "x"); Idle(); Check("warning", warning.Visibility == Visibility.Visible && ((TextBlock)w.FindName("LowText")).Text.StartsWith("Giro may fall below zero on "), ((TextBlock)w.FindName("LowText")).Text);
      var ahead = new RecurringWindow(w) { ShowActivated = false }; ahead.Show(); Idle(); Shot(ahead, "recur-outlook"); var lines = F<StackPanel>(ahead, "_low").Children.OfType<TextBlock>().Select(x => new System.Windows.Documents.TextRange(x.ContentStart, x.ContentEnd).Text).ToList(); ahead.Close();
      Check("lowest balance", lines.Count == 2 && lines[1].StartsWith("Giro: ") && lines[1].Contains("-") && lines[1].Contains(", after "), string.Join(" | ", lines));
      // a card that takes all it is owed from the account every month
      w.Apply([new(null, new(now, 300, "Leisure", "", "Card", "", ""))], "x"); Idle();
      Dialog(() => w.NewRule(w), d => { var r = F<RepeatFields>(d, "_repeat"); Check("only for transfers", r.Owed.Visibility != Visibility.Visible); F<ComboBox>(d, "_type").SelectedIndex = 2; Check("offered", r.Owed.Visibility == Visibility.Visible && r.Ask.Visibility == Visibility.Visible);
        F<ComboBox>(d, "_category").Text = "Transfer"; F<ComboBox>(d, "_from").SelectedItem = "Giro"; F<ComboBox>(d, "_to").SelectedItem = "Card"; r.Shift.SelectedIndex = 2; F<DatePicker>(d, "_date").SelectedDate = DateTime.Today.AddDays(5); r.Owed.IsChecked = true; r.Owed.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check("no amount, always asked", F<TextBox>(d, "_amount").Visibility != Visibility.Visible && r.Ask.Visibility != Visibility.Visible && r.Hint.Text.Contains("all that is owed") && r.Hint.Text.Contains("what Card owes"), r.Hint.Text); Shot(d, "recur-owed"); Press(d, "Save"); });
      var card = L().Rules.Single(r => r.Value.Owed); Check("rule for the card", card.Value is { Amount: 0, Ask: true, From: "Giro", To: "Card" }, card.Value); var pull = Outlook.Of(L(), now).Moves.Single(m => m.Owed); Check("takes what is owed", pull is { Amount: 300, ToAfter: 0, About: true }, pull);
      w.Apply([new(null, new(now, 50, "Leisure", "", "Card", "", ""))], "x"); Idle(); Check("grows with the card", Outlook.Of(L(), now).Moves.Single(m => m.Owed).Amount == 350);
      var tile = ((ItemsControl)w.FindName("HeroTiles")).Items.Cast<Tile>().SingleOrDefault(t => t.Label == "Expected"); var coming = Outlook.Of(L(), now); Check("expected at month end", tile != null && tile.Value == "≈ " + Money.Whole(coming.Expected.Values.Sum()) && tile.Note.Contains(coming.End.ToString("d")), tile); Shot(w, "recur-overview");
      var cards = new RecurringWindow(w) { ShowActivated = false }; cards.Show(); Idle(); Shot(cards, "recur-card"); cards.Close();
      Dialog(() => w.EditRule(card.Key, w), d => { Check("still ticked", F<RepeatFields>(d, "_repeat").Settles); F<DatePicker>(d, "_date").SelectedDate = DateTime.Today; Press(d, "Save"); }); Check("due today", (string)due.Content == "Recurring payments to confirm: 1", due.Content);
      Dialog(() => w.ConfirmPayment(Recurring.ToConfirm(L(), now).Single(), w), d => { Check("amount filled in", F<TextBox>(d, "_amount").Text is "350" or "350,00" or "350.00", F<TextBox>(d, "_amount").Text); Press(d, "Save"); }); Check("card paid off", Bal("Card") == 0 && due.Visibility != Visibility.Visible, Bal("Card"));
      File.WriteAllText(Path.Combine(shots, "recurring-pc.json"), Dump(L(), now.AddDays(75)).ToJsonString());
    } catch (Exception x) { Check(x.ToString(), false); }
    Console.WriteLine($"message boxes met too early: {early}"); Console.WriteLine($"failures {fails}"); w.Close(); return fails; }
  static bool Throws(Action f) { try { f(); return false; } catch (InvalidDataException) { return true; } }
  static IEnumerable<JsonObject> Entries(string file, string pw) => JsonNode.Parse((byte[])typeof(BackupFile).GetMethod("Decrypt", Any)!.Invoke(null, [File.ReadAllText(file), pw])!)!["entries"]!.AsArray().Select(e => e!.AsObject());
}
