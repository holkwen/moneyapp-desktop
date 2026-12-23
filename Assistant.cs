using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MoneyAppDesktop;

public sealed class AssistantSettings
{
    public const string LmStudio = "LM Studio", Strata = "Strata";
    private static string KeyFile => MainWindow.SettingsFile("assistant-key.bin");

    public bool On { get; set; }
    /// <summary>Strata, or anything else for LM Studio.</summary>
    public string Server { get; set; } = "";
    public int Port { get; set; } = 1234;
    public int StrataPort { get; set; } = 47831;
    public string Model { get; set; } = "";
    public string Language { get; set; } = "";

    [JsonIgnore] public string Name => Server == Strata ? Strata : LmStudio;

    public Assistant Connect() => Server == Strata ? new(StrataPort, Strata, ReadKey()) : new(Port);

    /// <summary>The API key of Strata, encrypted by Windows for the current user. Empty if there is none.</summary>
    public static string ReadKey()
    {
        try { return File.Exists(KeyFile) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), null, DataProtectionScope.CurrentUser)) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { return ""; }
    }

    public static void SaveKey(string key)
    {
        if (key.Length == 0) { File.Delete(KeyFile); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(KeyFile)!);
        File.WriteAllBytes(KeyFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
    }

    public static AssistantSettings Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<AssistantSettings>(File.ReadAllText(path)) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(string path)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, JsonSerializer.Serialize(this)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* asked again next time */ }
    }
}

public sealed class AssistantException(string message) : Exception(message);

/// <summary>
/// Talks to a language model in LM Studio or Strata. The address is always this PC itself (127.0.0.1), without proxy or redirects, so
/// this program sends nothing anywhere else. Nothing is sent before the user turns this on and opens the tab.
/// </summary>
public sealed class Assistant(int port, string server = AssistantSettings.LmStudio, string key = "")
{
    private const int MaxRounds = 10, MaxTokens = 8000, MaxTurns = 8;

