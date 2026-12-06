using System.Text.RegularExpressions;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using TOP4HoneyChains.Web.Services.OrgModel;
using A = TOP4HoneyChains.Web.Models.Entities.PermissionAreas;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    // The member's pages and their start points (docs/design/assistant.md 10): the menu entries of MemberMenu with the menu's own
    // rule, plus the buttons that start a piece of work on them ("Record a delivery" on Deliveries). The single source for
    // my_pages, open_page and the "page" links RouteLinker renders, so a page link always matches an entry the member can open.
    public static class AssistantPages
    {
        // Id, the resource key of the name the interface shows (menu entry or button), the page a start point is on, what it is
        // for (English, for the model to match a request), the link, and who sees it (the menu's or the button's own rule)
        public sealed record Entry(string Id, string NameKey, string? OnPage, string What, string Href, Func<ActiveMembership, Permissions, bool> Shown);

        public static readonly IReadOnlyList<Entry> All = new List<Entry>
        {
            new("MyWork", "Work.Title", null, "the member's to-do list: what waits to be entered, approved, received or answered", "/MyWork/Index", (a, p) => true),
            new("Workspace", "Org.MyOrganization", null, "the organization's lots and batches with their control sheets (CCP), finalizing requests, the organization page and documents",
                "/OrgWorkspace/Index", (a, p) => true),
            new("NewBatch", "Batch.New", "Workspace", "start a new batch from the organization's lots", "/OrgWorkspace/NewBatch", (a, p) => PlantBatchService.Denied(a, p) == null),
            new("Intake", "Cust.Intakes", null, "the list of honey deliveries (intake), their labels and the recall report of a lot", "/Intake/Index", MemberMenu.Intake),
            new("IntakeCreate", "Cust.NewIntake", "Intake",
                "start a honey delivery, that is sample acceptance: record what a beekeeper delivers, the containers, seals and sample jars, and send the beekeeper's SMS code",
                "/Intake/Create", (a, p) => MemberMenu.Intake(a, p) && a.IsVerified && p.Allows(A.Intake, A.Enter, a.OrgRole)),
            new("Samples", "Lab.Samples", null, "sample jars: receive them at the laboratory, the composite sample, lab results and reports", "/Samples/Index", MemberMenu.Samples),
            new("Shipments", "Cust.Shipments", null, "ship a finalized batch, confirm a received shipment, the stock held and the storage conditions (CCP 10)",
                "/Shipments/Index", MemberMenu.Shipments),
            new("Registration", "Reg78.Title", null, "the beekeepers registered by this organization: their registrations, apiaries, signed photos and sign-in details",
                "/Registration/Index", MemberMenu.Registration),
            new("RegistrationStart", "Reg78.Find", "Registration", "find a beekeeper by number or start registering a new beekeeper",
                "/Registration/Index", (a, p) => MemberMenu.Registration(a, p) && p.Allows(A.Registration, A.Enter, a.OrgRole)),
            new("Compliance", "Co.Title", null, "signed photos to review, sampling quality, approvals, data-subject requests, agreements, data controller, audit entries",
                "/Compliance", (a, p) => MemberMenu.Compliance(a)),
            new("ConsumerFeedback", "Feedback.Title", null, "consumer feedback about the organization's batches and the answers", "/ConsumerFeedback", MemberMenu.ConsumerFeedback),
            new("Storefronts", "P5.Storefronts", null, "the public beekeeper pages of the association and the beekeepers' consents", "/Storefronts/Index", MemberMenu.Storefronts),
            new("Profile", "Menu.Profile", null, "the member's own account: name, mobile phone and its verification, password, profile photo", "/Account/Profile", (a, p) => true)
        };

        public static Entry? Find(string id) => All.FirstOrDefault(e => e.Id == id);

        // Link markup the model writes itself: links come only from link placeholders and the server, so "[text](⟦L1⟧)" keeps the
        // placeholder, "[text](anything)" keeps the text, and a page id in brackets ("[Samples]", "⟦Samples⟧") or a bare page id that
        // is no ordinary word ("IntakeCreate") becomes the page's name.
        private static readonly Regex LinkToPlaceholder = new(@"\[([^\]\n]*)\]\(\s*(⟦[PTENL]\d+⟧)\s*\)", RegexOptions.Compiled);
        private static readonly Regex MarkdownLink = new(@"\[([^\]\n]*)\]\([^)\n]*\)", RegexOptions.Compiled);
        private static readonly Regex BracketedId = new(@"(?:\[|⟦)(" + string.Join("|", All.Select(e => e.Id)) + @")(?:\]|⟧)", RegexOptions.Compiled);
        private static readonly Regex Bracketed = new(@"\[([^\[\]\n]{1,60})\](?!\()", RegexOptions.Compiled);
        private static readonly Regex BareId = new(@"\b(" + string.Join("|", All.Select(e => e.Id).Where(id => id.Count(char.IsUpper) > 1)) + @")\b", RegexOptions.Compiled);

        public static string NamesForIds(string text, Func<string, string> name)
        {
            text = LinkToPlaceholder.Replace(text, "$2");
            text = MarkdownLink.Replace(text, m => Find(m.Groups[1].Value) is { } page ? name(page.NameKey) : m.Groups[1].Value);
            text = BracketedId.Replace(text, m => name(Find(m.Groups[1].Value)!.NameKey));
            text = Bracketed.Replace(text, "$1");    // "[Numuneler]": the renderer has no use for square brackets
            return BareId.Replace(text, m => name(Find(m.Groups[1].Value)!.NameKey));
        }

        // Requests for a step that is done only on a page, recognised in the member's own message (Turkish-folded), so the reply links
        // the page even when the model refuses without calling open_page: an SMS confirmation code (registration page), approving or
        // finalizing on the member's behalf (My work, where approvals wait). The link is still checked by the page's own rule.
        private static readonly (Regex Request, string Page)[] PageOnlyRequests =
        {
            (new Regex(@"(?=.*\bsms\b)(?=.*\b(kod\w*|codes?)\b)", RegexOptions.Compiled | RegexOptions.Singleline), "Registration"),
            (new Regex(@"\b(onayla|onaylayin|onaylar misin|kesinlestir|kesinlestirin|kesinlestirir misin)\b|^\s*(please\s+)?(approve|finali[sz]e)\b|\b(approve|finali[sz]e)\b.*\bfor me\b",
                RegexOptions.Compiled | RegexOptions.Singleline), "MyWork"),
        };

        public static string? PageOnlyRequest(string message)
        {
            var folded = TurkishFold.Fold(message);
            return PageOnlyRequests.FirstOrDefault(r => r.Request.IsMatch(folded)).Page;
        }

        public static IEnumerable<Entry> For(ActiveMembership a, Permissions p) => All.Where(e => e.Shown(a, p));
    }
}
