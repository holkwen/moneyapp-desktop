using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace MoneyAppDesktop;

public sealed class WrongPasswordException() : Exception("Wrong password, or the file is damaged.");

/// <summary>The contents of an entry in the file. From and To work as in Transaction; one of them may be empty.</summary>
public sealed record NewEntry(DateOnly Date, decimal Amount, string Category, string Subcategory, string From, string To, string Note)
{
    public string Uid { get; init; } = ""; // given when it is first saved
    public long N { get; init; }
    public string Time { get; init; } = "";
    public bool Opening { get; init; }
    // Amount is the value in the main currency; these are set for an account in another one
    public decimal? FromAmount { get; init; }
    public decimal? ToAmount { get; init; }

    public static NewEntry Of(Transaction t) => new(t.Date, t.Amount, t.Category, t.Subcategory, t.From, t.To, t.Note)
        { Uid = t.Uid, N = t.Id, Time = t.TimeText, Opening = t.Kind == Kind.Opening, FromAmount = t.FromAmount, ToAmount = t.ToAmount };
}

/// <summary>Without Before it adds an entry, without After it deletes one. With Category, Record, Rate, Account, Rule or Skip it changes only that.</summary>
public sealed record Edit(NewEntry? Before, NewEntry? After)
{
    public CategoryChange? Category { get; init; }
    public static Edit Of(CategoryChange change) => new(null, null) { Category = change };
    public RecordChange? Record { get; init; }
    public static Edit Of(RecordChange change) => new(null, null) { Record = change };
    public RateChange? Rate { get; init; }
    public AccountChange? Account { get; init; }
    public RuleChange? Rule { get; init; }
    public static Edit Of(RuleChange change) => new(null, null) { Rule = change };
    /// <summary>The id of a recurring payment that will not happen. It is kept like a deleted entry, so no device adds it.</summary>
    public string? Skip { get; init; }
    /// <summary>For an added recurring payment: the time of change to save instead of now. Such entries have the category names of the file.</summary>
    public string? Stamp { get; init; }
}

/// <summary>Reads the encrypted files made by MoneyApp and saves changes to them. The format is described in MoneyApp\FORMAT.md.</summary>
public static class BackupFile
{
    private const string Prefix = "money-backup-";

    public static bool IsBackup(string path) => Path.GetExtension(path).ToLowerInvariant() is ".moneyapp" or ".json";

    /// <summary>The newest backup in the same folder; names contain the date and time, so they sort correctly.</summary>
    public static string Newest(string path)
    {
        if (!IsBackup(path) || !Path.GetFileName(path).StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return path;
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return Directory.EnumerateFiles(folder, Prefix + "*.json").Append(path).MaxBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)!;
    }

    /// <summary>Categories get their names in the given language: "en", "de", or empty for the names as entered.</summary>
    public static Ledger Load(string path, string password, string language = "")
    {
        string text;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            text = reader.ReadToEnd();
        try { return Read(Decrypt(text, password), language); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or NullReferenceException)
        {
            throw new InvalidDataException("This is not a valid MoneyApp backup.", ex);
        }
    }

