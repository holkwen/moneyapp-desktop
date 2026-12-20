using System.Text.Json.Nodes;

namespace MoneyAppDesktop;

/// <summary>What the file knows about a category or subcategory. Group is empty if none was chosen, and always for subcategories.</summary>
public sealed record CategoryInfo(string Group, string Name, string English, string German, bool Hidden)
{
    public static readonly CategoryInfo Empty = new("", "", "", "", false);

    public string For(string language) => language switch { "en" when English.Length > 0 => English, "de" when German.Length > 0 => German, _ => Name };

    public static CategoryInfo Read(JsonNode? node)
    {
        if (node is not JsonObject o) return Empty;
        string Get(string name) => (string?)o["names"]?[name] ?? "";
        return new((string?)o["group"] ?? "", Get(""), Get("en"), Get("de"), (bool?)o["hidden"] ?? false);
    }

    public void Write(JsonObject o, string modified)
    {
        if (o["names"] is not JsonObject names) o["names"] = names = [];
        foreach (var (key, value) in new[] { ("", Name), ("en", English), ("de", German) }) // other languages are kept
            if (value.Length > 0) names[key] = value; else names.Remove(key);
        (o["group"], o["hidden"], o["modified"]) = (Group, Hidden, modified);
    }
}

public sealed record CategoryChange(string Key, CategoryInfo Before, CategoryInfo After);

/// <summary>
/// Groups and shown names of all categories. Entries in the file keep the name a category was created with (its key); everything
/// in this program sees the shown name, and ToFile turns it back. MoneyApp\core.js uses the same rules.
/// </summary>
public sealed class CategoryBook
{
    public const string Expense = "expense", Income = "income", Transfer = "transfer", Investment = "investment", Refund = "refund", Correction = "correction";
    public static readonly CategoryBook Empty = new(new Dictionary<string, CategoryInfo>(), [], "");

    private readonly IReadOnlyDictionary<string, CategoryInfo> _infos;
    private readonly Dictionary<string, Dictionary<string, string>> _shown = new() { [""] = [] }; // by category key; "" holds the categories themselves
    private readonly Dictionary<string, int> _counts = [];
    private readonly Dictionary<string, (int Out, int In, int Between)> _use = [];

    public CategoryBook(IReadOnlyDictionary<string, CategoryInfo> infos, IEnumerable<(string Category, string Sub, string From, string To)> used, string language)
    {
        _infos = infos;
        var all = new Dictionary<string, HashSet<string>> { [""] = [] };
        void Note(string category, string sub)
        {
            if (category.Length == 0) return;
            all[""].Add(category);
            if (!all.TryGetValue(category, out var subs)) all[category] = subs = [];
            if (sub.Length > 0) subs.Add(sub);
        }
        foreach (var (category, sub, from, to) in used)
        {
            Note(category, sub);
            _counts[category] = _counts.GetValueOrDefault(category) + 1;
            if (sub.Length > 0) _counts[KeyOf(category, sub)] = _counts.GetValueOrDefault(KeyOf(category, sub)) + 1;
            var u = _use.GetValueOrDefault(category);
            _use[category] = from.Length > 0 && to.Length > 0 ? (u.Out, u.In, u.Between + 1) : from.Length > 0 ? (u.Out + 1, u.In, u.Between) : (u.Out, u.In + 1, u.Between);
        }
        foreach (string key in infos.Keys)
        {
            var (category, sub) = Split(key);
            Note(category, sub);
        }

        foreach (var (parent, keys) in all) // two different categories never get the same shown name, or saving would mix them up
        {
            var (names, taken) = (new Dictionary<string, string>(), new HashSet<string>());
            // the starter categories follow the app's language, unless a language was chosen or the user renamed them
            string Wanted(string k) => Info(parent.Length > 0 ? KeyOf(parent, k) : k).For(language) is { Length: > 0 } n ? n
                : parent.Length == 0 && NewFile.StarterName(k, language.Length > 0 ? language : L.Code) is { } s ? s : k;
            foreach (string k in keys.OrderBy(k => Wanted(k) != k).ThenBy(k => k, StringComparer.Ordinal))
            {
                string name = taken.Contains(Wanted(k)) ? $"{Wanted(k)} ({k})" : Wanted(k);
                taken.Add(name);
                names[k] = name;
            }
            _shown[parent] = names;
        }
    }

