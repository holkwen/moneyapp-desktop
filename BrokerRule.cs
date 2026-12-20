using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MoneyAppDesktop;

/// <summary>Which column of a broker's export holds what. Empty if there is none.</summary>
public sealed record BrokerColumns
{
    public string Isin { get; init; } = "";
    public string Name { get; init; } = "";
    public string Shares { get; init; } = "";
    public string Amount { get; init; } = "";
    public string Fee { get; init; } = "";
    public string Tax { get; init; } = "";
    public string Price { get; init; } = "";
    public string Text { get; init; } = "";
    /// <summary>The other side of a transfer, and its account number.</summary>
    public string Partner { get; init; } = "";
    public string PartnerAccount { get; init; } = "";
}

/// <summary>What a line is if the columns in When match these patterns.</summary>
public sealed record BrokerType
{
    public Dictionary<string, string> When { get; init; } = [];
    /// <summary>
    /// Buy, Sell, Dividend, Interest, Fee, Tax; Transfer is money from or to another account, Internal moves it to a savings account
    /// of the broker that the export leaves out; SharesIn and SharesOut are shares arriving or leaving without a purchase or sale.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] // Buy is the default value and would be left out
    public MoveType Is { get; init; } = MoveType.Unknown;
    /// <summary>Bought by a savings plan.</summary>
    public bool Plan { get; init; }
    /// <summary>The line repeats how many shares are held, but changes nothing about them.</summary>
    public bool IgnoreShares { get; init; }
    /// <summary>Replaces the text of the line. "Split" says that new shares cost nothing.</summary>
    public string Text { get; init; } = "";
}

/// <summary>How to read the CSV export of one broker. The first line must hold the names of the columns. Contains no transactions, so it can be passed on.</summary>
public sealed partial record BrokerRule
{
    /// <summary>Saved with every record in the MoneyApp file, so never change it.</summary>
    public string Id { get; init; } = "";
    /// <summary>The name shown. The app's account for this broker must contain it.</summary>
    public string Broker { get; init; } = "";
    public string Separator { get; init; } = ";";
    public string Decimal { get; init; } = ",";
    /// <summary>The columns a file must have.</summary>
    public string[] Recognize { get; init; } = [];
    /// <summary>Patterns for the lines to read, such as those that were carried out. Others are left out.</summary>
    public Dictionary<string, string> Only { get; init; } = [];
    /// <summary>Day and time from one or more columns, such as "{date} {time}", and how it is written. Without a format, as 2026-12-31T10:15:00Z.</summary>
    public string Time { get; init; } = "";
    public string TimeFormat { get; init; } = "";
    public BrokerColumns Columns { get; init; } = new();
    /// <summary>The first one that fits counts. A line that fits none is kept, but shown as not understood.</summary>
    public BrokerType[] Types { get; init; } = [];
    /// <summary>Fees and taxes are written as negative numbers.</summary>
    public bool NegativeCharges { get; init; }
    /// <summary>The amount already has the tax deducted. The fee is always taken off.</summary>
    public bool AfterTax { get; init; }
    /// <summary>The amount of shares that arrive or leave is what they are worth, not money.</summary>
    public bool SharesHaveValue { get; init; }
    /// <summary>What tells lines apart and stays the same in the next export, such as "{id}".</summary>
    public string Key { get; init; } = "";

    [GeneratedRegex(@"\{([^}]+)\}")] private static partial Regex Placeholder();

    public static BrokerRule Parse(string json)
    {
        try
        {
            var r = JsonSerializer.Deserialize<BrokerRule>(json, BankRule.Json) ?? throw new InvalidDataException("The rule is empty.");
            if (r.Id.Length == 0 || r.Id.Contains('|') || r.Broker.Length == 0 || r.Separator.Length != 1 || r.Decimal is not ("," or ".") || r.Recognize.Length == 0 || r.Time.Length == 0 || r.Key.Length == 0 || r.Columns.Amount.Length == 0 || r.Types.Length == 0)
                throw new InvalidDataException("The rule is incomplete.");
            foreach (string p in r.Only.Values.Concat(r.Types.SelectMany(t => t.When.Values))) _ = BankRule.Expression(p);
            return r;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NullReferenceException or NotSupportedException) { throw new InvalidDataException("The rule could not be read. " + ex.Message); }
    }

    public string ToJson() => JsonSerializer.Serialize(this, BankRule.Json);
    public bool Recognizes(IReadOnlySet<string> columns) => Recognize.All(columns.Contains);

    /// <summary>Gets a column's text by name; empty if there is none. Null for lines to leave out, FormatException for those not understood.</summary>
    public BrokerMove? Read(Func<string, string> get)
    {
        bool Fits(Dictionary<string, string> patterns) => patterns.All(p => BankRule.Expression(p.Value).IsMatch(get(p.Key)));
        if (!Fits(Only)) return null;
        var culture = Decimal == "," ? CultureInfo.GetCultureInfo("de-DE") : CultureInfo.InvariantCulture;
        string Cell(string column) => column.Length == 0 ? "" : get(column);
        decimal Number(string column) => Cell(column) is { Length: > 0 } s ? decimal.Parse(s, NumberStyles.Number, culture) : 0;
        string Fill(string template) => Placeholder().Replace(template, m => get(m.Groups[1].Value));

        decimal amount = Number(Columns.Amount), fee = Number(Columns.Fee), tax = Number(Columns.Tax), shares = Number(Columns.Shares), price = Number(Columns.Price);
        if (NegativeCharges) (fee, tax) = (-fee, -tax);
        var type = Types.FirstOrDefault(t => Fits(t.When)) ?? throw new FormatException();
        if (type.Is == MoveType.Unknown) throw new FormatException();
        if (type.IgnoreShares) shares = 0;
        else if (type.Is == MoveType.Sell) shares = -Math.Abs(shares);
        bool valued = SharesHaveValue && type.Is is (MoveType.SharesIn or MoveType.SharesOut);
        var when = TimeFormat.Length > 0 ? DateTime.ParseExact(Fill(Time), TimeFormat, CultureInfo.InvariantCulture) : DateTime.Parse(Fill(Time), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        return new(Broker, when, type.Is, Cell(Columns.Isin), Cell(Columns.Name), shares, valued ? 0 : amount - fee - (AfterTax ? 0 : tax), fee, tax, price, valued ? Math.Abs(amount) : 0,
            Cell(Columns.Partner), Cell(Columns.PartnerAccount), type.Text.Length > 0 ? type.Text : Cell(Columns.Text), Fill(Key)) { Planned = type.Plan };
    }
}

/// <summary>The rules for brokers in the settings folder.</summary>
public static class BrokerRules
{
    /// <summary>A file that cannot be read is left out.</summary>
    public static IReadOnlyList<BrokerRule> All
    {
        get
        {
            var list = new List<BrokerRule>();
            try
            {
                string folder = MainWindow.SettingsFile("broker-rules");
                if (!Directory.Exists(folder)) return list;
                foreach (string path in Directory.GetFiles(folder, "*.json").Order())
                    try { list.Add(BrokerRule.Parse(File.ReadAllText(path))); } catch (InvalidDataException) { }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return list.DistinctBy(r => r.Id).ToList();
        }
    }
}