    /// <summary>Tests replace this to answer without a real server.</summary>
    public static Func<HttpMessageHandler> Connection { get; set; } = () => new HttpClientHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false };

    private readonly HttpClient _client = Client(port, key);
    private readonly List<(string Question, string Answer)> _earlier = [];

    private static HttpClient Client(int port, string key)
    {
        var client = new HttpClient(Connection()) { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = Timeout.InfiniteTimeSpan };
        if (key.Length > 0) client.DefaultRequestHeaders.Authorization = new("Bearer", key);
        return client;
    }

    public void Forget() => _earlier.Clear();

    /// <summary>The models loaded now. Loading one is left to the server, as a second one may not fit into memory.</summary>
    public async Task<List<string>> LoadedModels()
    {
        bool strata = server == AssistantSettings.Strata;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var reply = await _client.GetAsync(strata ? "v1/models" : "api/v0/models", limit.Token);
            if (strata && reply.StatusCode == HttpStatusCode.Unauthorized) throw WrongKey();
            var answer = JsonNode.Parse(await reply.EnsureSuccessStatusCode().Content.ReadAsStringAsync(limit.Token));
            if (strata) // it may also list models that make pictures
                return answer?["data"]?.AsArray().Where(m => (string?)m?["status"]?["value"] is null or "loaded"
                    && (m?["architecture"]?["output_modalities"] is not JsonArray made || made.Any(x => (string?)x == "text"))).Select(m => (string)m!["id"]!).ToList() ?? [];
            return answer?["data"]?.AsArray().Where(m => (string?)m?["state"] == "loaded" && (string?)m?["type"] is "llm" or "vlm").Select(m => (string)m!["id"]!).ToList() ?? [];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            throw new AssistantException(strata ? L.T("Strata does not answer. Start it and load a model.") : "LM Studio does not answer. Start it and turn on its server in the Developer section.");
        }
    }

    private static AssistantException WrongKey() => new(L.T("Strata does not accept the API key. Copy it from the Serving page in Strata and enter it under Server…"));

    /// <summary>Progress gets the answer so far (true), or what is happening until it begins (false).</summary>
    public async Task<string> Ask(string model, string question, string language, AssistantTools tools, JsonArray definitions, Action<string, bool> progress, CancellationToken cancel)
    {
        var messages = new JsonArray { Message("system", tools.Instructions()) };
        foreach (var (q, a) in _earlier)
        {
            tools.RememberText(q);
            messages.Add(Message("user", q));
            messages.Add(Message("assistant", a));
        }
        tools.RememberText(question);
        messages.Add(Message("user", question + "\n\n" + LanguageNote(question, language)));
        for (int round = 0; round < MaxRounds; round++)
        {
            progress(round == 0 ? "Thinking…" : "Reading the figures…", false);
            var body = new JsonObject { ["model"] = model, ["temperature"] = 0, ["max_tokens"] = MaxTokens, ["stream"] = true, ["messages"] = messages.DeepClone() };
            if (round < MaxRounds - 1) body["tools"] = definitions.DeepClone(); // the last round must answer
            var (text, calls, finish) = await Stream(body, progress, cancel);
            if (calls.Count == 0)
            {
                text = text.Trim();
                if (text.Length == 0) throw new AssistantException(finish == "length" ? "The model thought for too long without answering. Try a simpler question." : "The model gave no answer. Try asking differently.");
                if (finish == "length") text += " …";
                _earlier.Add((question, text));
                if (_earlier.Count > MaxTurns) _earlier.RemoveAt(0);
                return text;
            }
            var reply = Message("assistant", text);
            reply["tool_calls"] = new JsonArray(calls.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments },
            }).ToArray());
            messages.Add(reply);
            progress("Calculating…", false);
            foreach (var c in calls)
            {
                var result = Message("tool", tools.Run(c.Name, c.Arguments));
                result["tool_call_id"] = c.Id;
                messages.Add(result);
            }
        }
        throw new AssistantException("The model asked for more and more figures without answering. Try a simpler question.");
    }

    /// <summary>One question without tools and without earlier ones, answered in the given JSON form.</summary>
    public async Task<string> AskJson(string model, string system, string question, JsonObject schema, CancellationToken cancel)
    {
        var (text, _, finish) = await Stream(new JsonObject
        {
            ["model"] = model, ["temperature"] = 0, ["max_tokens"] = MaxTokens, ["stream"] = true, ["messages"] = new JsonArray(Message("system", system), Message("user", question)),
            ["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "answer", ["strict"] = true, ["schema"] = schema } },
        }, (_, _) => { }, cancel);
        return finish != "length" && text.Length > 0 ? text : throw new AssistantException("The model thought for too long without answering. Try again with fewer rows.");
    }

    private static JsonObject Message(string role, string content) => new() { ["role"] = role, ["content"] = content };

    /// <summary>Category names in another language tempt models to answer in that one.</summary>
    private static string LanguageNote(string question, string language) => language.Length > 0 ? $"(Answer in {language}. Keep category names as they are.)"
        : question.Any(c => c is >= '\u0400' and <= '\u04ff') ? "(Answer in the language of this question.)"
        : "(Answer in the language of this question, which is not Russian. Keep category names as they are.)";

    private async Task<(string Text, List<(string Id, string Name, string Arguments)> Calls, string? Finish)> Stream(JsonObject body, Action<string, bool> progress, CancellationToken cancel)
    {
        var text = new StringBuilder();
        var calls = new SortedDictionary<int, (string Id, string Name, StringBuilder Arguments)>();
        string? finish = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, new MediaTypeHeaderValue("application/json")) };
            using var answer = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (server == AssistantSettings.Strata && answer.StatusCode == HttpStatusCode.Unauthorized) throw WrongKey();
            if (!answer.IsSuccessStatusCode) throw new AssistantException($"{server} refused the question ({(int)answer.StatusCode}). {Error(await answer.Content.ReadAsStringAsync(cancel))}".Trim());
            using var reader = new StreamReader(await answer.Content.ReadAsStreamAsync(cancel), Encoding.UTF8);
            while (await reader.ReadLineAsync(cancel) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string data = line[5..].Trim();
                if (data == "[DONE]") break;
                var node = JsonNode.Parse(data);
                if (node?["error"] != null) throw new AssistantException((server + " reports an error. " + Error(data)).Trim());
                if (node?["choices"] is not JsonArray { Count: > 0 } choices) continue;
                finish = (string?)choices[0]!["finish_reason"] ?? finish;
                var delta = choices[0]!["delta"];
                if ((string?)delta?["content"] is { Length: > 0 } piece) { text.Append(piece); progress(text.ToString(), true); }
                if (delta?["tool_calls"] is not JsonArray parts) continue;
                foreach (var part in parts)
                {
                    int index = (int?)part!["index"] ?? 0;
                    if (!calls.TryGetValue(index, out var call)) call = ($"call_{index}", "", new());
                    if ((string?)part["id"] is { Length: > 0 } id) call.Id = id;
                    call.Name += (string?)part["function"]?["name"];
                    call.Arguments.Append((string?)part["function"]?["arguments"]);
                    calls[index] = call;
                }
            }
            if (finish == null) throw new IOException(); // cut off in the middle
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        {
            throw new AssistantException($"The connection to {server} broke off. Is it still running, with the model loaded?");
        }
        return (text.ToString(), calls.Values.Select(c => (c.Id, c.Name, c.Arguments.ToString())).ToList(), finish);
    }

    private static string Error(string json)
    {
        try
        {
            var e = JsonNode.Parse(json)?["error"];
            string s = (e is JsonObject o ? (string?)o["message"] : e?.ToString()) ?? "";
            return s.Length > 300 ? s[..300] : s;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return ""; }
    }
}
