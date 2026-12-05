using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using TOP4HoneyChains.Web.Models.Entities;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using TOP4HoneyChains.Web.Tests.Demo;
using Xunit;

namespace TOP4HoneyChains.Web.Tests.E2E
{
    // D-113: the assistant switched on with the Fake model, on its own database with migration 038 (no real personal data)
    public sealed class AssistantApp : E2EApp
    {
        public const string AssistantDatabaseName = "TOP4HoneyChainsAssistantE2E";

        protected override string DatabaseName => AssistantDatabaseName;

        protected override void AddSettings(Dictionary<string, string?> settings)
        {
            settings["Features:Assistant"] = "true";
            settings["Assistant:Provider"] = "Fake";
            settings["Assistant:Audience"] = "TestOrganizations";
            settings["Features:ConsumerAccounts"] = "true";
        }

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            var script = await File.ReadAllTextAsync(DemoReference.RepoFile("db", "migrations", "038_assistant.sql"));
            await DemoReference.RunScriptAsync(ConnectionString, script);
        }
    }

    [CollectionDefinition("Assistant")]
    public class AssistantCollection : ICollectionFixture<AssistantApp> { }

    [Collection("Assistant")]
    [Trait("Category", "E2E")]
    public class AssistantOnTests
    {
        private readonly AssistantApp _app;
        public AssistantOnTests(AssistantApp app) => _app = app;

        private FakeScript Script => _app.Services.GetRequiredService<FakeScript>();

        private async Task<int> TestOrgAsync(string name, bool testData = true)
        {
            var org = await _app.CreateOrgAsync(name, null, (Capabilities.Processing, null));
            await _app.WithContextAsync(async db =>
            {
                (await db.Organizations.FindAsync(org))!.IsTestData = testData;
                return await db.SaveChangesAsync();
            });
            return org;
        }

        private async Task<UserClient> MemberAsync(int org, string userName, string role = OrgRoles.OrgAdmin)
        {
            await _app.AddMemberAsync(org, await _app.CreateUserAsync(userName), role);
            return await UserClient.LoginAsync(_app, userName);
        }

        private static async Task<JsonNode> SendAsync(UserClient client, string text, Guid? conversation = null)
        {
            var body = new JsonObject { ["text"] = text, ["conversationId"] = conversation?.ToString() }.ToJsonString();
            var response = await client.PostJsonAsync("/assistant/messages", body, "/MyWork/Index");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        }

        private static IEnumerable<JsonNode> Segments(JsonNode reply) =>
            reply["blocks"]!.AsArray().SelectMany(b => b!["items"]!.AsArray()).SelectMany(i => i!.AsArray()).Select(s => s!);

        [Fact]
        public void Tests_use_the_fake_model_even_with_a_key_in_user_secrets()
        {
            using var scope = _app.Services.CreateScope();
            var model = scope.ServiceProvider.GetRequiredService<TOP4HoneyChains.Web.Services.Assistant.Model.AssistantModelFactory>().Current();
            Assert.IsType<FakeAssistantModel>(model);
            var startup = scope.ServiceProvider.GetRequiredService<TOP4HoneyChains.Web.Services.Assistant.AssistantStartup>();
            Assert.True(startup.Allowed, $"switched on {startup.SwitchedOn}, refusal {startup.Refusal}");
            Assert.True(scope.ServiceProvider.GetRequiredService<TOP4HoneyChains.Web.Services.Assistant.AssistantTables>().PresentAsync().Result);
            Assert.Equal(0, NoProviderCalls.Attempts);
        }

        [Fact]
        public async Task Only_members_of_test_organizations_get_the_assistant()
        {
            var real = await TestOrgAsync("zz_test assistant real org", testData: false);
            var realMember = await MemberAsync(real, "zz_test_ast_real");
            Assert.Equal(404, await realMember.StatusAsync("/assistant/conversations"));
            var page = await realMember.HtmlAsync("/MyWork/Index");
            Assert.DoesNotContain("assistant-toggle", page);
            Assert.DoesNotContain("assistant.js", page);

            await _app.CreateUserAsync("zz_test_ast_admin", "Administrator");
            Assert.Equal(404, await (await UserClient.LoginAsync(_app, "zz_test_ast_admin")).StatusAsync("/assistant/conversations"));
            Assert.Equal(302, await UserClient.Anonymous(_app).StatusAsync("/assistant/conversations"));

            var test = await TestOrgAsync("zz_test assistant test org");
            var member = await MemberAsync(test, "zz_test_ast_member");
            Assert.Equal(200, await member.StatusAsync("/assistant/conversations"));
            // the panel: button, dialog and script for this member only
            var html = await member.HtmlAsync("/MyWork/Index");
            Assert.Contains("id=\"assistant-toggle\"", html);
            Assert.Contains("id=\"assistant-panel\"", html);
            Assert.Contains("/js/assistant.js", html);
        }

        [Fact]
        public async Task A_turn_runs_a_tool_hides_people_from_the_model_and_shows_them_to_the_user()
        {
            var org = await TestOrgAsync("zz_test assistant turn org");
            await _app.AddMemberAsync(org, await _app.CreateUserAsync("zz_test_ast_colleague"), OrgRoles.Staff);
            var client = await MemberAsync(org, "zz_test_ast_turn");

            Script.Reset();
            Script.Enqueue(FakeStep.CallAll(("my_work", "{}"), ("my_areas", "{}")), FakeStep.Say("**Done.** Ask ⟦E1⟧ or ⟦P1⟧."));
            var reply = await SendAsync(client, "Is zz_test_ast_colleague@example.invalid (zz_test_ast_colleague) waiting for me?");
            Assert.Equal("ok", reply["outcome"]!.GetValue<string>());
            Assert.Equal(0, NoProviderCalls.Attempts);

            // the model never saw the e-mail address or the user name
            var bodies = Script.Bodies;
            Assert.Equal(2, bodies.Count);
            Assert.All(bodies, b => Assert.DoesNotContain("zz_test_ast_colleague", b));
            Assert.Contains("⟦E1⟧", bodies[0]);
            Assert.Contains("\"name\":\"my_areas\"", bodies[0]);
            Assert.Contains("tool_result", bodies[1]);

            // the user sees the values
            var segments = Segments(reply).ToList();
            Assert.Equal("Done.", segments.First(s => s["t"]!.GetValue<string>() == "bold")["v"]!.GetValue<string>());
            var people = segments.Where(s => s["t"]!.GetValue<string>() == "person").Select(s => s["v"]?.GetValue<string>()).ToList();
            Assert.Contains("zz_test_ast_colleague@example.invalid", people);
            Assert.Contains("zz_test_ast_colleague", people);

            // the conversation is stored with aliases only and listed for its owner
            var id = Guid.Parse(reply["conversationId"]!.GetValue<string>());
            await using (var conn = new SqlConnection(_app.ConnectionString))
            {
                await conn.OpenAsync();
                await using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.AssistantMessages WHERE ConversationId = @id AND Content LIKE '%zz[_]test[_]ast[_]colleague%'", conn);
                cmd.Parameters.AddWithValue("@id", id);
                Assert.Equal(0, (int)(await cmd.ExecuteScalarAsync())!);
                await using var count = new SqlCommand("SELECT (SELECT COUNT(*) FROM dbo.AssistantMessages WHERE ConversationId = @id) * 100 + (SELECT COUNT(*) FROM dbo.AssistantToolCalls WHERE ConversationId = @id) * 10 + (SELECT COUNT(*) FROM dbo.AssistantUsage WHERE ConversationId = @id)", conn);
                count.Parameters.AddWithValue("@id", id);
                // user, assistant with two calls, two results, answer = 4 messages; 2 tool calls; 1 usage row
                Assert.Equal(421, (int)(await count.ExecuteScalarAsync())!);
                // nothing of a read turn reached the audit chain (only a confirmed action writes one row, AssistantActionTests)
                await using var audit = new SqlCommand("SELECT COUNT(*) FROM dbo.AuditEntries WHERE Entity LIKE 'Assistant%' AND Entity <> 'AssistantAction'", conn);
                Assert.Equal(0, (int)(await audit.ExecuteScalarAsync())!);
            }
            var list = await client.HtmlAsync("/assistant/conversations");
            Assert.Contains(id.ToString(), list);
            var shown = await client.HtmlAsync($"/assistant/conversations/{id}");
            Assert.Contains("zz_test_ast_colleague@example.invalid", shown);

            // a follow-up in the same conversation keeps the aliases
            Script.Reset();
            Script.Enqueue(FakeStep.Say("Still ⟦E1⟧."));
            var next = await SendAsync(client, "And zz_test_ast_colleague@example.invalid?", id);
            Assert.Contains("⟦E1⟧", Script.Bodies.Single());
            Assert.DoesNotContain("zz_test_ast_colleague", Script.Bodies.Single());
            Assert.Contains(Segments(next), s => s["v"]?.GetValue<string>() == "zz_test_ast_colleague@example.invalid");

            // nobody else reads or deletes it
            var other = await MemberAsync(org, "zz_test_ast_other");
            Assert.Equal(404, await other.StatusAsync($"/assistant/conversations/{id}"));
            Assert.Equal(HttpStatusCode.NotFound, (await other.PostJsonAsync($"/assistant/conversations/{id}/delete", "{}", "/MyWork/Index")).StatusCode);
            var gone = await SendAsync(other, "hello", id);
            Assert.Equal("not_found", gone["outcome"]!.GetValue<string>());

            // the owner deletes it
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostJsonAsync($"/assistant/conversations/{id}/delete", "{}", "/MyWork/Index")).StatusCode);
            Assert.Equal(404, await client.StatusAsync($"/assistant/conversations/{id}"));
        }

        [Fact]
        public async Task A_tool_the_role_may_not_use_is_not_offered_and_links_are_checked()
        {
            var org = await TestOrgAsync("zz_test assistant role org");
            var client = await MemberAsync(org, "zz_test_ast_staff", OrgRoles.Staff);
            Script.Reset();
            // the model asks for a tool it was not offered, and writes a link of its own
            Script.Enqueue(FakeStep.Call("find_beekeeper", "{\"number\":\"⟦N1⟧\"}"), FakeStep.Say("See https://evil.example.invalid and ⟦L7⟧."));
            var reply = await SendAsync(client, "Find TR-BEE-TEST-000001");
            Assert.DoesNotContain("\"name\":\"find_beekeeper\"", Script.Bodies[0]);
            Assert.DoesNotContain("TR-BEE-TEST-000001", Script.Bodies[0]);
            Assert.Contains("not available to you", Script.Bodies[1]);
            Assert.DoesNotContain(Segments(reply), s => s["t"]!.GetValue<string>() == "link");
            Assert.Contains(Segments(reply), s => s["v"]?.GetValue<string>()?.Contains("https://evil.example.invalid") == true);
        }

        [Fact]
        public async Task A_request_that_would_carry_a_real_value_is_blocked_and_recorded_without_it()
        {
            var org = await TestOrgAsync("zz_test assistant gate org");
            var client = await MemberAsync(org, "zz_test_ast_gate");
            Script.Reset();
            // the model writes the typed number back in clear in its tool call: the next request is stopped by the last gate
            Script.Enqueue(FakeStep.Call("my_work", "{\"note\":\"TR-BEE-TEST-000777\"}"), FakeStep.Say("never sent"));
            var reply = await SendAsync(client, "Is TR-BEE-TEST-000777 waiting?");
            Assert.Equal("blocked", reply["outcome"]!.GetValue<string>());
            Assert.Single(Script.Bodies);
            Assert.DoesNotContain("TR-BEE-TEST-000777", Script.Bodies[0]);
            Assert.NotNull(reply["notice"]);
            await using var conn = new SqlConnection(_app.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.AssistantIncidents WHERE Kind = 'last_gate' AND Detail NOT LIKE '%000777%'", conn);
            Assert.True((int)(await cmd.ExecuteScalarAsync())! >= 1);
            await using var stored = new SqlCommand("SELECT COUNT(*) FROM dbo.AssistantMessages WHERE Content LIKE '%000777%'", conn);
            Assert.Equal(0, (int)(await stored.ExecuteScalarAsync())!);
        }

        [Fact]
        public async Task My_work_links_open_only_pages_of_the_user()
        {
            var org = await TestOrgAsync("zz_test assistant link org");
            var client = await MemberAsync(org, "zz_test_ast_links");
            Script.Reset();
            Script.Enqueue(FakeStep.Call("my_areas"), FakeStep.Say("Open ⟦L1⟧ or ⟦L2⟧."));
            var reply = await SendAsync(client, "What can I do here?");
            var links = Segments(reply).Where(s => s["t"]!.GetValue<string>() == "link").Select(s => s["href"]!.GetValue<string>()).ToList();
            Assert.Equal(new[] { "/MyWork/Index", "/OrgWorkspace/Index" }, links);
        }
    }
}
