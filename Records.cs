using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MoneyAppDesktop;

/// <summary>Adds a broker record to the file (no Before), changes it, or deletes it (no After).</summary>
public sealed record RecordChange(string Id, JsonObject? Before, JsonObject? After);

/// <summary>Broker data as it is saved in the MoneyApp file under "investments". MoneyApp\FORMAT.md describes it.</summary>
public static class BrokerRecords
{
    private const string OwnSource = "own", Seconds = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", Day = "yyyy-MM-dd";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public const string PricesId = "prices|latest";

    public static JsonObject Write(IReadOnlyDictionary<string, Price> prices)
    {
        var values = new JsonObject();
        foreach (var (isin, p) in prices.OrderBy(p => p.Key, StringComparer.Ordinal)) values[isin] = new JsonObject { ["price"] = Text(p.Value), ["time"] = p.Time.ToString(Seconds, Inv) };
        return new() { ["source"] = "prices", ["values"] = values };
    }

    public static Dictionary<string, Price> ReadPrices(JsonObject? o) => o == null ? [] : o["values"]!.AsObject().ToDictionary(v => v.Key,
        v => new Price(decimal.Parse((string)v.Value!["price"]!, NumberStyles.AllowDecimalPoint, Inv), DateTime.ParseExact((string)v.Value!["time"]!, Seconds, Inv, DateTimeStyles.None)) { Currency = Money.Code });

    public static string IdOf(BrokerMove m) => $"{m.Source}|{m.Key}";
    public static string IdOf(Trade t) => $"{OwnSource}|{t.Id}";

    public static JsonObject Write(BrokerMove m)
    {
        var original = new JsonObject();
        foreach (var (column, text) in m.Original) original[column] = text;
        return new()
        {
            ["source"] = m.Source, ["broker"] = m.Broker, ["when"] = m.When.ToString(Seconds, Inv), ["type"] = m.Type.ToString(), ["isin"] = m.Isin, ["name"] = m.Name,
            ["shares"] = Text(m.Shares), ["cash"] = Text(m.Cash), ["fee"] = Text(m.Fee), ["tax"] = Text(m.Tax), ["price"] = Text(m.Price), ["value"] = Text(m.Value),
            ["partner"] = m.Partner, ["partnerAccount"] = m.PartnerAccount, ["text"] = m.Text, ["planned"] = m.Planned, ["original"] = original,
        };
    }

    public static JsonObject Write(Trade t) => new()
    {
        ["source"] = OwnSource, ["broker"] = t.Broker, ["date"] = t.Date.ToString(Day, Inv), ["type"] = t.Type.ToString(), ["isin"] = t.Isin, ["name"] = t.Name,
        ["shares"] = Text(t.Shares), ["amount"] = Text(t.Amount), ["tax"] = Text(t.Tax), ["plan"] = t.Plan, ["known"] = t.Known.ToString(Seconds, Inv), ["entered"] = t.Entered.ToString(Seconds, Inv),
    };

    /// <summary>All moves (also those not understood) and typed trades. Throws FormatException if a record is damaged.</summary>
    public static (List<BrokerMove> Moves, List<Trade> Trades) Read(IReadOnlyDictionary<string, JsonObject> records)
    {
        var (moves, trades) = (new List<BrokerMove>(), new List<Trade>());
        foreach (var (id, o) in records)
        {
            string Get(string name) => (string?)o[name] ?? throw new FormatException($"The record {id} has no {name}.");
            decimal Number(string name) => decimal.Parse(Get(name), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Inv);
            DateTime Time(string name) => DateTime.ParseExact(Get(name), Seconds, Inv, DateTimeStyles.None);
            string source = Get("source"), key = id[(id.IndexOf('|') + 1)..];
            if (!Enum.TryParse(Get("type"), out MoveType type)) throw new FormatException($"The record {id} has an unknown type.");
            if (source == OwnSource)
            {
                trades.Add(new(key, Get("broker"), DateOnly.ParseExact(Get("date"), Day, Inv), type, Get("isin"), Get("name"), Number("shares"), Number("amount"), Number("tax"),
                    (bool)o["plan"]!, Time("known")) { Entered = Time("entered") });
                continue;
            }
            var original = o["original"]!.AsObject().ToDictionary(c => c.Key, c => (string?)c.Value ?? "");
            // a later version of the program may understand the line
            if (type == MoveType.Unknown && BrokerRules.All.FirstOrDefault(i => i.Id == source) is { } importer && BrokerImporter.Read(importer, original) is { Type: not MoveType.Unknown } now) { moves.Add(now); continue; }
            moves.Add(new(Get("broker"), Time("when"), type, Get("isin"), Get("name"), Number("shares"), Number("cash"), Number("fee"), Number("tax"), Number("price"), Number("value"),
                Get("partner"), Get("partnerAccount"), Get("text"), key) { Planned = (bool)o["planned"]!, Source = source, Original = original });
        }
        return (moves.DistinctBy(IdOf).ToList(), trades); // a line understood later may be there twice
    }

    /// <summary>What has to be saved so that the file contains these moves. Records that are in the file but not here are kept.</summary>
    public static List<RecordChange> Missing(IReadOnlyDictionary<string, JsonObject> saved, IEnumerable<BrokerMove> moves) =>
        moves.Select(m => new RecordChange(IdOf(m), saved.GetValueOrDefault(IdOf(m)), Write(m))).Where(c => !Same(c.Before, c.After)).ToList();

    /// <summary>Saved lines from the time these moves cover, from the same broker, that are not among them.</summary>
    public static int NotIn(IReadOnlyList<BrokerMove> saved, IReadOnlyList<BrokerMove> moves)
    {
        var keys = moves.Select(IdOf).ToHashSet();
        var ranges = moves.Where(m => m.Type != MoveType.Unknown).GroupBy(m => m.Source).ToDictionary(g => g.Key, g => (First: g.Min(m => m.When), Last: g.Max(m => m.When)));
        return saved.Count(m => ranges.TryGetValue(m.Source, out var r) && m.When >= r.First && m.When <= r.Last && !keys.Contains(IdOf(m)));
    }

    /// <summary>Ignores the time of the last change and the order of the fields.</summary>
    public static bool Same(JsonObject? a, JsonObject? b) => a == null || b == null ? a == b : JsonNode.DeepEquals(Contents(a), Contents(b));

    public static JsonObject Contents(JsonObject o)
    {
        var copy = o.DeepClone().AsObject();
        copy.Remove("modified");
        return copy;
    }

    public static bool IsDeleted(JsonObject o) => (bool?)o["deleted"] ?? false;
    private static string Text(decimal d) => d.ToString(Inv);
}
