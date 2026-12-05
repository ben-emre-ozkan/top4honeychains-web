using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using TOP4HoneyChains.Web.Data;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    public static class ActionKinds
    {
        public const string Batch = "batch";
        public const string FeedbackReply = "feedback_reply";
    }

    // The canonical payloads of the two Phase 1 actions (brief section 4); the hash is taken over their JSON
    public sealed record BatchPayload(string Title, string Date, SortedDictionary<int, decimal> Lots);

    public sealed record FeedbackReplyPayload(int FeedbackId, string Answer);

    public sealed record ActionField(string Label, string Value);

    // The card the page shows. Built by the server from the stored action, never from the model's text.
    public sealed record ActionCard(string ActionId, string Kind, string Title, IReadOnlyList<ActionField> Fields, string State,
        RenderedLink? Open, RenderedLink? Result, string? Message);

    // Pending actions (brief rule 2): a propose tool stores one; the change happens only when the member presses Confirm on the card.
    // Single use: the state moves from Pending to Executing in one conditional update; the normal service saves the record (audited
    // as always) and one audit row with the flag "assistant" records the confirmation.
    public class AssistantActions
    {
        private static readonly JsonSerializerOptions Canonical = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private readonly AssistantDbContext _db;
        private readonly TOP4HoneyChainsContext _context;
        private readonly IServiceProvider _services;
        private readonly AssistantOptions _options;
        private readonly IStringLocalizer<SharedResource> _l;
        private readonly TimeProvider _clock;
        private readonly ILogger<AssistantActions> _log;

        public AssistantActions(AssistantDbContext db, TOP4HoneyChainsContext context, IServiceProvider services, IOptions<AssistantOptions> options,
            IStringLocalizer<SharedResource> l, TimeProvider clock, ILogger<AssistantActions> log)
        {
            _db = db;
            _context = context;
            _services = services;
            _options = options.Value;
            _l = l;
            _clock = clock;
            _log = log;
        }

        private DateTime Now => _clock.GetUtcNow().UtcDateTime;

        public static string Serialize(object payload) => JsonSerializer.Serialize(payload, payload.GetType(), Canonical);

        public static string Hash(string payload) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

        public static string NewId() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

        // ---------------------------------------------------------------- propose

        // Stores a new pending action; an open one of the same conversation is cancelled (one open action per conversation)
        public async Task<string> ProposeAsync(AssistantUser user, Guid conversationId, string kind, object payload)
        {
            var now = Now;
            await _db.PendingActions.Where(a => a.ConversationId == conversationId && a.State == PendingActionStates.Pending)
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.State, PendingActionStates.Cancelled).SetProperty(a => a.DecidedAt, now));
            var json = Serialize(payload);
            var action = new AssistantPendingAction
            {
                ActionId = NewId(), ConversationId = conversationId, UserId = user.UserId, MembershipId = user.Membership.MembershipId, OrgId = user.Membership.OrgId,
                Kind = kind, Payload = json, PayloadHash = Hash(json), State = PendingActionStates.Pending, CreatedAt = now,
                ExpiresAt = now.AddMinutes(Math.Max(1, _options.ActionMinutes))
            };
            _db.PendingActions.Add(action);
            await _db.SaveChangesAsync();
            return action.ActionId;
        }

        // ---------------------------------------------------------------- the user's decisions

        // only the user's own action, in the membership it was proposed in
        private Task<AssistantPendingAction?> OwnAsync(AssistantUser user, string actionId) =>
            _db.PendingActions.FirstOrDefaultAsync(a => a.ActionId == actionId && a.UserId == user.UserId && a.MembershipId == user.Membership.MembershipId);

        public async Task<ActionCard?> CardAsync(AssistantUser user, string actionId)
        {
            var action = await OwnAsync(user, actionId);
            if (action == null)
                return null;
            await ExpireIfDueAsync(action);
            return await BuildCardAsync(action);
        }

        public async Task<ActionCard?> CancelAsync(AssistantUser user, string actionId)
        {
            var action = await OwnAsync(user, actionId);
            if (action == null)
                return null;
            await ExpireIfDueAsync(action);
            if (action.State == PendingActionStates.Pending && await MoveAsync(action, PendingActionStates.Pending, PendingActionStates.Cancelled))
                action.State = PendingActionStates.Cancelled;
            return await BuildCardAsync(action);
        }

        public async Task<ActionCard?> ConfirmAsync(AssistantUser user, string actionId)
        {
            var action = await OwnAsync(user, actionId);
            if (action == null)
                return null;
            await ExpireIfDueAsync(action);
            if (action.State != PendingActionStates.Pending)
                return await BuildCardAsync(action);   // single use: a second click changes nothing

            // the payload as stored, and the platform's checks again, now, for the member as they are now
            var problems = Hash(action.Payload) != action.PayloadHash ? new List<string> { "The prepared record was changed; it cannot be saved." } : await ProblemsAsync(user, action);
            if (problems.Count > 0)
            {
                var problem = problems;
                if (await MoveAsync(action, PendingActionStates.Pending, PendingActionStates.Failed, Message(problem)))
                    (action.State, action.Result) = (PendingActionStates.Failed, Message(problem));
                return await BuildCardAsync(action);
            }
            if (!await MoveAsync(action, PendingActionStates.Pending, PendingActionStates.Executing))
            {
                await _db.Entry(action).ReloadAsync();
                return await BuildCardAsync(action);
            }

            string result;
            try
            {
                result = await ExecuteAsync(user, action);
                await _services.GetRequiredService<AuditWriter>().WriteAsync("Confirm", "AssistantAction", action.ActionId, null,
                    new { action.Kind, Record = JsonDocument.Parse(result).RootElement, action.PayloadHash }, flags: "assistant");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log.LogWarning("Assistant action {Kind} failed: {Type}", action.Kind, e.GetType().Name);
                await MoveAsync(action, PendingActionStates.Executing, PendingActionStates.Failed, Message("The record could not be saved; use the form instead."));
                await _db.Entry(action).ReloadAsync();
                return await BuildCardAsync(action);
            }
            await MoveAsync(action, PendingActionStates.Executing, PendingActionStates.Confirmed, result);
            await _db.Entry(action).ReloadAsync();
            return await BuildCardAsync(action);
        }

        // the platform's English messages, translated when the card is shown
        private static string Message(params string[] texts) => Message((IReadOnlyList<string>)texts);
        private static string Message(IReadOnlyList<string> texts) => JsonSerializer.Serialize(new { messages = texts }, Canonical);

        private async Task<bool> MoveAsync(AssistantPendingAction action, string from, string to, string? result = null)
        {
            var now = Now;
            var rows = result == null
                ? await _db.PendingActions.Where(a => a.ActionId == action.ActionId && a.State == from)
                    .ExecuteUpdateAsync(u => u.SetProperty(a => a.State, to).SetProperty(a => a.DecidedAt, now))
                : await _db.PendingActions.Where(a => a.ActionId == action.ActionId && a.State == from)
                    .ExecuteUpdateAsync(u => u.SetProperty(a => a.State, to).SetProperty(a => a.DecidedAt, now).SetProperty(a => a.Result, result));
            return rows == 1;
        }

        private async Task ExpireIfDueAsync(AssistantPendingAction action)
        {
            if (action.State == PendingActionStates.Pending && action.ExpiresAt <= Now && await MoveAsync(action, PendingActionStates.Pending, PendingActionStates.Expired))
                action.State = PendingActionStates.Expired;
        }

        // ---------------------------------------------------------------- per kind: the page's checks and the normal service

        private async Task<List<string>> ProblemsAsync(AssistantUser user, AssistantPendingAction action)
        {
            var one = await ProblemAsync(user, action);
            return one switch { null => new(), List<string> many => many, _ => new() { one.ToString()! } };
        }

        private async Task<object?> ProblemAsync(AssistantUser user, AssistantPendingAction action)
        {
            var perm = _services.GetRequiredService<Permissions>();
            switch (action.Kind)
            {
                case ActionKinds.Batch:
                {
                    if (PlantBatchService.Denied(user.Membership, perm) is { } denied)
                        return denied;
                    var p = JsonSerializer.Deserialize<BatchPayload>(action.Payload, Canonical)!;
                    var eligible = await _services.GetRequiredService<PlantBatchService>().EligibleLotsAsync(user.Membership.OrgId);
                    var problems = PlantBatchService.Check(p.Title, DateOnly.ParseExact(p.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), p.Lots, eligible,
                        DateOnly.FromDateTime(_clock.GetLocalNow().DateTime));
                    return problems.Count == 0 ? null : problems;
                }
                case ActionKinds.FeedbackReply:
                {
                    var rules = _services.GetRequiredService<ConsumerFeedbackAccess>();
                    if (await rules.ForCurrentAsync() is not { CanAnswer: true, Admin: false } access)
                        return "Your role cannot answer consumer feedback.";
                    var p = JsonSerializer.Deserialize<FeedbackReplyPayload>(action.Payload, Canonical)!;
                    var feedback = await rules.Scope(access).FirstOrDefaultAsync(f => f.FeedbackId == p.FeedbackId);
                    return feedback == null ? "This feedback is not in your organization's records." : ConsumerFeedbackAccess.AnswerProblem(feedback, p.Answer);
                }
                default:
                    return "Unknown action.";
            }
        }

        // returns the result as JSON ({"id": ...})
        private async Task<string> ExecuteAsync(AssistantUser user, AssistantPendingAction action)
        {
            switch (action.Kind)
            {
                case ActionKinds.Batch:
                {
                    var p = JsonSerializer.Deserialize<BatchPayload>(action.Payload, Canonical)!;
                    var created = await _services.GetRequiredService<PlantBatchService>()
                        .CreateAsync(user.Membership.OrgId, p.Title, DateOnly.ParseExact(p.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), p.Lots);
                    return JsonSerializer.Serialize(new { id = created.BatchId, ccps = created.CcpCount });
                }
                case ActionKinds.FeedbackReply:
                {
                    var rules = _services.GetRequiredService<ConsumerFeedbackAccess>();
                    var access = (await rules.ForCurrentAsync())!;
                    var p = JsonSerializer.Deserialize<FeedbackReplyPayload>(action.Payload, Canonical)!;
                    var feedback = await rules.Scope(access).FirstAsync(f => f.FeedbackId == p.FeedbackId);
                    await rules.SaveAnswerAsync(feedback, p.Answer);
                    return JsonSerializer.Serialize(new { id = p.FeedbackId });
                }
                default:
                    throw new InvalidOperationException("Unknown action.");
            }
        }

        // ---------------------------------------------------------------- the card

        private string State(AssistantPendingAction a) => a.State switch
        {
            PendingActionStates.Pending => "open",
            PendingActionStates.Executing => "open",
            PendingActionStates.Confirmed => "confirmed",
            PendingActionStates.Cancelled => "cancelled",
            PendingActionStates.Expired => "expired",
            _ => "failed"
        };

        private string Kg(decimal kg) => kg.ToString("#,0.##", CultureInfo.CurrentCulture) + " kg";

        public async Task<ActionCard> BuildCardAsync(AssistantPendingAction action)
        {
            try
            {
                return await CardOfAsync(action);
            }
            catch (Exception e) when (e is JsonException or FormatException or ArgumentNullException)
            {
                // a payload that no longer reads (changed in the database): the state only, never a guess at the values
                return new ActionCard(action.ActionId, action.Kind, action.Kind, Array.Empty<ActionField>(), State(action), null, null, null);
            }
        }

        private async Task<ActionCard> CardOfAsync(AssistantPendingAction action)
        {
            var culture = CultureInfo.CurrentCulture;
            var fields = new List<ActionField>();
            string title;
            RenderedLink? open;
            RenderedLink? result = null;
            int? resultId = null;
            string? message = null;
            if (action.Result != null)
            {
                using var doc = JsonDocument.Parse(action.Result);
                if (doc.RootElement.TryGetProperty("id", out var id))
                    resultId = id.GetInt32();
                if (doc.RootElement.TryGetProperty("messages", out var m))
                {
                    // the page's own translation of the platform's messages (parameterised ones too)
                    var msg = _services.GetRequiredService<MessageTranslator>();
                    message = string.Join(" ", m.EnumerateArray().Select(x => msg.T(x.GetString())));
                }
            }
            switch (action.Kind)
            {
                case ActionKinds.Batch:
                {
                    var p = JsonSerializer.Deserialize<BatchPayload>(action.Payload, Canonical)!;
                    title = _l["Batch.New"].Value;
                    fields.Add(new(_l["Assistant.Card.Title"].Value, p.Title));
                    fields.Add(new(_l["Assistant.Card.Date"].Value, DateOnly.ParseExact(p.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("d", culture)));
                    var ids = p.Lots.Keys.ToList();
                    var types = await _context.RawHoneyProductions.AsNoTracking().Where(r => ids.Contains(r.RawHoneyProductionId))
                        .Select(r => new { r.RawHoneyProductionId, r.RawHoneyProductionHoneyType, Type = r.RawHoneyProductionHoneyTypeNavigation!.HoneyTypeTitle })
                        .ToDictionaryAsync(r => r.RawHoneyProductionId);
                    var refText = _services.GetRequiredService<RefText>();
                    foreach (var (lot, kg) in p.Lots)
                        fields.Add(new($"{_l["Kind.lot"].Value} #{lot}", Kg(kg)
                            + (types.TryGetValue(lot, out var t) && t.Type != null ? " · " + refText.T("HoneyType", t.RawHoneyProductionHoneyType, "Title", t.Type) : "")));
                    fields.Add(new(_l["Assistant.Card.Total"].Value, Kg(p.Lots.Values.Sum())));
                    open = new RenderedLink("/OrgWorkspace/NewBatch", _l["Assistant.Card.OpenForm"].Value);
                    if (resultId != null)
                        result = new RenderedLink($"/OrgWorkspace/Batch/{resultId}", $"{_l["Kind.batch"].Value} {p.Title}");
                    break;
                }
                case ActionKinds.FeedbackReply:
                {
                    var p = JsonSerializer.Deserialize<FeedbackReplyPayload>(action.Payload, Canonical)!;
                    var f = await _context.ConsumerFeedback.AsNoTracking().Where(x => x.FeedbackId == p.FeedbackId && x.OrgId == action.OrgId)
                        .Select(x => new { x.Pseudonym, Batch = x.Batch!.FinalHoneyProductionTitle }).FirstOrDefaultAsync();
                    title = _l["Assistant.Card.FeedbackReply"].Value;
                    if (f != null)
                    {
                        fields.Add(new(_l["Assistant.Card.Consumer"].Value, f.Pseudonym));
                        fields.Add(new(_l["Kind.batch"].Value, f.Batch ?? ""));
                    }
                    fields.Add(new(_l["Assistant.Card.Answer"].Value, p.Answer));
                    open = new RenderedLink($"/ConsumerFeedback/Details/{p.FeedbackId}", _l["Assistant.Card.OpenForm"].Value);
                    if (resultId != null)
                        result = new RenderedLink($"/ConsumerFeedback/Details/{resultId}", _l["Feedback.Title"].Value);
                    break;
                }
                default:
                    title = action.Kind;
                    open = null;
                    break;
            }
            return new ActionCard(action.ActionId, action.Kind, title, fields, State(action), open, result, message);
        }
    }
}
