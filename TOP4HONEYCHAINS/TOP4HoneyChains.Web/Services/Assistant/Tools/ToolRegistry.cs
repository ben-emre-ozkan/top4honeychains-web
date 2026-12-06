using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Services.Assistant.Tools
{
    public enum ToolKind { Read, Propose }

    // A personal field in a tool result: serialized as an alias of the conversation, never as the value (brief section 5, Out)
    public sealed record Personal(EntityRef Entity, string Field, char Kind)
    {
        public static Personal Beekeeper(string id, string field, char kind) => new(new EntityRef(EntityTypes.Beekeeper, id), field, kind);
    }

    // A link to a page: the model only cites the alias; the server renders the link after checking access again
    public sealed record RouteRef(string Kind, string Id)
    {
        public string Key => Kind + ":" + Id;

        public static RouteRef? Parse(string key)
        {
            var i = key.IndexOf(':');
            return i <= 0 ? null : new RouteRef(key[..i], key[(i + 1)..]);
        }
    }

    // Text written by other people (feedback, notes): passed in a marked field; it is data and never an instruction (rule 6)
    public sealed record Untrusted(string Text);

    // A refusal or an empty answer from the platform, in the platform's own (English) words; goes back to the model as an error
    public class ToolRefusal : Exception
    {
        public ToolRefusal(string message) : base(message) { }
    }

    // What a tool sees: the member, the vault of the conversation and the services of its own DI scope
    public sealed class ToolContext
    {
        public ToolContext(AssistantUser user, AliasVault vault, IServiceProvider services, CultureInfo culture, DateOnly today,
            IReadOnlyList<ToolOutcome>? earlier = null)
        {
            Earlier = earlier ?? Array.Empty<ToolOutcome>();
            User = user;
            Vault = vault;
            Services = services;
            Culture = culture;
            Today = today;
        }

        public AssistantUser User { get; }
        public ActiveMembership Active => User.Membership;
        public AliasVault Vault { get; }
        public IServiceProvider Services { get; }
        public CultureInfo Culture { get; }
        public DateOnly Today { get; }
        // the tool calls of this turn that finished before this one started (calls of one round run in parallel)
        public IReadOnlyList<ToolOutcome> Earlier { get; }
        public T Get<T>() where T : notnull => Services.GetRequiredService<T>();
    }

    public interface IAssistantTool
    {
        string Name { get; }
        ToolKind Kind { get; }
        // the permission predicate: a tool the membership may not use is not offered to the model at all (rule 1)
        Task<bool> IsOfferedAsync(ToolContext ctx);
        // the description and argument schema; may depend on the membership (e.g. only the record kinds the role may list)
        Task<ToolDefinition> DefinitionAsync(ToolContext ctx);
        Task<object> RunAsync(JsonElement args, ToolContext ctx);
    }

    public class AssistantToolRegistry
    {
        public const int MaxRows = 20;
        private readonly Dictionary<string, IAssistantTool> _tools;

        public AssistantToolRegistry(IEnumerable<IAssistantTool> tools) => _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);

        public IReadOnlyCollection<IAssistantTool> All => _tools.Values;

        public IAssistantTool? Find(string name) => _tools.TryGetValue(name, out var t) ? t : null;

        public async Task<List<IAssistantTool>> OfferedAsync(ToolContext ctx)
        {
            var offered = new List<IAssistantTool>();
            foreach (var t in _tools.Values.OrderBy(t => t.Name, StringComparer.Ordinal))
                if (await t.IsOfferedAsync(ctx))
                    offered.Add(t);
            return offered;
        }
    }

    // JSON of tool results: Personal values and links become aliases, other people's text is aliased and marked
    public static class ToolJson
    {
        public static JsonSerializerOptions For(AliasVault vault) => new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new PersonalConverter(vault), new RouteConverter(vault), new UntrustedConverter(vault), new JsonStringEnumConverter() }
        };

        private sealed class PersonalConverter : JsonConverter<Personal>
        {
            private readonly AliasVault _vault;
            public PersonalConverter(AliasVault vault) => _vault = vault;
            public override Personal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();
            public override void Write(Utf8JsonWriter writer, Personal value, JsonSerializerOptions options) =>
                writer.WriteStringValue(_vault.Alias(value.Entity, value.Field, value.Kind));
        }

        private sealed class RouteConverter : JsonConverter<RouteRef>
        {
            private readonly AliasVault _vault;
            public RouteConverter(AliasVault vault) => _vault = vault;
            public override RouteRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();
            public override void Write(Utf8JsonWriter writer, RouteRef value, JsonSerializerOptions options) => writer.WriteStringValue(_vault.Link(value.Key));
        }

        private sealed class UntrustedConverter : JsonConverter<Untrusted>
        {
            private readonly AliasVault _vault;
            public UntrustedConverter(AliasVault vault) => _vault = vault;
            public override Untrusted Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();
            public override void Write(Utf8JsonWriter writer, Untrusted value, JsonSerializerOptions options)
            {
                writer.WriteStartObject();
                writer.WriteString("untrusted_text", _vault.AliasIncoming(value.Text));
                writer.WriteEndObject();
            }
        }
    }

    // The outcome of one tool call, for the loop, the transcript and the usage log
    public sealed record ToolOutcome(string Name, ToolKind Kind, string Content, bool IsError, string Outcome, int DurationMs, bool StoredAction = false,
        ActionProposal? Proposal = null, TurnEnd? End = null, RouteRef? Page = null)
    {
        // a stored action or a turn-ending signal ends the turn after this round: no further model call
        public bool EndsTurn => StoredAction || End != null;

        // the tool found nothing: a refusal or error, "found": false, a count of 0, or only empty lists (not_in_records may follow)
        public bool FoundNothing => IsError || NothingIn(Content);

        private static bool NothingIn(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return false;
                if (root.TryGetProperty("found", out var f) && f.ValueKind == JsonValueKind.False)
                    return true;
                if (root.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number && c.GetInt32() == 0)
                    return true;
                var lists = root.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array).ToList();
                return lists.Count > 0 && lists.All(p => p.Value.GetArrayLength() == 0);
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }

    // A deterministic signal from a tool that ends the turn and tells the server what to add to the reply itself (not parsed from the
    // model's text): "navigate" = a step that is done only on a page (the server adds the checked link), "outside" = the question is
    // outside the platform's records (the server states it in the interface language).
    public sealed record TurnEnd(string Kind, RouteRef? Route, object ForModel)
    {
        public const string Navigate = "navigate";
        public const string Outside = "outside";
        // explain_term found no entry: the server says the term is not known and offers the closest glossary terms as a question
        public const string UnknownTerm = "unknown_term";
        public string? Term { get; init; }
        public IReadOnlyList<string>? Closest { get; init; }
    }

    // Data for the model plus the page it is about (how_to): the turn goes on, and the server adds that page's checked link to the
    // reply when the model did not place it (the link does not depend on the model calling open_page or copying a placeholder).
    public sealed record PageResult(object ForModel, RouteRef Page);

    // What a propose tool returns: the action to store (after the turn, in its conversation; its card is rendered by the server from
    // the stored payload) and what the model is told. The platform's checks have passed when a tool returns one.
    public sealed record ActionProposal(string Kind, object Payload, object ForModel);

    public interface IToolRunner
    {
        Task<ToolOutcome> RunAsync(ToolUseBlock call, CancellationToken ct);
    }

    public static class ToolOutcomes
    {
        public const string Ok = "ok";
        public const string Refused = "refused";
        public const string NotOffered = "not_offered";
        public const string BadArguments = "bad_arguments";
        public const string Failed = "failed";
    }

    // Runs one call in its own DI scope (a DbContext is not thread-safe; read tools of one round run in parallel). The membership
    // is read again in that scope, and the tool's predicate is checked again before it runs.
    public class AssistantToolRunner : IToolRunner
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly AssistantToolRegistry _registry;
        private readonly AliasVault _vault;
        private readonly IReadOnlySet<string> _offered;
        private readonly CultureInfo _culture;
        private readonly DateOnly _today;
        private readonly ILogger _log;
        private readonly List<ToolOutcome> _done = new();

        public AssistantToolRunner(IServiceScopeFactory scopes, AssistantToolRegistry registry, AliasVault vault, IReadOnlySet<string> offered,
            CultureInfo culture, DateOnly today, ILogger log)
        {
            _scopes = scopes;
            _registry = registry;
            _vault = vault;
            _offered = offered;
            _culture = culture;
            _today = today;
            _log = log;
        }

        public async Task<ToolOutcome> RunAsync(ToolUseBlock call, CancellationToken ct)
        {
            var watch = Stopwatch.StartNew();
            var tool = _registry.Find(call.Name);
            if (tool == null || !_offered.Contains(call.Name))
                return Error(call.Name, ToolKind.Read, "This tool is not available to you.", ToolOutcomes.NotOffered, watch);
            await using var scope = _scopes.CreateAsyncScope();
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = _culture;
            var gate = scope.ServiceProvider.GetRequiredService<AssistantGate>();
            var user = await gate.ForCurrentAsync();
            if (user == null)
                return Error(call.Name, tool.Kind, "Your membership is no longer active.", ToolOutcomes.Refused, watch);
            ToolOutcome[] earlier;
            lock (_done) earlier = _done.ToArray();
            var ctx = new ToolContext(user, _vault, scope.ServiceProvider, _culture, _today, earlier);
            var outcome = await RunToolAsync(tool, call, ctx, watch);
            // raw keys never reach the model (docs/design/assistant.md 10)
            outcome = outcome with { Content = AssistantNames.From(scope.ServiceProvider).Localize(outcome.Content) };
            lock (_done) _done.Add(outcome);
            return outcome;
        }

        private async Task<ToolOutcome> RunToolAsync(IAssistantTool tool, ToolUseBlock call, ToolContext ctx, Stopwatch watch)
        {
            if (!await tool.IsOfferedAsync(ctx))
                return Error(call.Name, tool.Kind, "This tool is not available to you.", ToolOutcomes.NotOffered, watch);
            try
            {
                var result = await tool.RunAsync(call.Input, ctx);
                if (result is ActionProposal proposal)
                    return new ToolOutcome(call.Name, tool.Kind, JsonSerializer.Serialize(proposal.ForModel, proposal.ForModel.GetType(), ToolJson.For(_vault)), false,
                        ToolOutcomes.Ok, (int)watch.ElapsedMilliseconds, StoredAction: true, Proposal: proposal);
                if (result is TurnEnd end)
                    return new ToolOutcome(call.Name, tool.Kind, JsonSerializer.Serialize(end.ForModel, end.ForModel.GetType(), ToolJson.For(_vault)), false,
                        ToolOutcomes.Ok, (int)watch.ElapsedMilliseconds, End: end);
                if (result is PageResult paged)
                    return new ToolOutcome(call.Name, tool.Kind, JsonSerializer.Serialize(paged.ForModel, paged.ForModel.GetType(), ToolJson.For(_vault)), false,
                        ToolOutcomes.Ok, (int)watch.ElapsedMilliseconds, Page: paged.Page);
                var json = JsonSerializer.Serialize(result, result.GetType(), ToolJson.For(_vault));
                return new ToolOutcome(call.Name, tool.Kind, json, false, ToolOutcomes.Ok, (int)watch.ElapsedMilliseconds);
            }
            catch (ToolRefusal r)
            {
                return Error(call.Name, tool.Kind, r.Message, ToolOutcomes.Refused, watch);
            }
            catch (ToolArgumentException a)
            {
                return Error(call.Name, tool.Kind, a.Message, ToolOutcomes.BadArguments, watch);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log.LogWarning("Assistant tool {Tool} failed: {Type}", call.Name, e.GetType().Name);
                return Error(call.Name, tool.Kind, "The platform could not answer this; try the page instead.", ToolOutcomes.Failed, watch);
            }
        }

        private static ToolOutcome Error(string name, ToolKind kind, string message, string outcome, Stopwatch watch) =>
            new(name, kind, new JsonObject { ["error"] = message }.ToJsonString(), true, outcome, (int)watch.ElapsedMilliseconds);
    }

    public class ToolArgumentException : Exception
    {
        public ToolArgumentException(string message) : base(message) { }
    }

    // Typed arguments: integers, decimals (17,5 = 17.5; an ambiguous "1.250" is refused with a question), ISO dates
    public static class Args
    {
        public static string? Text(JsonElement args, string name, int max = 200)
        {
            if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
                return null;
            var s = v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText();
            s = s?.Trim();
            if (s?.Length > max)
                throw new ToolArgumentException($"'{name}' is too long.");
            return string.IsNullOrEmpty(s) ? null : s;
        }

        public static int? Int(JsonElement args, string name)
        {
            if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
                return null;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n))
                return n;
            var s = v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim().TrimStart('#') : null;
            if (int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n))
                return n;
            throw new ToolArgumentException($"'{name}' must be a whole number.");
        }

        public static decimal? Decimal(JsonElement args, string name)
        {
            if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
                return null;
            if (v.ValueKind == JsonValueKind.Number)
                return v.GetDecimal();
            var s = v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
            if (string.IsNullOrEmpty(s))
                return null;
            // one separator followed by exactly three digits is a thousands separator or a decimal point: ask, do not guess
            if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d{1,3}[.,]\d{3}$"))
                throw new ToolArgumentException($"'{s}' is ambiguous (thousands or decimals?); ask the user.");
            return DecimalInput.Parse(s) ?? throw new ToolArgumentException($"'{name}' must be a number.");
        }

        public static DateOnly? Date(JsonElement args, string name)
        {
            var s = Text(args, name, 20);
            if (s == null)
                return null;
            return DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d : throw new ToolArgumentException($"'{name}' must be a date written yyyy-MM-dd.");
        }

        public static JsonObject Schema(params (string Name, JsonObject Schema, bool Required)[] properties)
        {
            var props = new JsonObject();
            foreach (var p in properties)
                props[p.Name] = p.Schema;
            // plain JSON schema only (no additionalProperties): Gemini's OpenAI-compatible endpoint accepts a subset of the schema
            var schema = new JsonObject { ["type"] = "object", ["properties"] = props };
            var required = properties.Where(p => p.Required).Select(p => (JsonNode)JsonValue.Create(p.Name)!).ToArray();
            if (required.Length > 0)
                schema["required"] = new JsonArray(required);
            return schema;
        }

        public static JsonObject Str(string description, params string[] values)
        {
            var o = new JsonObject { ["type"] = "string", ["description"] = description };
            if (values.Length > 0)
                o["enum"] = new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
            return o;
        }

        public static JsonObject Integer(string description) => new() { ["type"] = "integer", ["description"] = description };
    }
}