    public static string KeyOf(string category, string sub) => sub.Length > 0 ? $"{category}\n{sub}" : category;

    public static (string Category, string Sub) Split(string key)
    {
        int i = key.IndexOf('\n');
        return i < 0 ? (key, "") : (key[..i], key[(i + 1)..]);
    }

    public CategoryInfo Info(string key) => _infos.GetValueOrDefault(key, CategoryInfo.Empty);
    public int Count(string key) => _counts.GetValueOrDefault(key);

    /// <summary>Every category, each followed by its subcategories.</summary>
    public IEnumerable<string> Keys => _shown[""].OrderBy(x => x.Value, StringComparer.CurrentCulture)
        .SelectMany(c => _shown[c.Key].OrderBy(x => x.Value, StringComparer.CurrentCulture).Select(s => KeyOf(c.Key, s.Key)).Prepend(c.Key));

    public string Show(string category) => _shown[""].GetValueOrDefault(category, category);
    public string Show(string category, string sub) => _shown.TryGetValue(category, out var names) ? names.GetValueOrDefault(sub, sub) : sub;

    private string Find(string parent, string shown) =>
        _shown.TryGetValue(parent, out var names) && names.FirstOrDefault(x => x.Value == shown).Key is { } key ? key : shown;

    /// <summary>An entry with the names used in the file. A name that is not known yet becomes a new category.</summary>
    public NewEntry ToFile(NewEntry e)
    {
        if (e.Opening) return e;
        string category = Find("", e.Category);
        return e with { Category = category, Subcategory = Find(category, e.Subcategory) };
    }

    // ---- groups ----

    private string GroupOf(string category) => Info(category).Group;

    /// <summary>The group to show: what was chosen, or else how the category is used.</summary>
    public string Effective(string category)
    {
        if (GroupOf(category) is { Length: > 0 } g) return g;
        var u = _use.GetValueOrDefault(category);
        return u.Between > u.Out + u.In ? Transfer : u.In > u.Out ? Income : Expense;
    }

    /// <summary>
    /// The group decides, never the name; without a group, the direction of the money does. Money that comes back in an expense
    /// category is a refund; interest and dividends in an investment category are income.
    /// </summary>
    public Kind KindOf(string category, string from, string to)
    {
        if (from.Length > 0 && to.Length > 0) return Kind.Transfer;
        string group = GroupOf(category);
        if (group == Correction) return Kind.Correction;
        return from.Length > 0 ? (group == Investment ? Kind.Investment : Kind.Expense) : group is Refund or Expense ? Kind.Refund : Kind.Income;
    }

    // ---- what forms offer, in shown names ----

    public bool Hidden(string category, string sub)
    {
        string key = Find("", category);
        return Info(key).Hidden || (sub.Length > 0 && Info(KeyOf(key, Find(key, sub))).Hidden);
    }

    /// <summary>Categories set up in the file for money going out (0), coming in (1) or moving between accounts (2), used or not.</summary>
    public IEnumerable<(string Category, string Subcategory)> Defined(int type)
    {
        foreach (string key in _infos.Keys)
        {
            var (category, sub) = Split(key);
            string group = sub.Length > 0 ? Effective(category) : GroupOf(category);
            bool fits = type switch
            {
                0 => group is Expense or Investment or Correction,
                1 => group is Income or Refund or Investment or Correction,
                _ => group == Transfer,
            };
            var shown = (Show(category), sub.Length > 0 ? Show(category, sub) : "");
            if (fits && !Hidden(shown.Item1, shown.Item2)) yield return shown;
        }
    }
}
