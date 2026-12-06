using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TOP4HoneyChains.Web.Models.Entities;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Services.Assistant.Tools
{
    // The propose tools of Phase 1 (brief section 4): they run the page's checks and, when these pass, return an ActionProposal; the
    // service stores it as a pending action after the turn and the page shows its card. Nothing changes until the member confirms.
    // A failed check goes back to the model in the platform's own words, and no action is stored.
    public abstract class ProposeTool : IAssistantTool
    {
        public abstract string Name { get; }
        public ToolKind Kind => ToolKind.Propose;
        protected abstract string Description { get; }
        protected abstract JsonObject Schema();
        public abstract Task<bool> IsOfferedAsync(ToolContext ctx);
        public Task<ToolDefinition> DefinitionAsync(ToolContext ctx) => Task.FromResult(new ToolDefinition(Name, Description, Schema()));
        public abstract Task<object> RunAsync(JsonElement args, ToolContext ctx);

        protected static object Prepared(string what) => new
        {
            prepared = what,
            saved = false,
            next = "The member sees a card with these values and Confirm, Cancel and Open in form. Nothing is saved until they press Confirm. Tell them so in one short sentence; do not repeat the values."
        };
    }

    // ---------------------------------------------------------------- propose_batch

    public class ProposeBatchTool : ProposeTool
    {
        public override string Name => "propose_batch";
        protected override string Description =>
            "Prepares a new batch (New batch) from the organization's eligible lots, for the member to confirm. Without 'lots' it returns the eligible lots with the kg left. " +
            "Amounts in kg; the date is yyyy-MM-dd (default today).";

        protected override JsonObject Schema() => Args.Schema(
            ("title", Args.Str("The batch title."), true),
            ("date", Args.Str("Production date, yyyy-MM-dd; default today."), false),
            ("lots", new JsonObject
            {
                ["type"] = "array", ["description"] = "The lots and the kg taken from each.",
                ["items"] = Args.Schema(("lot", Args.Integer("Lot number (#)."), true), ("kg", new JsonObject { ["type"] = "number", ["description"] = "Kilograms." }, true))
            }, false));

        public override Task<bool> IsOfferedAsync(ToolContext ctx) => Task.FromResult(PlantBatchService.Denied(ctx.Active, ctx.Get<Permissions>()) == null);

        private static object Eligible(IEnumerable<PlantBatchService.Lot> lots, RefText refText) => lots.Take(AssistantToolRegistry.MaxRows)
            .Select(l => new { lot = l.LotId, honey_type = refText.HoneyType(l.HoneyTypeId, l.HoneyType), kg_left = l.Left, harvested_on = l.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }).ToList();

        public override async Task<object> RunAsync(JsonElement args, ToolContext ctx)
        {
            if (PlantBatchService.Denied(ctx.Active, ctx.Get<Permissions>()) is { } denied)
                throw new ToolRefusal(denied);
            var batches = ctx.Get<PlantBatchService>();
            var eligible = await batches.EligibleLotsAsync(ctx.Active.OrgId);
            var amounts = new SortedDictionary<int, decimal>();
            if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("lots", out var lots) && lots.ValueKind == JsonValueKind.Array)
                foreach (var item in lots.EnumerateArray())
                {
                    var lot = Args.Int(item, "lot") ?? throw new ToolArgumentException("Each lot needs 'lot'.");
                    var kg = Args.Decimal(item, "kg") ?? throw new ToolArgumentException("Each lot needs 'kg'.");
                    amounts[lot] = amounts.GetValueOrDefault(lot) + kg;
                }
            if (amounts.Count == 0)
                return new { eligible_lots = Eligible(eligible, ctx.Get<RefText>()), note = eligible.Count == 0 ? "No lot is ready for a batch." : "Ask the member which lots and how many kg." };

            var title = Args.Text(args, "title", PlantBatchService.TitleMax + 1);
            var date = Args.Date(args, "date") ?? ctx.Today;
            if (title != null && AliasVault.AliasesIn(title).Any())
                throw new ToolArgumentException("The title must not contain aliases.");
            var problems = PlantBatchService.Check(title, date, amounts, eligible, ctx.Today);
            if (problems.Count > 0)
                throw new ToolRefusal(string.Join(" ", problems));
            return new ActionProposal(ActionKinds.Batch,
                new BatchPayload(title!.Trim(), date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), amounts),
                Prepared($"New batch '{title.Trim()}' of {amounts.Values.Sum().ToString(CultureInfo.InvariantCulture)} kg from {amounts.Count} lot(s)"));
        }
    }

    // ---------------------------------------------------------------- propose_feedback_reply

    public class ProposeFeedbackReplyTool : ProposeTool
    {
        public override string Name => "propose_feedback_reply";
        protected override string Description =>
            "Prepares the organization's answer to one consumer feedback (from feedback_list), for the member to confirm. The answer is sent to the consumer as written; " +
            "at most 1000 characters, no aliases in it.";

        protected override JsonObject Schema() => Args.Schema(
            ("feedback", Args.Str("The feedback's id or its link alias from feedback_list."), true),
            ("answer", Args.Str("The answer to the consumer, in the language of the feedback."), true));

        public override async Task<bool> IsOfferedAsync(ToolContext ctx) => await ctx.Get<ConsumerFeedbackAccess>().ForCurrentAsync() is { CanAnswer: true, Admin: false };

        private static int? FeedbackId(JsonElement args, ToolContext ctx)
        {
            var raw = Args.Text(args, "feedback", 40) ?? throw new ToolArgumentException("'feedback' is required.");
            if (AliasVault.IsAlias(raw))
                return ctx.Vault.Resolve(raw.Trim()) is { Type: EntityTypes.Route } route && RouteRef.Parse(route.Key) is { Kind: "feedback" } r
                    && int.TryParse(r.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var fromLink) ? fromLink : null;
            return int.TryParse(raw.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
        }

        public override async Task<object> RunAsync(JsonElement args, ToolContext ctx)
        {
            var rules = ctx.Get<ConsumerFeedbackAccess>();
            if (await rules.ForCurrentAsync() is not { CanAnswer: true, Admin: false } access)
                throw new ToolRefusal("Your role cannot answer consumer feedback.");
            var id = FeedbackId(args, ctx) ?? throw new ToolArgumentException("'feedback' must be the id or the link alias of a feedback from feedback_list.");
            var answer = Args.Text(args, "answer", ConsumerService.MessageLimit + 1);
            if (answer != null && AliasVault.AliasesIn(answer).Any())
                throw new ToolArgumentException("The answer goes to the consumer as written: leave out aliases and names.");
            var feedback = await rules.Scope(access).AsNoTracking().FirstOrDefaultAsync(f => f.FeedbackId == id)
                ?? throw new ToolRefusal("This feedback is not in your organization's records.");
            if (ConsumerFeedbackAccess.AnswerProblem(feedback, answer) is { } problem)
                throw new ToolRefusal(problem);
            return new ActionProposal(ActionKinds.FeedbackReply, new FeedbackReplyPayload(id, answer!.Trim()), Prepared($"Answer to feedback #{id}"));
        }
    }
}
