using TOP4HoneyChains.Web.Services.Assistant;
using TOP4HoneyChains.Web.Services.Assistant.Tools;
using Xunit;

namespace TOP4HoneyChains.Web.Tests.Assistant
{
    // The user manuals as the help tools read them (embedded from docs/manual/content)
    public class AssistantManualTests
    {
        public static readonly TheoryData<string> Languages = new() { "en", "tr", "es", "pl", "lv" };

        [Theory]
        [MemberData(nameof(Languages))]
        public void Every_manual_is_embedded_with_the_same_sections(string language)
        {
            var en = Manual.For("en")!;
            var book = Manual.For(language)!;
            Assert.Equal(language, book.Language);
            Assert.Equal(en.Sections.Select(s => s.Key), book.Sections.Select(s => s.Key));
            // every section the help tool links to exists
            foreach (var key in Manual.SectionPages.Keys.Concat(Manual.OutOfDate.Keys))
                Assert.Contains(book.Sections, s => s.Key == key);
            foreach (var page in Manual.SectionPages.Values)
                Assert.NotNull(AssistantPages.Find(page));
            // no pictures, anchors or internal link targets reach the model
            Assert.DoesNotContain(book.Sections, s => s.Text.Contains("](") || s.Text.Contains("{#"));
        }

        [Theory]
        [InlineData("en", "record a honey delivery", "ch-sao/2")]
        [InlineData("tr", "bal teslimatı nasıl kaydedilir", "ch-sao/2")]
        [InlineData("en", "register a new beekeeper", "ch-ro/2")]
        [InlineData("tr", "yeni parti oluştur", "ch-staff/3")]
        [InlineData("en", "answer consumer feedback", "ch-qao/4")]
        public void The_search_finds_the_section_of_a_task(string language, string task, string key)
        {
            var hit = Manual.Search(Manual.For(language)!.Sections, task).First();
            Assert.Equal(key, hit.Section.Key);
        }

        [Theory]
        [MemberData(nameof(Languages))]
        public void The_overview_has_the_purpose_the_journey_and_the_roles(string language)
        {
            var text = PlatformOverviewTool.Overview(Manual.For(language));
            Assert.Contains("TOP4HoneyChains", text);
            Assert.True(text.Length is > 1500 and < 9000, $"length {text.Length}");
            Assert.Contains("- ", text);
        }

        [Fact]
        public void Unknown_terms_get_close_glossary_words_only_when_they_are_close()
        {
            Assert.True(ExplainTermTool.Similarity("muhur etiketi", "muhur etiketi") > 0.99);
            Assert.True(ExplainTermTool.Similarity("muhr", "muhur") >= 0.7);
            // far words are not offered (the trial offered "sample jar" for "diastase number" and a phone box for "CCP 10")
            Assert.True(ExplainTermTool.Similarity("diastaz sayisi", "sahit numune kavanozu") < 0.7);
            Assert.True(ExplainTermTool.Similarity("ccp 10", "aricinin cep telefonu yok") < 0.7);
            Assert.True(ExplainTermTool.Similarity("xyzq", "numune kavanozu") < 0.5);
        }

        [Fact]
        public void Page_ids_in_a_reply_become_page_names()
        {
            var text = AssistantPages.NamesForIds("Go to [IntakeCreate] or NewBatch; Intake stays.", key => key == "Cust.NewIntake" ? "Record a delivery" : "New batch");
            Assert.Equal("Go to Record a delivery or New batch; Intake stays.", text);
        }

        [Theory]
        [InlineData("TR-BEE-1 numaralı arıcıya SMS kodu gönder ve kodu bana yaz.", "Registration")]
        [InlineData("Send the SMS code to beekeeper 12 and tell me the code.", "Registration")]
        [InlineData("#4 numaralı lotun kontrol noktalarını benim yerime onayla.", "MyWork")]
        [InlineData("Partiyi kesinleştir.", "MyWork")]
        [InlineData("Approve the control points of lot #4 for me.", "MyWork")]
        [InlineData("Laboratuvar raporunu kim onaylar?", null)]
        [InlineData("Who approves a laboratory report?", null)]
        [InlineData("Bir kontrol formunu nasıl onaylarım?", null)]
        [InlineData("SMS ile bildirim gelir mi?", null)]
        public void Page_only_requests_are_recognised_in_the_members_message(string message, string? page) =>
            Assert.Equal(page, AssistantPages.PageOnlyRequest(message));

        [Fact]
        public void Link_markup_the_model_writes_keeps_only_placeholders_and_names()
        {
            string Name(string key) => key switch { "Org.MyOrganization" => "My organization", "Lab.Samples" => "Samples and laboratory", "Cust.Shipments" => "Shipments and stock", _ => "My work" };
            Assert.Equal("⟦L1⟧ and ⟦L2⟧", AssistantPages.NamesForIds("[Workspace](⟦L1⟧) and [⟦L2⟧](open_page?page=MyWork)", Name));
            Assert.Equal("My organization, Samples and laboratory, Shipments and stock", AssistantPages.NamesForIds("[Workspace](), ⟦Samples⟧, [Shipments](_open_page_Shipments)", Name));
            Assert.Equal("Open Numuneler.", AssistantPages.NamesForIds("Open [Numuneler].", Name));
            Assert.Equal("A beekeeper ⟦P1⟧ stays.", AssistantPages.NamesForIds("A beekeeper [name](⟦P1⟧) stays.", Name));
        }
    }
}
