using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using TOP4HoneyChains.Web.Data;
using TOP4HoneyChains.Web.Models.Entities;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using TOP4HoneyChains.Web.Services.OrgModel;
using A = TOP4HoneyChains.Web.Models.Entities.PermissionAreas;

namespace TOP4HoneyChains.Web.Services.Assistant.Tools
{
    // Help from the user manuals and the organization's own counts (docs/design/assistant.md 10). No personal data: the manuals
    // are about fictional people only, and org_facts returns counts.

    // ---------------------------------------------------------------- platform_overview

    public class PlatformOverviewTool : ReadTool
    {
        public override string Name => "platform_overview";
        protected override string Description =>
            "What TOP4HoneyChains is: its purpose, the honey's journey through the chain's steps, and the roles, from the user manual's " +
            "introduction in the member's language. Use it for questions such as \"what is this system?\" or \"what is TOP4?\".";

        private static readonly ConcurrentDictionary<string, string> Cache = new();

        public override Task<object> RunAsync(JsonElement args, ToolContext ctx)
        {
            var language = ctx.Culture.TwoLetterISOLanguageName;
            var text = Cache.GetOrAdd(language, _ => Overview(Manual.For(language)));
            return Task.FromResult<object>(text.Length == 0 ? new { found = false } : new { found = true, overview = text });
        }

        // the introduction, the purpose, the journey's first table and the roles (name and main work) of the manual
        public static string Overview(Manual.Book? book)
        {
            if (book == null)
                return "";
            var sb = new StringBuilder(book.Intro).Append("\n\n");
            Manual.Section? S(string key) => book.Sections.FirstOrDefault(s => s.Key == key);
            if (S("ch-glance/1") is { } purpose)
                sb.Append("## ").Append(purpose.Title).Append('\n').Append(purpose.Text).Append("\n\n");
            if (S("ch-glance/2") is { } journey)
            {
                // up to the second table (what the platform records is in my_areas and the pages)
                var second = journey.Text.IndexOf("Table:", journey.Text.IndexOf("Table:", StringComparison.Ordinal) + 1, StringComparison.Ordinal);
                sb.Append("## ").Append(journey.Title).Append('\n').Append(second > 0 ? journey.Text[..second] : journey.Text).Append("\n\n");
            }
            if (S("ch-roles/5") is { } roles)
            {
                sb.Append("## ").Append(roles.Title).Append('\n');
                foreach (var row in roles.Text.Split('\n').Where(l => Regex.IsMatch(l, @"^\|\s*\d+\s*\|")))
                {
                    var cells = row.Trim('|').Split('|').Select(c => c.Trim().Replace("**", "")).ToArray();
                    if (cells.Length >= 6)
                        sb.Append("- ").Append(cells[1]).Append(": ").Append(cells[5]).Append('\n');
                }
            }
            return sb.ToString().Trim();
        }
    }

    // ---------------------------------------------------------------- how_to

    public class HowToTool : ReadTool
    {
        public override string Name => "how_to";
        protected override string Description =>
            "How to do a task on the platform, from the user manual in the member's language: the steps with the exact page, button and field " +
            "names, only for what the member's role does, with a link to the page. Use it for \"how do I …\" questions. Give the steps with the " +
            "names exactly as written. A section marked out_of_date is older than its page: say so and point to the page's (i) texts.";

        protected override System.Text.Json.Nodes.JsonObject Schema() =>
            Args.Schema(("task", Args.Str("The task in a few words, in the member's language (for example \"record a delivery\")."), true));

        public override Task<object> RunAsync(JsonElement args, ToolContext ctx)
        {
            var task = Args.Text(args, "task", 200) ?? throw new ToolArgumentException("Give the task.");
            var language = ctx.Culture.TwoLetterISOLanguageName;
            var book = Manual.For(language);
            if (book == null)
                return Task.FromResult<object>(new { found = false });
            var a = ctx.Active;
            var perm = ctx.Get<Permissions>();
            var mine = book.Sections.Where(s => Manual.ChapterRoles.TryGetValue(s.Chapter, out var roles) && roles.Contains(a.OrgRole)
                    && (s.Chapter != "ch-shop" || MemberMenu.Shipments(a, perm))
                    && (!Manual.SectionPages.TryGetValue(s.Key, out var page) || AssistantPages.Find(page)!.Shown(a, perm)))
                .ToList();
            var hits = Manual.Search(mine, task).Take(2).ToList();
            if (hits.Count == 0)
                return Task.FromResult<object>(new
                {
                    found = false,
                    note = "The manual has no steps for this task for the member's role. Say so; my_pages lists the member's pages, my_areas who does what."
                });
            var shown = ShownNames(ctx.Get<IStringLocalizer<SharedResource>>(), language);
            object result = new
            {
                found = true,
                language = book.Language,
                sections = hits.Select(h => Serve(h.Section, shown, a, perm)).ToList()
            };
            // the best section's page: the server links it when the reply does not
            var best = Manual.SectionPages.TryGetValue(hits[0].Section.Key, out var bestPage) && AssistantPages.Find(bestPage)!.Shown(a, perm) ? bestPage : null;
            return Task.FromResult(best == null ? result : new PageResult(result, new RouteRef("page", best)));
        }

