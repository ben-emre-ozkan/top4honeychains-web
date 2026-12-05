using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using TOP4HoneyChains.Web.Data;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using TOP4HoneyChains.Web.Services.Assistant.Tools;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    public sealed record RenderedLink(string Href, string Label);

    // Route references from tool results become links only here, after the same check as the page they open (brief rule 6). The
    // label is the platform's own localized page name, never the model's wording. A reference the user may not open renders as
    // plain text without a link.
    public class RouteLinker
    {
        private readonly TOP4HoneyChainsContext _context;
        private readonly ICurrentOrg _current;
        private readonly Permissions _perm;
        private readonly OrgScope _scope;
        private readonly CcpResponsibilityService _resp;
        private readonly IntakeAccess _intake;
        private readonly ConsumerFeedbackAccess _feedback;
        private readonly MyWorkService _work;
        private readonly IStringLocalizer<SharedResource> _l;
        private HashSet<string>? _workUrls;

        public RouteLinker(TOP4HoneyChainsContext context, ICurrentOrg current, Permissions perm, OrgScope scope, CcpResponsibilityService resp,
            IntakeAccess intake, ConsumerFeedbackAccess feedback, MyWorkService work, IStringLocalizer<SharedResource> l)
        {
            _context = context;
            _current = current;
            _perm = perm;
            _scope = scope;
            _resp = resp;
            _intake = intake;
            _feedback = feedback;
            _work = work;
            _l = l;
        }

        public async Task<RenderedLink?> LinkAsync(RouteRef route)
        {
            if (await _current.GetAsync() is not { } a)
                return null;
            int.TryParse(route.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id);
            switch (route.Kind)
            {
                case "page":
                    return Page(route.Id, a);
                case "work":
                {
                    // "{kind}|{url}": only a URL that My work lists for this user right now
                    var bar = route.Id.IndexOf('|');
                    if (bar <= 0)
                        return null;
                    var url = route.Id[(bar + 1)..];
                    _workUrls ??= (await _work.ItemsAsync()).Select(i => i.Url).ToHashSet(StringComparer.Ordinal);
                    return _workUrls.Contains(url) ? new RenderedLink(url, _l["Work.Kind." + route.Id[..bar]].Value) : null;
                }
                case "lot":
                {
                    if (!await (await _scope.VisibleLotsAsync()).AnyAsync(r => r.RawHoneyProductionId == id))
                        return null;
                    var ccps = await _context.RawHoneyCCPAssignments.Where(x => x.RawHoneyProductionId == id).Select(x => x.RawHoneyCCPAssignmentCCP).ToListAsync();
                    if ((await _resp.ReadableCcpIdsAsync("raw", id, ccps)).Count == 0)
                        return null;
                    return new RenderedLink(ControlSheets.Url("raw", id), $"{_l["Kind.lot"].Value} #{id}");
                }
                case "batch":
                {
                    if (await _resp.BatchOwnerAsync(id) != a.OrgId)
                        return null;
                    var title = await _context.FinalHoneyProductions.Where(f => f.FinalHoneyProductionId == id).Select(f => f.FinalHoneyProductionTitle).FirstOrDefaultAsync();
                    return new RenderedLink($"/OrgWorkspace/Batch/{id}", $"{_l["Kind.batch"].Value} {title ?? "#" + id}");
                }
                case "intake":
                {
                    var i = await _context.LotIntakes.Where(x => x.IntakeId == id).Select(x => new { x.ReceivingOrgId, x.RawHoneyProductionId }).FirstOrDefaultAsync();
                    if (i == null || !await _intake.MaySeeAsync(i.ReceivingOrgId, i.RawHoneyProductionId))
                        return null;
                    return new RenderedLink($"/Intake/Details/{id}", $"{_l["Cust.Intake"].Value} #{i.RawHoneyProductionId}");
                }
                case "lab":
                {
                    var s = await _context.Samples.Where(x => x.SampleId == id).Select(x => new { x.LabOrgId, x.TakingOrgId, x.SampleCode }).FirstOrDefaultAsync();
                    if (s == null || !LabService.MayReadSample(s.LabOrgId, s.TakingOrgId, _current.IsPlatformAdmin, a, _perm))
                        return null;
                    return new RenderedLink($"/LabReports/Edit/{id}", $"{_l["Lab.Report"].Value} {s.SampleCode}");
                }
                case "story":
                {
                    // public once the batch is finalized
                    if (!Guid.TryParse(route.Id, out var qr) || !await _context.FinalHoneyProductions.AnyAsync(f => f.FinalHoneyProductionQR == qr && f.FinalHoneyProductionIsFinalized))
                        return null;
                    return new RenderedLink($"/honeystory/{qr:D}", _l["Honey Story"].Value);
                }
                case "feedback":
                {
                    if (await _feedback.ForCurrentAsync() is not { } access || !await _feedback.Scope(access).AnyAsync(f => f.FeedbackId == id))
                        return null;
                    return new RenderedLink($"/ConsumerFeedback/Details/{id}", _l["Feedback.Title"].Value);
                }
                default:
                    return null;
            }
        }

        private RenderedLink? Page(string name, ActiveMembership a) => name switch
        {
            "MyWork" => new("/MyWork/Index", _l["Work.Title"].Value),
            "Workspace" => new("/OrgWorkspace/Index", _l["Org.MyOrganization"].Value),
            "Intake" when MemberMenu.Intake(a, _perm) => new("/Intake/Index", _l["Cust.Intakes"].Value),
            "IntakeCreate" when MemberMenu.Intake(a, _perm) && a.IsVerified && _perm.Allows(Models.Entities.PermissionAreas.Intake, Models.Entities.PermissionAreas.Enter, a.OrgRole)
                => new("/Intake/Create", _l["Cust.Intake"].Value),
            "Samples" when MemberMenu.Samples(a, _perm) => new("/Samples/Index", _l["Lab.Samples"].Value),
            "Shipments" when MemberMenu.Shipments(a, _perm) => new("/Shipments/Index", _l["Cust.Shipments"].Value),
            "Registration" when MemberMenu.Registration(a, _perm) => new("/Registration/Index", _l["Reg78.Title"].Value),
            "Compliance" when MemberMenu.Compliance(a) => new("/Compliance", _l["Co.Title"].Value),
            "ConsumerFeedback" when MemberMenu.ConsumerFeedback(a, _perm) => new("/ConsumerFeedback", _l["Feedback.Title"].Value),
            "Storefronts" when MemberMenu.Storefronts(a, _perm) => new("/Storefronts/Index", _l["P5.Storefronts"].Value),
            "NewBatch" when PlantBatchService.Denied(a, _perm) == null => new("/OrgWorkspace/NewBatch", _l["Batch.New"].Value),
            _ => null
        };
    }

    // ---------------------------------------------------------------- reply segments

    // One inline piece of a reply. The page builds DOM nodes from these (textContent only): no HTML from the model ever reaches it.
    public sealed record Segment(string T, string? V = null, string? Href = null, char? Kind = null);

    // A paragraph ("p") or a list ("ul", "ol") of items, each a list of segments
    public sealed record Block(string T, IReadOnlyList<IReadOnlyList<Segment>> Items);

    // The model's reply as blocks: paragraphs, lists and **bold** only (brief rule 6); aliases become the real values (when the user
    // may read them on a page) or a neutral chip; link aliases become checked links; anything else, including HTML or URLs the
    // model wrote, stays plain text.
    public class ReplyRenderer
    {
        private static readonly Regex Inline = new(@"\*\*(?<b>.+?)\*\*|⟦(?<k>[PTENL])\d{1,5}⟧", RegexOptions.CultureInvariant);
        private static readonly Regex ListItem = new(@"^\s*(?:(?<ul>[-*•])|(?<ol>\d{1,3}[.)]))\s+(?<text>.*)$", RegexOptions.CultureInvariant);

        private readonly RouteLinker _linker;

        public ReplyRenderer(RouteLinker linker) => _linker = linker;

        public async Task<List<Block>> RenderAsync(string text, AliasVault vault)
        {
            var blocks = new List<Block>();
            List<IReadOnlyList<Segment>>? list = null;
            string? listType = null;
            var paragraph = new StringBuilder();

            async Task FlushParagraph()
            {
                if (paragraph.Length == 0)
                    return;
                blocks.Add(new Block("p", new[] { await InlineAsync(paragraph.ToString().Trim(), vault) }));
                paragraph.Clear();
            }

            void FlushList()
            {
                if (list != null)
                    blocks.Add(new Block(listType!, list));
                list = null;
                listType = null;
            }

            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.TrimEnd();
                var m = ListItem.Match(line);
                if (m.Success)
                {
                    await FlushParagraph();
                    var type = m.Groups["ul"].Success ? "ul" : "ol";
                    if (listType != type)
                        FlushList();
                    listType = type;
                    list ??= new List<IReadOnlyList<Segment>>();
                    list.Add(await InlineAsync(m.Groups["text"].Value.Trim(), vault));
                }
                else if (line.Trim().Length == 0)
                {
                    await FlushParagraph();
                    FlushList();
                }
                else
                {
                    FlushList();
                    // headings written with # are shown as bold paragraphs
                    var h = line.TrimStart();
                    if (h.StartsWith('#'))
                    {
                        await FlushParagraph();
                        h = h.TrimStart('#').Trim();
                        paragraph.Append("**").Append(h).Append("**");
                        await FlushParagraph();
                        continue;
                    }
                    if (paragraph.Length > 0)
                        paragraph.Append('\n');
                    paragraph.Append(line);
                }
            }
            await FlushParagraph();
            FlushList();
            return blocks;
        }

        private async Task<IReadOnlyList<Segment>> InlineAsync(string text, AliasVault vault)
        {
            var segments = new List<Segment>();
            var last = 0;
            foreach (Match m in Inline.Matches(text))
            {
                if (m.Index > last)
                    segments.Add(new Segment("text", text[last..m.Index]));
                if (m.Groups["b"].Success)
                    segments.AddRange((await InlineAsync(m.Groups["b"].Value, vault)).Select(s => s.T == "text" ? s with { T = "bold" } : s));
                else
                    segments.Add(await AliasAsync(m.Value, m.Groups["k"].Value[0], vault));
                last = m.Index + m.Length;
            }
            if (last < text.Length)
                segments.Add(new Segment("text", text[last..]));
            return segments;
        }

        private async Task<Segment> AliasAsync(string alias, char kind, AliasVault vault)
        {
            if (kind == AliasKinds.Link)
            {
                var entry = vault.Entry(alias);
                var route = entry?.Entity.Type == EntityTypes.Route ? RouteRef.Parse(entry.Entity.Key) : null;
                var link = route == null ? null : await _linker.LinkAsync(route);
                return link == null ? new Segment("text", "") : new Segment("link", link.Label, link.Href);
            }
            // a person, phone, e-mail or number: the value if the user may see it, otherwise a neutral chip (V = null)
            return new Segment("person", vault.Reveal(alias), null, kind);
        }
    }
}
