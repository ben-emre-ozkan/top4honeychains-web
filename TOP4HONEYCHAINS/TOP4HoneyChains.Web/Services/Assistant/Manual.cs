using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using TOP4HoneyChains.Web.Models.Entities;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    // The user manuals (docs/manual/content/<language>/manual.md, embedded at build) as sections the help tools can serve
    // (docs/design/assistant.md 10). All five manuals have the same chapters (anchors such as {#ch-sao}) and the same sections in
    // the same order, so a section is known by its chapter and its position: "ch-sao/2" is "Record a honey delivery" in every language.
    public static class Manual
    {
        public sealed record Section(string Key, string Chapter, int Index, string Title, string Text);

        public sealed record Book(string Language, string Intro, IReadOnlyList<Section> Sections);

        // the chapters written for a role (a member reads the chapters of their role and "Getting started")
        public static readonly IReadOnlyDictionary<string, string[]> ChapterRoles = new Dictionary<string, string[]>
        {
            ["ch-start"] = OrgRoles.All,
            ["ch-ro"] = new[] { OrgRoles.RegistrationOfficer },
            ["ch-sao"] = new[] { OrgRoles.SampleAcceptanceOfficer },
            ["ch-lab"] = new[] { OrgRoles.Analyst, OrgRoles.LabManager },
            ["ch-staff"] = new[] { OrgRoles.Staff, OrgRoles.OrgAdmin },
            ["ch-qao"] = new[] { OrgRoles.QualityApprover },
            ["ch-shop"] = new[] { OrgRoles.Staff, OrgRoles.QualityApprover, OrgRoles.OrgAdmin },
            ["ch-orgadmin"] = new[] { OrgRoles.OrgAdmin },
            ["ch-compliance"] = new[] { OrgRoles.ComplianceOfficer }
        };

        // the page of a section (an AssistantPages id); the link is shown only when the member can open that page
        public static readonly IReadOnlyDictionary<string, string> SectionPages = new Dictionary<string, string>
        {
            ["ch-start/8"] = "Profile", ["ch-start/9"] = "Profile",
            ["ch-ro/1"] = "RegistrationStart", ["ch-ro/2"] = "RegistrationStart", ["ch-ro/3"] = "Registration", ["ch-ro/4"] = "Registration", ["ch-ro/5"] = "RegistrationStart",
            ["ch-sao/1"] = "Intake", ["ch-sao/2"] = "IntakeCreate", ["ch-sao/3"] = "Intake", ["ch-sao/4"] = "MyWork",
            ["ch-lab/1"] = "Samples", ["ch-lab/2"] = "Samples", ["ch-lab/3"] = "Samples", ["ch-lab/4"] = "Samples", ["ch-lab/5"] = "MyWork",
            ["ch-staff/1"] = "Workspace", ["ch-staff/2"] = "Workspace", ["ch-staff/3"] = "NewBatch", ["ch-staff/4"] = "Workspace", ["ch-staff/5"] = "Workspace", ["ch-staff/6"] = "Shipments",
            ["ch-qao/1"] = "MyWork", ["ch-qao/2"] = "MyWork", ["ch-qao/3"] = "MyWork", ["ch-qao/4"] = "ConsumerFeedback",
            ["ch-shop/1"] = "Shipments", ["ch-shop/2"] = "Shipments", ["ch-shop/3"] = "MyWork",
            ["ch-orgadmin/1"] = "Workspace", ["ch-orgadmin/2"] = "Storefronts",
            ["ch-compliance/1"] = "Compliance", ["ch-compliance/2"] = "Compliance", ["ch-compliance/3"] = "Compliance", ["ch-compliance/4"] = "Compliance",
            ["ch-compliance/5"] = "Compliance", ["ch-compliance/6"] = "Compliance", ["ch-compliance/7"] = "Compliance", ["ch-compliance/8"] = "Compliance"
        };

        // Sections written before later changes to their pages (the manuals are of 21 Nov 2026, commit a90de0a; D-97 to D-106 changed
        // these screens afterwards). Their steps are served only with this note, and steps naming a button or field the page no
        // longer shows are left out (Names below).
        public static readonly IReadOnlyDictionary<string, string> OutOfDate = new Dictionary<string, string>
        {
            ["ch-ro/1"] = "the number field is now the official holding number (İşletme tanımlama numarası) or the platform number (D-104)",
            ["ch-ro/2"] = "registration now also asks for the beekeeper's honey types and names the holding number first (D-103, D-104)",
            ["ch-sao/2"] = "the containers step changed: container cards, the seal pool, three closures, plastic seals only on the association's containers, (i) texts and a glossary (D-97, D-106, D-109)",
            ["ch-sao/3"] = "seal labels are now tear-strip labels with the seal's short address (D-106)",
            ["ch-lab/3"] = "some lab values are optional and a blended batch can get a final honey result (D-98, D-100)",
            ["ch-staff/2"] = "on the association path CCP 2 and 3 are not applicable after the approved lab report, and CCP 2 changed (D-98, D-99)",
            ["ch-staff/3"] = "emptying a container into a batch now asks for its seal check (D-106); on the association path CCP 4 to 6 are not applicable (D-98)",
            ["ch-staff/4"] = "on the association path CCP 4 to 6 are not applicable, and CCP 6, 7 and 10 changed (D-98, D-99)",
            ["ch-qao/1"] = "a CCP record can now be sent back with a reason (D-101)",
            ["ch-qao/2"] = "a control sheet can now be sent back with a reason, and on the association path the officer marks a lot \"ready for packing\" (D-98, D-101)",
            ["ch-qao/3"] = "a blended batch can need a final honey result before finalizing (D-100)",
            ["ch-shop/2"] = "the storage record (CCP 10) changed (D-99)"
        };

        private static readonly ConcurrentDictionary<string, Book?> Books = new();

        public static Book? For(string language) =>
            Books.GetOrAdd(language, l => Load(l)) ?? (language == "en" ? null : For("en"));

        private static Book? Load(string language)
        {
            using var stream = typeof(Manual).Assembly.GetManifestResourceStream($"TOP4HoneyChains.Web.Manual.{language}.md");
            if (stream == null)
                return null;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Parse(language, reader.ReadToEnd());
        }

        private static readonly Regex Heading = new(@"^(#{1,2}) (.*?)(\s*\{#([^}]*)\})?\s*$", RegexOptions.Compiled);

        public static Book Parse(string language, string markdown)
        {
            var sections = new List<Section>();
            var intro = new StringBuilder();
            string? chapter = null, title = null;
            var index = 0;
            var text = new StringBuilder();
            void Flush()
            {
                if (chapter != null && title != null)
                    sections.Add(new Section($"{chapter}/{index}", chapter, index, title, Clean(text.ToString())));
                text.Clear();
            }
            foreach (var line in markdown.Replace("\r", "").Split('\n'))
            {
                var m = Heading.Match(line);
                if (m.Success && m.Groups[1].Length == 1)
                {
                    Flush();
                    chapter = m.Groups[4].Success ? m.Groups[4].Value : null;
                    title = null;
                    index = 0;
                    continue;
                }
                if (m.Success && chapter != null)
                {
                    Flush();
                    title = Clean(m.Groups[2].Value);
                    index++;
                    continue;
                }
                if (chapter == "ch-glance" && title == null)
                    intro.AppendLine(line);
                else
                    text.AppendLine(line);
            }
            Flush();
            return new Book(language, Clean(intro.ToString()), sections);
        }

        private static readonly Regex Image = new(@"^[ \t]*!\[.*$", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex Anchor = new(@"\s*\{#[^}]*\}", RegexOptions.Compiled);
        private static readonly Regex Ref = new(@"\[([^\]]+)\]\((#[^)]*|[^)]*\.png)\)", RegexOptions.Compiled);
        private static readonly Regex Blank = new(@"\n{3,}", RegexOptions.Compiled);

        // images out, anchors out, internal links to their text, at most one empty line
        public static string Clean(string s) =>
            Blank.Replace(Ref.Replace(Anchor.Replace(Image.Replace(s, ""), ""), "$1"), "\n\n").Trim();

        // the names the manual writes in bold (buttons, fields, menu entries; "Menu > Entry" is split at ">")
        public static IEnumerable<string> Names(string text) =>
            Regex.Matches(text, @"\*\*([^*]+)\*\*").Select(m => m.Groups[1].Value)
                .SelectMany(n => n.Split(" > ", StringSplitOptions.TrimEntries)).Where(n => n.Length > 1).Distinct();

        // search: query words against the title (three times) and the text; Turkish-folded, by word stems of up to 5 letters
        public static IEnumerable<(Section Section, int Score)> Search(IEnumerable<Section> sections, string query)
        {
            var words = TurkishFold.Fold(query).Split(new[] { ' ', ',', '.', '?', '!', '\'', '"', '-' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length >= 3 && !Stop.Contains(w)).Select(w => w.Length > 5 ? w[..5] : w).Distinct().ToList();
            if (words.Count == 0)
                return Enumerable.Empty<(Section, int)>();
            return sections
                .Select(s => (Section: s, Title: TurkishFold.Fold(s.Title), Text: TurkishFold.Fold(s.Text)))
                .Select(s => (s.Section, Score: words.Sum(w => (s.Title.Contains(w) ? 3 : 0) + (s.Text.Contains(w) ? 1 : 0))))
                .Where(s => s.Score >= 3)
                .OrderByDescending(s => s.Score);
        }

        private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
        {
            "nasil", "nasıl", "how", "the", "and", "can", "bir", "icin", "için", "ile", "what", "where", "nerede", "nedir", "yapilir", "yapılır",
            "yaparim", "yaparım", "ederim", "olur", "mi", "mu", "do", "does", "you", "your", "benim", "ben"
        };
    }
}