        private static object Serve(Manual.Section s, HashSet<string> shown, ActiveMembership a, Permissions perm)
        {
            // names the manual uses that the interface no longer shows: the steps naming them are left out
            var missing = Manual.Names(s.Text).Where(n => !OnScreen(n, shown)).ToList();
            var steps = string.Join('\n', s.Text.Split('\n').Where(l => !missing.Any(n => l.Contains("**" + n + "**") || l.Contains(n + "**") || l.Contains("**" + n))));
            if (steps.Length > 2000)
                steps = steps[..2000] + " …";
            Manual.OutOfDate.TryGetValue(s.Key, out var why);
            var outOfDate = why != null || missing.Count > 0;
            return new
            {
                title = s.Title,
                steps,
                page = Manual.SectionPages.TryGetValue(s.Key, out var page) && AssistantPages.Find(page)!.Shown(a, perm) ? new RouteRef("page", page) : null,
                out_of_date = outOfDate
                    ? new { why = why ?? "some names in this section are no longer on the page", names_no_longer_on_the_page = missing }
                    : null
            };
        }

        private static bool OnScreen(string name, HashSet<string> shown)
        {
            var n = TurkishFold.Fold(name.Trim().TrimEnd('.', ':'));
            return n.Length < 3 || shown.Contains(n) || shown.Any(v => v.Contains(n));
        }

        private static readonly ConcurrentDictionary<string, HashSet<string>> Shown = new();

        // every text of the interface in this language (resources), folded
        private static HashSet<string> ShownNames(IStringLocalizer l, string language) =>
            Shown.GetOrAdd(language, _ => l.GetAllStrings(true).Select(s => TurkishFold.Fold(s.Value)).ToHashSet(StringComparer.Ordinal));
    }

    // ---------------------------------------------------------------- org_facts

    public class OrgFactsTool : ReadTool
    {
        public override string Name => "org_facts";
        protected override string Description =>
            "Counts for the member's own organization, without names: members by role, beekeepers (registered by it, or members of the " +
            "association), deliveries, lots and batches. Use it for \"how many …\" questions about the organization.";

        public override async Task<object> RunAsync(JsonElement args, ToolContext ctx)
        {
            var a = ctx.Active;
            var org = a.OrgId;
            var perm = ctx.Get<Permissions>();
            var names = AssistantNames.From(ctx.Services);
            var db = ctx.Get<TOP4HoneyChainsContext>();
            var today = ctx.Today;

            var members = await db.Memberships.AsNoTracking().Where(m => m.OrgId == org && m.Status == MembershipStatus.Active)
                .GroupBy(m => m.OrgRole).Select(g => new { Role = g.Key, Count = g.Count() }).ToListAsync();
            var membersTotal = await db.Memberships.AsNoTracking().Where(m => m.OrgId == org && m.Status == MembershipStatus.Active)
                .Select(m => m.UserId).Distinct().CountAsync();

            object? registered = null;
            if (MemberMenu.Registration(a, perm))
                registered = await db.BeekeeperRegistrations.AsNoTracking().Where(r => r.RegisteringOrgId == org).Select(r => r.BeekeeperId).Distinct().CountAsync();
            object? associationMembers = null;
            if (a.Has(Capabilities.Association))
                associationMembers = await db.BeekeeperAssociations.AsNoTracking()
                    .Where(x => x.AssociationOrgId == org && x.ValidFrom <= today && (x.ValidTo == null || x.ValidTo >= today))
                    .Select(x => x.BeekeeperId).Distinct().CountAsync();

            object? deliveries = null;
            if (MemberMenu.Intake(a, perm))
            {
                var since = today.AddDays(-30).ToDateTime(TimeOnly.MinValue);
                var q = db.LotIntakes.AsNoTracking().Where(i => i.ReceivingOrgId == org);
                deliveries = new
                {
                    total = await q.CountAsync(),
                    last_30_days = await q.CountAsync(i => i.ReceivedAt >= since),
                    lots_not_yet_in_a_batch = await q.CountAsync(i => !db.FinalHoneyProductionDetails.Any(d => d.RawHoneyProductionId == i.RawHoneyProductionId))
                };
            }
            var lots = await db.RawHoneyProductions.AsNoTracking().CountAsync(r => r.OwnerOrgId == org);
            var batches = db.FinalHoneyProductions.AsNoTracking().Where(f => f.OwnerOrgId == org);

            return new
            {
                members = membersTotal,
                members_by_role = members.OrderBy(m => Array.IndexOf(OrgRoles.All, m.Role)).Select(m => new { role = names.Role(m.Role), count = m.Count }),
                beekeepers_registered_by_the_organization = registered,
                beekeepers_in_the_association = associationMembers,
                deliveries,
                lots_owned = lots,
                batches = new { total = await batches.CountAsync(), finalized = await batches.CountAsync(f => f.FinalHoneyProductionIsFinalized) },
                note = "Counts only; a member may hold several roles, so members_by_role can add up to more than members."
            };
        }
    }
}
