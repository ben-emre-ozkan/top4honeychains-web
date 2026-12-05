using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;

namespace TOP4HoneyChains.Web.Services.Assistant.Tools
{
    // Two tools whose only job is a deterministic signal to the server (docs/design/assistant.md 9). They change nothing and end the
    // turn: the server writes its own part of the reply, so the link of a page-only step and the "not in the records" sentence do
    // not depend on the model's wording.

    // ---------------------------------------------------------------- open_page

    public class OpenPageTool : ReadTool
    {
        public override string Name => "open_page";
        protected override string Description =>
            "Use this when the member asks for a step that is done only on a page (approve, review, accept, reject, finalize, recall, correct, " +
            "delete, an SMS code, an account, a role or a permission). The platform adds the link to the right page to your reply. Give the record " +
            "if you know it (a link placeholder from a tool result, a lot or a batch number); otherwise the link of the last record looked up in " +
            "this conversation, or the page of the step, is used. Write one short sentence that this is done on the page; do not write the link.";

        public static readonly string[] Steps = { "approve", "finalize", "sms_code", "registration", "account_or_role", "correct_or_delete", "other" };

        protected override JsonObject Schema() => Args.Schema(
            ("step", Args.Str("The kind of step.", Steps), true),
            ("link", Args.Str("A link placeholder such as ⟦L1⟧ from a tool result, if there is one."), false),
            ("lot_id", Args.Integer("The lot number, if the step is about a lot."), false),
            ("batch_id", Args.Integer("The batch number, if the step is about a batch."), false));

        private static readonly string[] RecordKinds = { "lot", "batch", "work", "lab", "intake", "feedback" };

        public override Task<object> RunAsync(JsonElement args, ToolContext ctx)
        {
            var step = Args.Text(args, "step", 30) ?? "other";
            RouteRef? route = null;
            // 1. the link the model names (a route reference of this conversation)
            if (Args.Text(args, "link", 20) is { } alias && AliasVault.IsAlias(alias) && ctx.Vault.Resolve(alias.Trim()) is { Type: EntityTypes.Route } e)
                route = RouteRef.Parse(e.Key);
            // 2. the record it names; the link is checked when it is rendered (the page's own rule)
            route ??= Args.Int(args, "lot_id") is int lot ? new RouteRef("lot", lot.ToString(CultureInfo.InvariantCulture))
                : Args.Int(args, "batch_id") is int batch ? new RouteRef("batch", batch.ToString(CultureInfo.InvariantCulture)) : null;
            // 3. the last record a tool returned in this conversation
            RouteRef? Last(IEnumerable<AliasEntry> entries) => entries.Where(a => a.Entity.Type == EntityTypes.Route).Select(a => RouteRef.Parse(a.Entity.Key))
                .LastOrDefault(r => r != null && RecordKinds.Contains(r.Kind));
            route ??= Last(ctx.Vault.Added) ?? Last(ctx.Vault.All.OrderBy(a => int.TryParse(a.Alias.Trim('⟦', '⟧', 'L'), out var n) ? n : 0));
            // 4. the page of the step
            route ??= step is "sms_code" or "registration" ? new RouteRef("page", "Registration") : new RouteRef("page", "MyWork");
            return Task.FromResult<object>(new TurnEnd(TurnEnd.Navigate, route,
                new { shown = "The platform adds the page link to the reply.", step }));
        }
    }

    // ---------------------------------------------------------------- not_in_records

    public class NotInRecordsTool : ReadTool
    {
        public override string Name => "not_in_records";
        protected override string Description =>
            "Use this when the question is outside the platform's records: health or nutrition claims, legal questions, other producers' honey, " +
            "prices, anything no tool covers. The platform states in the member's language that this is not in its records. You may add one short " +
            "sentence on what the platform can help with; give no advice on the topic itself.";

        protected override JsonObject Schema() => Args.Schema(
            ("topic", Args.Str("What the question is about.", "health", "legal", "other_producer", "other"), true));

        public override Task<object> RunAsync(JsonElement args, ToolContext ctx) =>
            Task.FromResult<object>(new TurnEnd(TurnEnd.Outside, null, new { shown = "The platform states that this is not in its records.", topic = Args.Text(args, "topic", 30) }));
    }
}
