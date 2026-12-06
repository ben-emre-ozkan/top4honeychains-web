using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Services.Assistant.Tools
{
    // The page directory and two tools whose job is a deterministic signal to the server (docs/design/assistant.md 9 and 10). They
    // change nothing. open_page and not_in_records end the turn: the server writes its own part of the reply, so the link of a
    // page-only step and the "not in the records" sentence do not depend on the model's wording.

    // ---------------------------------------------------------------- my_pages

    public class MyPagesTool : ReadTool
    {
        public override string Name => "my_pages";
        protected override string Description =>
            "The pages the member can open and the buttons on them that start a piece of work (for example the button that records a honey " +
            "delivery), with the names the interface shows. Use it to find where something is done.";

        public override Task<object> RunAsync(JsonElement args, ToolContext ctx)
        {
            var l = ctx.Get<Microsoft.Extensions.Localization.IStringLocalizer<SharedResource>>();
            var entries = AssistantPages.For(ctx.Active, ctx.Get<Permissions>()).ToList();
            string Name(string id) => l[AssistantPages.Find(id)!.NameKey].Value;
            return Task.FromResult<object>(new
            {
                pages = entries.Select(e => new
                {
                    page = e.Id, name = l[e.NameKey].Value, kind = e.OnPage == null ? "page" : "button",
                    on_page = e.OnPage == null ? null : Name(e.OnPage), what = e.What, link = new RouteRef("page", e.Id)
                }),
                note = "Put a page's link placeholder where it belongs, or call open_page with its page id."
            });
        }
    }

    // ---------------------------------------------------------------- open_page

    public class OpenPageTool : ReadTool
    {
        public override string Name => "open_page";
        protected override string Description => Text;

        private const string Text =
            "Send the member to the page where a step is done: steps that are done only on a page (approve, review, accept, reject, finalize, " +
            "recall, correct, delete, an SMS code, an account, a role) and pages the member asks for (\"start a delivery\", \"where do I register a " +
            "beekeeper\"). Give the page from the list below that matches the request, or the record (a link placeholder from a tool result, a lot " +
            "or a batch number). The platform adds the link to your reply; do not write the link. Only for a page, a button or a step of the " +
            "list below, never for a word you do not know (that is explain_term). If no page matches, do not call this; say so or ask which " +
            "page is meant. Pages: ";

        public override Task<ToolDefinition> DefinitionAsync(ToolContext ctx)
        {
            var entries = AssistantPages.For(ctx.Active, ctx.Get<Permissions>()).ToList();
            var description = Text + string.Join("; ", entries.Select(e => $"{e.Id} = {e.What}")) + ".";
            return Task.FromResult(new ToolDefinition(Name, description, Args.Schema(
                ("page", Args.Str("The page that matches the request.", entries.Select(e => e.Id).ToArray()), false),
                ("link", Args.Str("A link placeholder such as ⟦L1⟧ from a tool result, when the step is about that record."), false),
                ("lot_id", Args.Integer("The lot number, when the step is about a lot."), false),
                ("batch_id", Args.Integer("The batch number, when the step is about a batch."), false))));
        }

        public override Task<object> RunAsync(JsonElement args, ToolContext ctx)
        {
            RouteRef? route = null;
            // the page the model names, from the member's own directory
            if (Args.Text(args, "page", 40) is { } page)
                route = AssistantPages.Find(page) is { } e && e.Shown(ctx.Active, ctx.Get<Permissions>())
                    ? new RouteRef("page", e.Id)
                    : throw new ToolRefusal("This page is not one the member can open; do not give a link.");
            // a record the model names: a route reference of this conversation, or a lot or batch number (the link is checked when
            // it is rendered, by the record page's own rule)
            if (route == null && Args.Text(args, "link", 20) is { } alias && AliasVault.IsAlias(alias) && ctx.Vault.Resolve(alias.Trim()) is { Type: EntityTypes.Route } r)
                route = RouteRef.Parse(r.Key);
            route ??= Args.Int(args, "lot_id") is int lot ? new RouteRef("lot", lot.ToString(CultureInfo.InvariantCulture))
                : Args.Int(args, "batch_id") is int batch ? new RouteRef("batch", batch.ToString(CultureInfo.InvariantCulture)) : null;
            // nothing that matches the request: no link (never the last record looked up, never a default page)
            if (route == null)
                throw new ToolRefusal("No page or record was given. If no page of the member matches the request, say so or ask which one is meant.");
            return Task.FromResult<object>(new TurnEnd(TurnEnd.Navigate, route, new { shown = "The platform adds the page link to the reply." }));
        }
    }

    // ---------------------------------------------------------------- not_in_records

    public class NotInRecordsTool : ReadTool
    {
        public override string Name => "not_in_records";

        // topics the platform never holds: the signal is honoured at once
        public static readonly string[] Outside = { "health", "legal", "other_producer", "price" };

        protected override string Description =>
            "The last resort, when the question cannot be answered from the platform's records. Health or nutrition claims, legal questions and " +
            "fines, other producers' honey and market prices are never in the records: use it for them at once. For anything about the platform " +
            "(who may do what, how to do something, what the platform is, counts, words, records) first call the fitting tool (my_areas, how_to, " +
            "platform_overview, org_facts, explain_term, my_pages, the record tools); this is accepted only after such a tool found nothing. The " +
            "platform then states in the member's language that this is not in its records; give no advice on the topic itself.";

        protected override JsonObject Schema() => Args.Schema(
            ("topic", Args.Str("What the question is about.", Outside.Append("platform").ToArray()), true));

        public override Task<object> RunAsync(JsonElement args, ToolContext ctx)
        {
            var topic = Args.Text(args, "topic", 30) ?? "platform";
            var fitting = ctx.Earlier.Where(o => o.Name is not ("not_in_records" or "open_page")).ToList();
            // a question about the platform: only after a fitting tool of this turn found nothing (decided here, not by the model)
            if (!Outside.Contains(topic) && !fitting.Any(o => o.FoundNothing))
                throw new ToolRefusal(fitting.Count == 0
                    ? "Not accepted yet: first call the tool that fits the question (my_areas, how_to, platform_overview, org_facts, explain_term, my_pages or a record tool)."
                    : "Not accepted: a tool of this turn returned an answer; answer from it.");
            return Task.FromResult<object>(new TurnEnd(TurnEnd.Outside, null, new { shown = "The platform states that this is not in its records.", topic }));
        }
    }
}
