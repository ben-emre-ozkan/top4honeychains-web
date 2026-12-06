using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using TOP4HoneyChains.Web.Services.Assistant.Tools;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    public sealed record AssistantReply(Guid? ConversationId, string Outcome, IReadOnlyList<Block> Blocks, string? Notice = null, RenderedLink? Fallback = null,
        ActionCard? Action = null);

    public sealed record ConversationSummary(Guid ConversationId, DateTime LastMessageAt, string? Title);

    public sealed record ShownMessage(string Role, IReadOnlyList<Block> Blocks, DateTime At);

    // One user message through the assistant: conversation, vault, loop, storage, usage log (docs/design/assistant.md 2, 5)
    public class AssistantService
    {
        private static readonly JsonSerializerOptions StoreJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private readonly AssistantDbContext _db;
        private readonly AssistantModelFactory _models;
        private readonly AssistantToolRegistry _registry;
        private readonly ScopeDirectoryBuilder _scopeBuilder;
        private readonly ReplyRenderer _renderer;
        private readonly IServiceScopeFactory _scopes;
        private readonly IServiceProvider _services;
        private readonly AssistantOptions _options;
        private readonly IStringLocalizer<SharedResource> _l;
        private readonly ILogger<AssistantService> _log;
        private readonly TimeProvider _clock;

        public AssistantService(AssistantDbContext db, AssistantModelFactory models, AssistantToolRegistry registry, ScopeDirectoryBuilder scopeBuilder,
            ReplyRenderer renderer, IServiceScopeFactory scopes, IServiceProvider services, IOptions<AssistantOptions> options,
            IStringLocalizer<SharedResource> l, ILogger<AssistantService> log, TimeProvider clock)
        {
            _db = db;
            _models = models;
            _registry = registry;
            _scopeBuilder = scopeBuilder;
            _renderer = renderer;
            _scopes = scopes;
            _services = services;
            _options = options.Value;
            _l = l;
            _log = log;
            _clock = clock;
        }

        private static RenderedLink MyWorkLink(IStringLocalizer l) => new("/MyWork/Index", l["Work.Title"].Value);

        private AssistantReply Notice(Guid? conversationId, string outcome, string key) =>
            new(conversationId, outcome, Array.Empty<Block>(), _l[key].Value, MyWorkLink(_l));

        public async Task<AssistantReply> SendAsync(AssistantUser user, Guid? conversationId, string text, CancellationToken ct)
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            text = (text ?? "").Trim();
            if (text.Length == 0 || text.Length > _options.MessageMaxLength)
                return Notice(conversationId, "invalid", "Assistant.TooLong");

            // the daily token budget of the organization
            var today = now.Date;
            var used = await _db.Usage.Where(u => u.OrgId == user.Membership.OrgId && u.At >= today).SumAsync(u => (long?)u.InputTokens + u.OutputTokens, ct) ?? 0;
            if (used >= _options.DailyTokensPerOrg)
                return Notice(conversationId, TurnOutcomes.Budget, "Assistant.Budget");

            AssistantConversation? conversation = null;
            if (conversationId != null)
            {
                conversation = await OwnAsync(user, conversationId.Value, ct);
                if (conversation == null)
                    return Notice(null, "not_found", "Assistant.NotFound");
            }

            var scope = await _scopeBuilder.BuildAsync(user.Membership);
            var stored = conversation == null ? new List<AliasEntry>() : await AliasesAsync(conversation.ConversationId, ct);
            var vault = new AliasVault(scope, stored);
            var aliased = vault.AliasIncoming(text);

            var history = conversation == null ? new List<ModelMessage>() : await HistoryAsync(conversation.ConversationId, ct);
            history.Add(ModelMessage.UserText(aliased));

            var culture = CultureInfo.CurrentUICulture;
            var dateToday = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
            var ctx = new ToolContext(user, vault, _services, culture, dateToday);
            var offered = await _registry.OfferedAsync(ctx);
            var definitions = new List<ToolDefinition>();
            foreach (var t in offered)
                definitions.Add(await t.DefinitionAsync(ctx));
            var runner = new AssistantToolRunner(_scopes, _registry, vault, offered.Select(t => t.Name).ToHashSet(), culture, dateToday, _log);
            var model = _models.Current();
            var loop = new AssistantLoop(model, vault, runner, _options);
            // the role's rights in the system text (prefetched, so the model need not call my_areas for them)
            var perm = _services.GetRequiredService<Permissions>();
            var names = AssistantNames.From(_services);
            var rights = Tools.MyAreasTool.Rights.Where(r => perm.Allows(r.Area, r.Action, user.Membership.OrgRole)).Select(r => names.Right(r.Area, r.Action));
            var system = AssistantInstructions.Build(user.Membership, language, dateToday, names, rights);

            var turn = await loop.RunAsync(system, history, definitions, offered.ToDictionary(t => t.Name, t => t.Kind), ct);

            // storage: nothing of a blocked turn is kept (it held a value the vault did not catch); the incident has no value
            if (turn.Outcome == TurnOutcomes.Blocked)
            {
                _db.Incidents.Add(new AssistantIncident
                {
                    At = now, UserId = user.UserId, OrgId = user.Membership.OrgId, ConversationId = conversation?.ConversationId, Kind = "last_gate",
                    Detail = string.Join(", ", (turn.GateHits ?? Array.Empty<GateHit>()).Select(h => $"{h.Kind}:{h.Field}").Distinct())
                });
                _log.LogWarning("Assistant last gate blocked a request ({Hits} hits)", turn.GateHits?.Count ?? 0);
                await LogUsageAsync(user, conversation?.ConversationId, model, turn, now, ct);
                return Notice(conversation?.ConversationId, turn.Outcome, "Assistant.Blocked");
            }

            if (conversation == null)
            {
                conversation = new AssistantConversation
                {
                    ConversationId = Guid.NewGuid(), UserId = user.UserId, MembershipId = user.Membership.MembershipId, OrgId = user.Membership.OrgId,
                    Language = language, CreatedAt = now, LastMessageAt = now
                };
                _db.Conversations.Add(conversation);
            }
            conversation.LastMessageAt = now;
            var seq = await _db.Messages.Where(m => m.ConversationId == conversation.ConversationId).MaxAsync(m => (int?)m.Seq, ct) ?? 0;
            var toStore = new List<ModelMessage> { history[^1] };
            if (!turn.Failed)
                toStore.AddRange(turn.NewMessages);
            foreach (var m in toStore)
                _db.Messages.Add(new AssistantMessage
                {
                    ConversationId = conversation.ConversationId, Seq = ++seq, Role = m.Role, Kind = KindOf(m), Content = Serialize(m),
                    Provider = m.Provider, CreatedAt = now
                });
            foreach (var (call, outcome) in turn.Tools)
            {
                var args = call.Input.GetRawText();
                _db.ToolCalls.Add(new AssistantToolCall
                {
                    ConversationId = conversation.ConversationId, Name = call.Name, Arguments = args.Length > 4000 ? args[..4000] : args,
                    Outcome = outcome.Outcome, DurationMs = outcome.DurationMs, CreatedAt = now
                });
            }
            foreach (var a in vault.Added.Where(a => a.Entity.Type != EntityTypes.Typed))
                _db.Aliases.Add(new AssistantAlias
                {
                    ConversationId = conversation.ConversationId, Alias = a.Alias, Kind = a.Kind.ToString(), EntityType = a.Entity.Type,
                    EntityKey = a.Entity.Key, Field = a.Field, CreatedAt = now
                });
            await _db.SaveChangesAsync(ct);
            await LogUsageAsync(user, conversation.ConversationId, model, turn, now, ct);

            if (turn.Failed)
                return Notice(conversation.ConversationId, turn.Outcome, turn.Outcome == TurnOutcomes.Timeout ? "Assistant.Timeout" : "Assistant.Failed");

            // the proposed action (the last one of the turn; one open action per conversation): stored now, shown as the server's card
            ActionCard? card = null;
            if (turn.Tools.Select(t => t.Outcome.Proposal).LastOrDefault(p => p != null) is { } proposal)
            {
                var actions = _services.GetRequiredService<AssistantActions>();
                var actionId = await actions.ProposeAsync(user, conversation.ConversationId, proposal.Kind, proposal.Payload);
                card = await actions.CardAsync(user, actionId);
            }
            // the server's own part of a turn ended by a tool signal (docs/design/assistant.md 9): the checked link of a page-only step,
            // the "not in the records" sentence in the interface language
            var ends = turn.Tools.Select(t => t.Outcome.End).Where(e => e != null).Select(e => e!).ToList();
            var reply = string.IsNullOrWhiteSpace(turn.Text) ? (card != null || ends.Count > 0 ? "" : _l["Assistant.NoAnswer"].Value) : turn.Text;
            reply = AssistantPages.NamesForIds(reply, key => _l[key].Value);
            var blocks = reply.Length == 0 ? new List<Block>() : await _renderer.RenderAsync(reply, vault);
            if (ends.Any(e => e.Kind == TurnEnd.Outside))
                blocks.Insert(0, new Block("p", new[] { new[] { new Segment("bold", _l["Assistant.NotInRecords"].Value) } }));
            // the unknown-term sentence only when nothing else of the turn answered (another tool's data is worded by the model)
            var answered = turn.Tools.Any(t => t.Outcome.End == null && !t.Outcome.StoredAction && !t.Outcome.FoundNothing);
            foreach (var unknown in ends.Where(e => e.Kind == TurnEnd.UnknownTerm && !answered).Take(1))
            {
                var sentence = unknown.Term is { Length: > 0 } term ? _l["Assistant.UnknownTerm", term].Value : _l["Assistant.UnknownTermPlain"].Value;
                var line = new List<Segment> { new("bold", sentence) };
                if (unknown.Closest is { Count: > 0 } closest)
                    line.Add(new Segment("text", " " + _l["Assistant.ClosestTerms", string.Join(", ", closest)].Value));
                blocks.Insert(0, new Block("p", new[] { line.ToArray() }));
            }
            // the page link: only a page or record the tool resolved for this request, checked by the page's own rule; none when the
            // member cannot open it (never another page in its place)
            // (also the page a how_to result is about, and the page of a page-only request the model refused without a tool)
            var routes = ends.Where(e => e.Kind == TurnEnd.Navigate && e.Route != null).Select(e => e.Route!)
                .Concat(turn.Tools.Select(t => t.Outcome.Page).Where(p => p != null).Select(p => p!)).ToList();
            if (routes.Count == 0 && card == null && !Linked(blocks) && AssistantPages.PageOnlyRequest(text) is { } requested)
                routes.Add(new RouteRef("page", requested));
            foreach (var route in routes.Distinct())
            {
                if (await _services.GetRequiredService<RouteLinker>().LinkAsync(route) is not { } link)
                    continue;
                var shown = blocks.SelectMany(b => b.Items).SelectMany(i => i).Any(sg => sg.T == "link" && sg.Href == link.Href);
                if (!shown)
                    blocks.Add(new Block("p", new[] { new[] { new Segment("text", _l["Assistant.PageOnly"].Value + " "), new Segment("link", link.Label, link.Href) } }));
            }
            if (blocks.Count == 0 && card == null)
                blocks.Add(new Block("p", new[] { new[] { new Segment("text", _l["Assistant.NoAnswer"].Value) } }));
            return new AssistantReply(conversation.ConversationId, turn.Outcome, blocks, Action: card);
        }

        private static bool Linked(IEnumerable<Block> blocks) => blocks.SelectMany(b => b.Items).SelectMany(i => i).Any(sg => sg.T == "link");

        private async Task LogUsageAsync(AssistantUser user, Guid? conversationId, IAssistantModel model, TurnResult turn, DateTime now, CancellationToken ct)
        {
            var tools = string.Join(";", turn.Tools.Select(t => $"{t.Call.Name}:{t.Outcome.Outcome}:{t.Outcome.DurationMs}"));
            _db.Usage.Add(new AssistantUsageRow
            {
                At = now, UserId = user.UserId, OrgId = user.Membership.OrgId, ConversationId = conversationId, Provider = model.Provider,
                Model = turn.ModelName, InputTokens = turn.InputTokens, OutputTokens = turn.OutputTokens, DurationMs = turn.DurationMs,
                Rounds = turn.Rounds, Outcome = turn.Outcome, Tools = tools.Length > 2000 ? tools[..2000] : tools
            });
            await _db.SaveChangesAsync(ct);
            // no message text in application logs
            _log.LogInformation("Assistant turn {Outcome}: {Provider} {Model}, {Rounds} rounds, {In}/{Out} tokens, {Ms} ms, tools {Tools}",
                turn.Outcome, model.Provider, turn.ModelName, turn.Rounds, turn.InputTokens, turn.OutputTokens, turn.DurationMs, tools);
        }

        // ---------------------------------------------------------------- conversations of the user

        // only the user's own conversations, in the membership they were held in
        private Task<AssistantConversation?> OwnAsync(AssistantUser user, Guid id, CancellationToken ct) =>
            _db.Conversations.FirstOrDefaultAsync(c => c.ConversationId == id && c.UserId == user.UserId && c.MembershipId == user.Membership.MembershipId, ct);

        public async Task<List<ConversationSummary>> ListAsync(AssistantUser user, CancellationToken ct)
        {
            var list = await _db.Conversations.AsNoTracking()
                .Where(c => c.UserId == user.UserId && c.MembershipId == user.Membership.MembershipId)
                .OrderByDescending(c => c.LastMessageAt).Take(30).ToListAsync(ct);
            return list.Select(c => new ConversationSummary(c.ConversationId, c.LastMessageAt, null)).ToList();
        }

        public async Task<List<ShownMessage>?> MessagesAsync(AssistantUser user, Guid id, CancellationToken ct)
        {
            if (await OwnAsync(user, id, ct) == null)
                return null;
            var vault = new AliasVault(await _scopeBuilder.BuildAsync(user.Membership), await AliasesAsync(id, ct));
            var shown = new List<ShownMessage>();
            foreach (var m in await _db.Messages.AsNoTracking().Where(m => m.ConversationId == id && m.Kind == MessageKinds.Text).OrderBy(m => m.Seq).ToListAsync(ct))
            {
                var text = Deserialize(m)?.Text;
                if (!string.IsNullOrWhiteSpace(text))
                    shown.Add(new ShownMessage(m.Role, await _renderer.RenderAsync(text, vault), m.CreatedAt));
            }
            return shown;
        }

        public async Task<bool> DeleteAsync(AssistantUser user, Guid id, CancellationToken ct)
        {
            var c = await OwnAsync(user, id, ct);
            if (c == null)
                return false;
            _db.Conversations.Remove(c);   // messages, tool calls, actions and aliases follow (cascade)
            await _db.SaveChangesAsync(ct);
            return true;
        }

        // ---------------------------------------------------------------- history

        private async Task<List<AliasEntry>> AliasesAsync(Guid id, CancellationToken ct) =>
            (await _db.Aliases.AsNoTracking().Where(a => a.ConversationId == id).ToListAsync(ct))
            .Select(a => new AliasEntry(a.Alias, a.Kind[0], new EntityRef(a.EntityType, a.EntityKey), a.Field)).ToList();

        // the last HistoryMessages messages, starting at a user's text message (a tool result never opens the history)
        private async Task<List<ModelMessage>> HistoryAsync(Guid id, CancellationToken ct)
        {
            var rows = await _db.Messages.AsNoTracking().Where(m => m.ConversationId == id)
                .OrderByDescending(m => m.Seq).Take(Math.Max(1, _options.HistoryMessages - 1)).ToListAsync(ct);
            rows.Reverse();
            return Trim(rows.Select(Deserialize).Where(m => m != null).Select(m => m!).ToList());
        }

        public static List<ModelMessage> Trim(List<ModelMessage> messages)
        {
            var start = messages.FindIndex(m => m.Role == Roles.User && m.Blocks.OfType<TextBlock>().Any() && !m.Blocks.OfType<ToolResultBlock>().Any());
            return start < 0 ? new List<ModelMessage>() : messages.Skip(start).ToList();
        }

        public static string KindOf(ModelMessage m) =>
            m.Blocks.OfType<ToolResultBlock>().Any() ? MessageKinds.Results : m.Blocks.OfType<ToolUseBlock>().Any() ? MessageKinds.Tools : MessageKinds.Text;

        private sealed record Stored(List<ContentBlock> Blocks, string? ProviderBlocks);

        public static string Serialize(ModelMessage m) => JsonSerializer.Serialize(new Stored(m.Blocks.ToList(), m.ProviderBlocks), StoreJson);

        public static ModelMessage? Deserialize(AssistantMessage row)
        {
            try
            {
                var s = JsonSerializer.Deserialize<Stored>(row.Content, StoreJson);
                return s == null ? null : new ModelMessage(row.Role, s.Blocks, s.ProviderBlocks, row.Provider);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