    /// <summary>Makes a new file, and refuses to replace an existing one.</summary>
    public static void Create(string path, string password, string currency, string account, decimal balance)
    {
        string salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)), now = Stamp("");
        string text = Encrypt(salt, 600_000, password, NewFile.Create(currency, account, balance, now).ToJsonString(BrokerRecords.Readable), now);
        Read(Decrypt(text, password));
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Overwrite(stream, Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// Saves changes into the file, after keeping a copy in <paramref name="copies"/>, and returns the edits that undo them.
    /// Edits must have the category names used in the file. Other entries are not touched, and other devices merge the changes by id and time. Writes into the same file: replacing
    /// it could leave two files on Google Drive.
    /// </summary>
    public static IReadOnlyList<Edit> Save(string path, string password, IReadOnlyList<Edit> edits, string copies)
    {
        // no other program on this PC can write to the file until this is finished
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        byte[] before = new byte[stream.Length];
        stream.ReadExactly(before);
        string next;
        var inverse = new List<Edit>();
        try
        {
            string text = new UTF8Encoding(false, true).GetString(before);
            byte[] plain = Decrypt(text, password);
            int count = Read(plain).All.Count;
            var root = JsonNode.Parse(plain)!;
            foreach (var edit in edits) inverse.Insert(0, Change(root, edit));
            next = Encrypt(text, password, root.ToJsonString(BrokerRecords.Readable), Stamp(""));
            var saved = Read(Decrypt(next, password));
            foreach (var r in edits.Select(e => e.Record).OfType<RecordChange>())
                if (!BrokerRecords.Same(r.Id == BrokerRecords.PricesId ? saved.Prices : saved.Records.GetValueOrDefault(r.Id), r.After)) throw new InvalidDataException("The new file could not be verified.");
            foreach (var r in edits.Select(e => e.Rule).OfType<RuleChange>())
                if (saved.Rules.GetValueOrDefault(r.Key) != r.After) throw new InvalidDataException("The new file could not be verified.");
            if (saved.All.Count != count + edits.Count(e => e.Before == null) - edits.Count(e => e.After == null))
                throw new InvalidDataException("The new file could not be verified.");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or DecoderFallbackException or NullReferenceException)
        {
            throw new InvalidDataException("This is not a valid MoneyApp file.", ex);
        }

        Directory.CreateDirectory(copies);
        string copy = Path.Combine(copies, $"money {DateTime.Now:yyyy-MM-dd HHmmss-fff}.moneyapp");
        File.WriteAllBytes(copy, before);
        if (!File.ReadAllBytes(copy).AsSpan().SequenceEqual(before)) throw new IOException("The safety copy could not be saved.");

        byte[] after = Encoding.UTF8.GetBytes(next);
        try
        {
            Overwrite(stream, after);
            byte[] check = new byte[stream.Length];
            stream.Position = 0;
            stream.ReadExactly(check);
            if (!check.AsSpan().SequenceEqual(after)) throw new IOException("The file was not saved correctly.");
        }
        catch (IOException ex)
        {
            try { Overwrite(stream, before); }
            catch (IOException) { throw new IOException($"{ex.Message} The original is saved as {copy}.", ex); }
            throw new IOException($"{ex.Message} The original was restored.", ex);
        }
        Prune(copies);
        return inverse;
    }

    /// <summary>Keeps the newest 30 copies and the first one of every day.</summary>
    private static void Prune(string copies)
    {
        try
        {
            var files = Directory.GetFiles(copies, "money ????-??-?? *.moneyapp").Order(StringComparer.Ordinal).ToList();
            var keep = files.TakeLast(30).Concat(files.GroupBy(f => Path.GetFileName(f)[..16]).Select(day => day.First())).ToHashSet();
            foreach (var f in files) if (!keep.Contains(f)) File.Delete(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* tidied up next time */ }
    }

    private static Edit Change(JsonNode root, Edit edit)
    {
        if (edit.Category is { } c)
        {
            if (root["categories"] is not JsonObject categories) root["categories"] = categories = [];
            root["schema"] = Math.Max(2, (int)root["schema"]!);
            var info = categories[c.Key] as JsonObject;
            if (CategoryInfo.Read(info) != c.Before) throw new InvalidDataException("The category was changed on another device in the meantime. Press F5 and try again.");
            string time = Stamp((string?)info?["modified"] ?? "");
            if (info == null) categories[c.Key] = info = [];
            c.After.Write(info, time);
            return Edit.Of(new CategoryChange(c.Key, c.After, c.Before));
        }
        if (edit.Record is { } record)
        {
            if (root["investments"] is not JsonObject investments) root["investments"] = investments = [];
            if (root["categories"] is not JsonObject) root["categories"] = new JsonObject();
            root["schema"] = Math.Max(3, (int)root["schema"]!);
            var old = investments[record.Id] as JsonObject;
            if (!BrokerRecords.Same(old == null || BrokerRecords.IsDeleted(old) ? null : old, record.Before))
                throw new InvalidDataException("The broker data was changed on another device in the meantime. Press F5 and try again.");
            var fresh = record.After == null ? new JsonObject { ["deleted"] = true } : BrokerRecords.Contents(record.After);
            fresh["modified"] = Stamp((string?)old?["modified"] ?? "");
            investments[record.Id] = fresh;
            return Edit.Of(new RecordChange(record.Id, record.After, record.Before));
        }
        if (edit.Rate != null || edit.Account != null)
        {
            foreach (string part in new[] { "categories", "investments", "accounts", "currencies" }) if (root[part] is not JsonObject) root[part] = new JsonObject();
            root["schema"] = Math.Max(4, (int)root["schema"]!);
            string name = edit.Rate?.Code ?? edit.Account!.Account;
            var all = root[edit.Rate != null ? "currencies" : "accounts"]!.AsObject();
            var item = all[name] as JsonObject;
            string time = Stamp((string?)item?["modified"] ?? "");
            if (edit.Account is { } account)
            {
                if (((string?)item?["currency"] ?? "") != account.Before) throw new InvalidDataException("The account was changed on another device in the meantime. Press F5 and try again.");
                all[name] = new JsonObject { ["currency"] = account.After, ["modified"] = time };
                return new(null, null) { Account = account with { Before = account.After, After = account.Before } };
            }
            var rate = edit.Rate!;
            string day = rate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (item == null) all[name] = item = new JsonObject { ["name"] = rate.Name, ["decimals"] = CurrencyBook.Empty.Decimals(name), ["rates"] = new JsonObject() };
            var rates = item["rates"]!.AsObject();
            if (rates[day] is { } now ? RateText.ForFile(decimal.Parse((string)now!, CultureInfo.InvariantCulture)) != (rate.Before is { } b ? RateText.ForFile(b) : "") : rate.Before != null)
                throw new InvalidDataException("The rate was changed on another device in the meantime. Press F5 and try again.");
            if (rate.After is { } next) rates[day] = RateText.ForFile(next); else rates.Remove(day);
            item["modified"] = time;
            return new(null, null) { Rate = rate with { Before = rate.After, After = rate.Before } };
        }
        if (edit.Rule is { } change)
        {
            foreach (string part in new[] { "categories", "investments", "accounts", "currencies", "recurring" }) if (root[part] is not JsonObject) root[part] = new JsonObject();
            root["schema"] = Math.Max(change.After?.Owed == true ? 6 : 5, (int)root["schema"]!);
            var rules = root["recurring"]!.AsObject();
            var item = rules[change.Key] as JsonObject;
            if ((item == null || BrokerRecords.IsDeleted(item) ? null : Rule.Read(item)) != change.Before) throw new InvalidDataException("The recurring payment was changed on another device in the meantime. Press F5 and try again.");
            string time = Stamp((string?)item?["modified"] ?? "");
            if (item == null || change.After == null) rules[change.Key] = item = [];
            if (change.After is { } rule) rule.Write(item); else item["deleted"] = true;
            item["modified"] = time;
            return Edit.Of(new RuleChange(change.Key, change.After, change.Before));
        }
        var book = BookOf(root);
        var (entries, deleted) = (root["entries"]!.AsArray(), root["deleted"]!.AsObject());
        if (edit.Skip is { } skipped)
        {
            if (entries.Any(e => (string?)e!["id"] == skipped)) throw new InvalidDataException("The entry was changed on another device in the meantime. Press F5 and try again.");
            deleted[skipped] = Stamp((string?)deleted[skipped] ?? "");
            return new(null, null); // cannot be undone: other devices may already know it
        }
        string uid = edit.Before?.Uid ?? (edit.After!.Uid.Length > 0 ? edit.After.Uid : Guid.NewGuid().ToString());
        var current = entries.FirstOrDefault(e => (string?)e!["id"] == uid) as JsonObject;
        if ((edit.Before == null) != (current == null) || (current != null && Describe(current, book) != edit.Before))
            throw new InvalidDataException("The entry was changed on another device in the meantime. Press F5 and try again.");
        string stamp = edit.Stamp ?? Stamp((string?)current?["modified"] ?? (string?)deleted[uid] ?? "");
        if (edit.After is not { } after)
        {
            entries.Remove(current);
            deleted[uid] = stamp;
            return new(null, edit.Before);
        }

        long cents = (long)(after.Amount * 100);
        long? Units(string account, decimal? amount)
        {
            if (amount is not { } a) return null;
            decimal units = book.Of(account) is { Length: > 0 } code ? a * (decimal)Math.Pow(10, book.Decimals(code)) : -1;
            return units is >= 0 and <= CurrencyBook.MaxUnits && units == Math.Truncate(units) ? (long)units : throw new InvalidDataException("An entry is incomplete.");
        }
        long? fromUnits = Units(after.From, after.FromAmount), toUnits = Units(after.To, after.ToAmount);
        if (cents < 0 || cents > CurrencyBook.MaxUnits || cents != after.Amount * 100 || (cents == 0 && !after.Opening && fromUnits is null or 0 && toUnits is null or 0) || (after.From.Length == 0 && after.To.Length == 0) || after.From == after.To)
            throw new InvalidDataException("An entry is incomplete.");
        if (current == null) entries.Add(current = new JsonObject { ["id"] = uid, ["n"] = after.N > 0 ? after.N : entries.Select(e => (long)e!["n"]!).DefaultIfEmpty().Max() + 1 });
        deleted.Remove(uid);
        current["date"] = after.Opening ? "" : after.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        current["cents"] = cents;
        foreach (var (name, value) in new[] { ("time", after.Time), ("category", after.Category), ("subcategory", after.Subcategory),
            ("from", after.From), ("to", after.To), ("note", after.Note), ("modified", stamp) }) current[name] = value;
        foreach (var (name, units) in new[] { ("fromUnits", fromUnits), ("toUnits", toUnits) }) if (units is { } u) current[name] = u; else current.Remove(name);
        if (after.Opening) current["opening"] = true;
        return new(Describe(current, book), edit.Before);
    }

    private static CurrencyBook BookOf(JsonNode root) => (int)root["schema"]! >= 4 ? CurrencyBook.Read(root["accounts"], root["currencies"]) : CurrencyBook.Empty;

    private static NewEntry Describe(JsonObject e, CurrencyBook book)
    {
        string Get(string name) => (string)e[name]!;
        bool opening = (bool?)e["opening"] ?? false;
        // converted like in Read, so that both agree
        decimal? Moved(string side) => (e[side + "Units"] is { } units ? FromUnits((long)units, book.Of(Get(side)), book) : null)
            ?? book.Convert(Get(side), (long)e["cents"]! / 100m, opening ? DateOnly.MaxValue : DateOnly.ParseExact(Get("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture));
        return new(opening ? DateOnly.MinValue : DateOnly.ParseExact(Get("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture), (long)e["cents"]! / 100m,
            Get("category"), Get("subcategory"), Get("from"), Get("to"), Get("note")) { Uid = Get("id"), N = (long)e["n"]!, Time = Get("time"), Opening = opening, FromAmount = Moved("from"), ToAmount = Moved("to") };
    }

    /// <summary>Units of an account that is in the main currency by now are of no use.</summary>
    private static decimal? FromUnits(long units, string code, CurrencyBook book) => code.Length == 0 ? null : units / (decimal)Math.Pow(10, book.Decimals(code));

    /// <summary>The current time, but always later than the change it replaces, even if this PC's clock is behind.</summary>
    private static string Stamp(string previous)
    {
        const string format = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
        string now = DateTime.UtcNow.ToString(format, CultureInfo.InvariantCulture);
        return string.CompareOrdinal(now, previous) > 0 ? now
            : DateTime.Parse(previous, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal).AddMilliseconds(1).ToString(format, CultureInfo.InvariantCulture);
    }

    private static void Overwrite(FileStream stream, byte[] bytes)
    {
        stream.Position = 0;
        stream.Write(bytes);
        stream.SetLength(bytes.Length);
        stream.Flush(true);
    }

    /// <summary>Keeps salt and iterations of the old file: the phone recognises its password by them.</summary>
    private static string Encrypt(string oldFile, string password, string plain, string created)
    {
        using var old = JsonDocument.Parse(oldFile);
        string salt = old.RootElement.GetProperty("salt").GetString()!;
        return Encrypt(salt, old.RootElement.GetProperty("iterations").GetInt32(), password, plain, created);
    }

    private static string Encrypt(string salt, int iterations, string password, string plain, string created)
    {
        const int version = 2; // the data is compressed with gzip before it is encrypted
        byte[] iv = RandomNumberGenerator.GetBytes(12), data = Compress(Encoding.UTF8.GetBytes(plain)), output = new byte[data.Length + 16]; // iv must be new every time
        using var aes = new AesGcm(KeyOf(password, salt, iterations), 16);
        aes.Encrypt(iv, data, output.AsSpan(0, data.Length), output.AsSpan(data.Length), HeaderOf("moneyapp-backup", version, created, iterations, salt, Convert.ToBase64String(iv)));
        return new JsonObject
        {
            ["format"] = "moneyapp-backup", ["version"] = version, ["created"] = created, ["iterations"] = iterations, ["salt"] = salt,
            ["iv"] = Convert.ToBase64String(iv), ["data"] = Convert.ToBase64String(output),
        }.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize)) gzip.Write(data);
        return output.ToArray();
    }

    private static byte[] Decompress(byte[] data)
    {
        using var input = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] HeaderOf(string format, int version, string created, int iterations, string salt, string iv) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{format}|{version}|{created}|{iterations}|{salt}|{iv}"));

    /// <summary>Slow on purpose, so the last key is kept while the app runs.</summary>
    private static byte[] KeyOf(string password, string salt, int iterations)
    {
        if (_lastKey is { } k && k.Id == (password, salt, iterations)) return k.Key;
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), Convert.FromBase64String(salt), iterations, HashAlgorithmName.SHA256, 32);
        _lastKey = ((password, salt, iterations), key);
        return key;
    }
    private static ((string, string, int) Id, byte[] Key)? _lastKey;

    private static byte[] Decrypt(string text, string password)
    {
        using var json = JsonDocument.Parse(text);
        var b = json.RootElement;
        string Get(string name) => b.GetProperty(name).GetString() ?? throw new FormatException();
        int version = b.GetProperty("version").GetInt32(), iterations = b.GetProperty("iterations").GetInt32();
        if (Get("format") != "moneyapp-backup") throw new FormatException();
        if (version is not (1 or 2)) throw new InvalidDataException("This backup was made by a newer version of MoneyApp.");
        if (iterations is < 100_000 or > 10_000_000) throw new FormatException();

        byte[] header = HeaderOf(Get("format"), version, Get("created"), iterations, Get("salt"), Get("iv"));
        byte[] sealedData = Convert.FromBase64String(Get("data")), iv = Convert.FromBase64String(Get("iv"));
        if (sealedData.Length < 16 || iv.Length != 12) throw new FormatException();

        byte[] key = KeyOf(password, Get("salt"), iterations);
        byte[] plain = new byte[sealedData.Length - 16];
        using var aes = new AesGcm(key, 16);
        try { aes.Decrypt(iv, sealedData.AsSpan(0, plain.Length), sealedData.AsSpan(plain.Length), plain, header); }
        catch (AuthenticationTagMismatchException) { throw new WrongPasswordException(); }
        return version == 2 ? Decompress(plain) : plain; // version 1 is not compressed
    }

    private static Ledger Read(byte[] plain, string language = "")
    {
        using var json = JsonDocument.Parse(plain);
        var root = json.RootElement;
        int schema = root.GetProperty("schema").GetInt32();
        if (schema is < 1 or > 6) throw new InvalidDataException("This backup was made by a newer version of MoneyApp.");
        string currency = root.GetProperty("currency").GetString()!;
        var infos = schema == 1 ? [] : root.GetProperty("categories").EnumerateObject().ToDictionary(c => c.Name, c => CategoryInfo.Read(JsonNode.Parse(c.Value.GetRawText())));
        var book = new CategoryBook(infos, root.GetProperty("entries").EnumerateArray().Select(e =>
            (e.GetProperty("category").GetString()!, e.GetProperty("subcategory").GetString()!, e.GetProperty("from").GetString()!, e.GetProperty("to").GetString()!)), language);
        var rates = schema < 4 ? CurrencyBook.Empty : CurrencyBook.Read(JsonNode.Parse(root.GetProperty("accounts").GetRawText()), JsonNode.Parse(root.GetProperty("currencies").GetRawText()));
        var all = new List<Transaction>();
        foreach (var e in root.GetProperty("entries").EnumerateArray())
        {
            string Get(string name) => e.GetProperty(name).GetString() ?? throw new FormatException();
            bool opening = e.TryGetProperty("opening", out var o) && o.GetBoolean();
            string from = Get("from"), to = Get("to"), category = Get("category"), sub = Get("subcategory"), time = Get("time");
            var date = opening ? DateOnly.MinValue : DateOnly.ParseExact(Get("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            decimal value = e.GetProperty("cents").GetInt64() / 100m;
            // the units are missing only if two devices gave accounts with the same name different currencies
            decimal? Moved(string side, string account) => (e.TryGetProperty(side, out var units) ? FromUnits(units.GetInt64(), rates.Of(account), rates) : null) ?? rates.Convert(account, value, opening ? DateOnly.MaxValue : date);
            all.Add(new(e.GetProperty("n").GetInt64(), opening ? Kind.Opening : book.KindOf(category, from, to), currency,
                value, book.Show(category), book.Show(category, sub), date,
                time.Length == 0 ? null : TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture), from, to, Get("note"), "", "") { Uid = Get("id"), Key = $"{category}|{sub}",
                FromAmount = Moved("fromUnits", from), ToAmount = Moved("toUnits", to), FromCode = rates.Of(from), ToCode = rates.Of(to) });
        }
        var records = new Dictionary<string, JsonObject>();
        if (schema >= 3)
            foreach (var (id, node) in JsonNode.Parse(root.GetProperty("investments").GetRawText())!.AsObject())
                if (node is not JsonObject o) throw new FormatException();
                else if (!BrokerRecords.IsDeleted(o)) records[id] = o;
        var rules = new Dictionary<string, Rule>();
        if (schema >= 5)
            foreach (var (key, node) in JsonNode.Parse(root.GetProperty("recurring").GetRawText())!.AsObject())
                if (node is not JsonObject o) throw new FormatException();
                else if (!BrokerRecords.IsDeleted(o)) rules[key] = Rule.Read(o);
        var known = all.Select(t => t.Uid).Concat(root.GetProperty("deleted").EnumerateObject().Select(d => d.Name)).ToHashSet();
        var ledger = Ledger.Create(all, 0, book, records, rates, rules, known);
        BrokerRecords.Read(ledger.Records); // reports damaged ones
        BrokerRecords.ReadPrices(ledger.Prices);
        return ledger;
    }
}

public sealed class PasswordWindow : Window
{
    private readonly PasswordBox _box = new() { Margin = new(0, 8, 0, 12) };
    private readonly CheckBox _remember = new() { Content = SavedPassword.HelloOn ? L.T("Remember on this PC (protected by Windows Hello)") : L.T("Remember on this PC (protected by your Windows login)"), IsChecked = true };

    public string Password => _box.Password;
    public bool Remember => _remember.IsChecked == true;

    public PasswordWindow(string fileName, bool retry)
    {
        (Title, Width, SizeToContent, ResizeMode, WindowStartupLocation, ShowInTaskbar) =
            (L.T("Backup password"), 440, SizeToContent.Height, ResizeMode.NoResize, WindowStartupLocation.CenterOwner, false);
        var ok = new Button { Content = L.T("Open"), IsDefault = true, MinWidth = 90, Margin = new(0, 0, 8, 0) };
        ok.Click += (_, _) => DialogResult = true;
        Content = new StackPanel
        {
            Margin = new(20),
            Children =
            {
                new TextBlock { Text = (retry ? L.T("That password did not work, or the file is damaged.") + "\n" : "") + L.F("Password for {0}", fileName), TextWrapping = TextWrapping.Wrap },
                _box, _remember,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0),
                    Children = { ok, new Button { Content = L.T("Cancel"), IsCancel = true, MinWidth = 90 } },
                },
            },
        };
        Loaded += (_, _) => _box.Focus();
    }
}
