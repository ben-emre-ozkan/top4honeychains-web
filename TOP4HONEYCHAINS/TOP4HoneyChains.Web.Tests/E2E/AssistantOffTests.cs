using System.Net;
using TOP4HoneyChains.Web.Models.Entities;
using Xunit;

namespace TOP4HoneyChains.Web.Tests.E2E
{
    // D-113 (brief rule 7): with Features:Assistant off (the default, as on the live site) the assistant leaves no trace: every
    // endpoint answers 404, also for a member of a test organization, and the application runs without the assistant's tables
    [Collection("E2E")]
    [Trait("Category", "E2E")]
    public class AssistantOffTests
    {
        private readonly E2EApp _app;
        public AssistantOffTests(E2EApp app) => _app = app;

        [Fact]
        public async Task The_switched_off_assistant_answers_404_everywhere()
        {
            var org = await _app.CreateOrgAsync("zz_test assistant off", null, (Capabilities.Processing, null));
            await _app.WithContextAsync(async db =>
            {
                var o = await db.Organizations.FindAsync(org);
                o!.IsTestData = true;
                return await db.SaveChangesAsync();
            });
            await _app.AddMemberAsync(org, await _app.CreateUserAsync("zz_test_assistant_off"), OrgRoles.OrgAdmin);
            var member = await UserClient.LoginAsync(_app, "zz_test_assistant_off");

            Assert.Equal(404, await member.StatusAsync("/assistant/conversations"));
            Assert.Equal(404, await member.StatusAsync($"/assistant/conversations/{Guid.NewGuid()}"));
            foreach (var path in new[] { "/assistant/messages", $"/assistant/conversations/{Guid.NewGuid()}/delete" })
            {
                var r = await member.RawPostAsync(path);
                Assert.True(r.StatusCode == HttpStatusCode.NotFound, path + " " + r.StatusCode + " " + string.Join(",", r.Headers.Select(h => h.Key)) + " " + await r.Content.ReadAsStringAsync());
            }
            Assert.DoesNotContain("/assistant", await member.HtmlAsync("/MyWork/Index"));
        }
    }
}
