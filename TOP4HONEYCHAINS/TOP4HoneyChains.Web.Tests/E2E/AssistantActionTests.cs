using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TOP4HoneyChains.Web.Models.Entities;
using TOP4HoneyChains.Web.Services.Assistant;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using Xunit;

namespace TOP4HoneyChains.Web.Tests.E2E
{
    // D-113 (brief rule 2): a propose tool stores a pending action after the platform's checks; nothing changes until the member
    // confirms on the server's card; confirm re-checks owner, membership, permission, hash and expiry, runs the page's service once
    // and writes one audit row flagged "assistant".
    [Collection("Assistant")]
    [Trait("Category", "E2E")]
    public class AssistantActionTests
    {
        private readonly AssistantApp _app;
        public AssistantActionTests(AssistantApp app) => _app = app;

        private FakeScript Script => _app.Services.GetRequiredService<FakeScript>();

        private async Task<int> PlantAsync(string name)
        {
            var org = await _app.CreateOrgAsync(name, null, (Capabilities.Processing, null), (Capabilities.Packing, null));
            await _app.WithContextAsync(async db =>
            {
                (await db.Organizations.FindAsync(org))!.IsTestData = true;
                return await db.SaveChangesAsync();
            });
            return org;
        }

        private async Task<UserClient> MemberAsync(int org, string userName, string role)
        {
            await _app.AddMemberAsync(org, await _app.CreateUserAsync(userName), role);
            return await UserClient.LoginAsync(_app, userName);
        }

        // a delivered lot of the organization with every lot CCP completed and approved (as PlantBatchTests)
        private Task<int> LotAsync(int ownerOrgId, decimal kg = 100) => _app.WithContextAsync(async db =>
        {
            var honey = await db.HoneyTypes.Select(h => h.HoneyTypeId).FirstAsync();
            var period = await db.RawHoneyProductionPeriods.Select(p => p.RawHoneyProductionPeriodId).FirstAsync();
            var beekeeper = new Beekeeper
            {
                BeekeeperId = Guid.NewGuid().ToString(), BeekeeperFirstName = "zz_test", BeekeeperLastName = "Assistant", BeekeeperBirthDate = new DateOnly(1980, 1, 1),
                BeekeeperBusinessNumber = "ZZ-AA-" + Guid.NewGuid().ToString("N")[..8], IsActive = true
            };
            db.Beekeepers.Add(beekeeper);
            await db.SaveChangesAsync();
            var apiary = new Apiary { ApiaryBeekeeperId = beekeeper.BeekeeperId, ApiaryTitle = "zz_test apiary", ApiaryBeehivesCount = 10, ApiaryQRCode = Guid.NewGuid() };
            db.Apiaries.Add(apiary);
            await db.SaveChangesAsync();
            var lot = new RawHoneyProduction
            {
                RawHoneyProductionApiaryId = apiary.ApiaryId, RawHoneyProductionAmount = kg, RawHoneyProductionDate = DateOnly.FromDateTime(DateTime.Today),
                OwnerOrgId = ownerOrgId, RawHoneyProductionHoneyType = honey, RawHoneyProductionPeriodId = period, OriginCountry = "TR"
            };
            db.RawHoneyProductions.Add(lot);
            await db.SaveChangesAsync();
            foreach (var ccp in await db.CriticalControlPoints.Where(c => c.AppliesTo == CcpAppliesTo.RawLot).Select(c => c.Id).ToListAsync())
                db.RawHoneyCCPAssignments.Add(new RawHoneyCCPAssignment
                {
                    RawHoneyProductionId = lot.RawHoneyProductionId, RawHoneyCCPAssignmentCCP = ccp, RawHoneyCCPAssignmentStatus = AssignmentStatusIds.Completed,
                    RawHoneyCCPAssignmentStartDate = DateTime.Now, ApprovedAt = DateTime.Now, ApprovedByUserId = "zz_test_seed"
                });
            await db.SaveChangesAsync();
            return lot.RawHoneyProductionId;
        });

        private static async Task<JsonNode> SendAsync(UserClient client, string text, string? conversation = null)
        {
            var body = new JsonObject { ["text"] = text, ["conversationId"] = conversation }.ToJsonString();
            var response = await client.PostJsonAsync("/assistant/messages", body, "/MyWork/Index");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        }

        private static async Task<(int Status, JsonNode? Card)> DecideAsync(UserClient client, string actionId, string what)
        {
            var response = await client.PostJsonAsync($"/assistant/actions/{actionId}/{what}", "", "/MyWork/Index");
            var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, response.StatusCode == HttpStatusCode.OK ? JsonNode.Parse(text) : null);
        }

        private static string BatchCall(int lot, string kg, string title = "zz_test Assistant batch") =>
            new JsonObject { ["title"] = title, ["lots"] = new JsonArray(new JsonObject { ["lot"] = lot, ["kg"] = kg }) }.ToJsonString();

        private Task<int> BatchesAsync(int org) => _app.WithContextAsync(db => db.FinalHoneyProductions.CountAsync(f => f.OwnerOrgId == org));

        private Task<int> AuditAsync(string actionId) =>
            _app.WithContextAsync(db => db.AuditEntries.CountAsync(a => a.Entity == "AssistantAction" && a.EntityKey == actionId && a.Flags == "assistant"));

        private Task<int> SetActionAsync(string actionId, string sql) => _app.WithContextAsync(db =>
            db.Database.ExecuteSqlRawAsync($"UPDATE dbo.AssistantPendingActions SET {sql} WHERE ActionId = {{0}}", actionId));

        [Fact]
        public async Task A_proposed_batch_is_saved_only_when_its_owner_confirms_it_once()
        {
            var org = await PlantAsync("zz_test AA plant");
            var lot = await LotAsync(org);
            var staff = await MemberAsync(org, "zz_test_aa_staff", OrgRoles.Staff);
            var colleague = await MemberAsync(org, "zz_test_aa_colleague", OrgRoles.Staff);

            Script.Reset();
            Script.Enqueue(FakeStep.Call("propose_batch", BatchCall(lot, "12,5")), FakeStep.Say("I prepared it; please check the card."));
            var reply = await SendAsync(staff, "Make a batch of 12,5 kg from my lot");
            // a stored action ends the turn: no further model call (the card speaks for itself)
            Assert.Single(Script.Bodies);
            var card = reply["action"]!;
            Assert.Equal("open", card["state"]!.GetValue<string>());
            Assert.Contains(card["fields"]!.AsArray(), f => f!["value"]!.GetValue<string>() == "zz_test Assistant batch");
            Assert.Equal("/OrgWorkspace/NewBatch", card["open"]!["href"]!.GetValue<string>());
            Assert.Equal(0, await BatchesAsync(org));
            var id = card["actionId"]!.GetValue<string>();
            Assert.True(id.Length >= 32);

            // another member (same organization) cannot see, confirm or cancel it; no antiforgery token, no change
            Assert.Equal(404, (await DecideAsync(colleague, id, "confirm")).Status);
            Assert.Equal(404, (await DecideAsync(colleague, id, "cancel")).Status);
            Assert.Equal(404, await colleague.StatusAsync($"/assistant/actions/{id}"));
            Assert.Equal(400, (int)(await staff.PostWithTokenAsync($"/assistant/actions/{id}/confirm", new(), "zz_test_not_a_token")).StatusCode);
            Assert.Equal(0, await BatchesAsync(org));

            var (status, confirmed) = await DecideAsync(staff, id, "confirm");
            Assert.Equal(200, status);
            Assert.Equal("confirmed", confirmed!["state"]!.GetValue<string>());
            Assert.StartsWith("/OrgWorkspace/Batch/", confirmed["result"]!["href"]!.GetValue<string>());
            var batch = await _app.WithContextAsync(db => db.FinalHoneyProductions.AsNoTracking().Include(f => f.FinalHoneyProductionDetails).SingleAsync(f => f.OwnerOrgId == org));
            Assert.Equal(12.5m, batch.FinalHoneyProductionTotalAmount);
            Assert.Equal("zz_test Assistant batch", batch.FinalHoneyProductionTitle);
            Assert.Equal(1, await AuditAsync(id));

            // single use: a second confirm or a cancel changes nothing
            Assert.Equal("confirmed", (await DecideAsync(staff, id, "confirm")).Card!["state"]!.GetValue<string>());
            Assert.Equal("confirmed", (await DecideAsync(staff, id, "cancel")).Card!["state"]!.GetValue<string>());
            Assert.Equal(1, await BatchesAsync(org));
            Assert.Equal(1, await AuditAsync(id));
        }

        [Fact]
        public async Task A_check_that_fails_goes_back_to_the_model_and_stores_nothing()
        {
            var org = await PlantAsync("zz_test AA check plant");
            var lot = await LotAsync(org, kg: 10);
            var staff = await MemberAsync(org, "zz_test_aa_check", OrgRoles.Staff);

            Script.Reset();
            Script.Enqueue(FakeStep.Call("propose_batch", BatchCall(lot, "50")), FakeStep.Say("That is more than is left."));
            var reply = await SendAsync(staff, "Make a batch of 50 kg");
            Assert.Null(reply["action"]);
            Assert.Contains("\"is_error\":true", Script.Bodies[1].Replace(" ", ""));
            await using var conn = new Microsoft.Data.SqlClient.SqlConnection(_app.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = new Microsoft.Data.SqlClient.SqlCommand(
                "SELECT COUNT(*) FROM dbo.AssistantPendingActions WHERE OrgId = @org", conn);
            cmd.Parameters.AddWithValue("@org", org);
            Assert.Equal(0, (int)(await cmd.ExecuteScalarAsync())!);
        }

        [Fact]
        public async Task Confirm_rechecks_expiry_the_stored_payload_and_the_role()
        {
            var org = await PlantAsync("zz_test AA recheck plant");
            var lot = await LotAsync(org);
            var staff = await MemberAsync(org, "zz_test_aa_recheck", OrgRoles.Staff);

            async Task<string> ProposeAsync()
            {
                Script.Reset();
                Script.Enqueue(FakeStep.Call("propose_batch", BatchCall(lot, "5")), FakeStep.Say("Prepared."));
                return (await SendAsync(staff, "batch of 5 kg"))["action"]!["actionId"]!.GetValue<string>();
            }

            // expired: nothing is saved
            var expired = await ProposeAsync();
            await SetActionAsync(expired, "ExpiresAt = DATEADD(minute, -1, SYSUTCDATETIME())");
            Assert.Equal("expired", (await DecideAsync(staff, expired, "confirm")).Card!["state"]!.GetValue<string>());

            // a changed payload fails the hash
            var changed = await ProposeAsync();
            await SetActionAsync(changed, "Payload = REPLACE(Payload, 'zz_test Assistant batch', 'zz_test Changed batch')");
            Assert.Equal("failed", (await DecideAsync(staff, changed, "confirm")).Card!["state"]!.GetValue<string>());

            // a cancelled action stays cancelled
            var later = await ProposeAsync();
            Assert.Equal("cancelled", (await DecideAsync(staff, later, "cancel")).Card!["state"]!.GetValue<string>());
            Assert.Equal("cancelled", (await DecideAsync(staff, later, "confirm")).Card!["state"]!.GetValue<string>());
            Assert.Equal(0, await BatchesAsync(org));

            // one open action per conversation: a new proposal in the same conversation cancels the open one
            Script.Reset();
            Script.Enqueue(FakeStep.Call("propose_batch", BatchCall(lot, "5")), FakeStep.Call("propose_batch", BatchCall(lot, "6")));
            var first = await SendAsync(staff, "batch of 5 kg");
            var second = await SendAsync(staff, "make it 6 kg", first["conversationId"]!.GetValue<string>());
            var firstId = first["action"]!["actionId"]!.GetValue<string>();
            Assert.Equal("cancelled", (await DecideAsync(staff, firstId, "confirm")).Card!["state"]!.GetValue<string>());
            Assert.Equal("open", second["action"]!["state"]!.GetValue<string>());
            Assert.Equal("cancelled", (await DecideAsync(staff, second["action"]!["actionId"]!.GetValue<string>(), "cancel")).Card!["state"]!.GetValue<string>());

            // the role lost the right since the proposal
            var demoted = await ProposeAsync();
            await _app.WithContextAsync(async db =>
            {
                // the member is the organization's only one
                var m = await db.Memberships.SingleAsync(x => x.OrgId == org);
                m.OrgRole = OrgRoles.QualityApprover;
                return await db.SaveChangesAsync();
            });
            var card = (await DecideAsync(staff, demoted, "confirm")).Card!;
            Assert.Equal("failed", card["state"]!.GetValue<string>());
            Assert.False(string.IsNullOrEmpty(card["message"]?.GetValue<string>()));
            Assert.Equal(0, await BatchesAsync(org));

        }

        [Fact]
        public async Task A_role_without_the_right_is_not_offered_the_propose_tool()
        {
            var org = await PlantAsync("zz_test AA qa plant");
            var qa = await MemberAsync(org, "zz_test_aa_qa", OrgRoles.QualityApprover);
            Script.Reset();
            Script.Enqueue(FakeStep.Call("propose_batch", BatchCall(1, "5")), FakeStep.Say("You cannot."));
            var reply = await SendAsync(qa, "Make a batch");
            Assert.DoesNotContain("\"name\":\"propose_batch\"", Script.Bodies[0]);
            Assert.Null(reply["action"]);
        }

        [Fact]
        public async Task A_feedback_answer_is_sent_only_after_confirmation()
        {
            var org = await PlantAsync("zz_test AA feedback plant");
            var other = await PlantAsync("zz_test AA feedback other");
            var admin = await MemberAsync(org, "zz_test_aa_fb", OrgRoles.OrgAdmin);
            var (mine, foreign) = await _app.WithContextAsync(async db =>
            {
                var w = new Wholesaler { WholesalerTitle = "zz_test AA wholesaler", WholesalerIsActive = true, CreatedAt = DateTime.Now };
                db.Wholesalers.Add(w);
                await db.SaveChangesAsync();
                ConsumerFeedback Feedback(int owner)
                {
                    var b = new FinalHoneyProduction
                    {
                        FinalHoneyProductionTitle = "zz_test AA batch", FinalHoneyProductionDate = DateTime.Today, FinalHoneyProductionTotalAmount = 10,
                        FinalHoneyProductionQR = Guid.NewGuid(), OwnerOrgId = owner, FinalHoneyProductionWholesalerId = w.WholesalerId
                    };
                    db.FinalHoneyProductions.Add(b);
                    var f = new ConsumerFeedback
                    {
                        Pseudonym = "zz-T" + owner % 1000, Batch = b, OrgId = owner, Category = ConsumerFeedbackCategory.TasteSmell,
                        Message = "zz_test lovely taste", Language = "en", CreatedAt = DateTime.UtcNow, Status = ConsumerFeedbackStatus.New
                    };
                    db.ConsumerFeedback.Add(f);
                    return f;
                }
                var a = Feedback(org);
                var b2 = Feedback(other);
                await db.SaveChangesAsync();
                return (a.FeedbackId, b2.FeedbackId);
            });

            // another organization's feedback: refused, nothing stored
            Script.Reset();
            Script.Enqueue(FakeStep.Call("propose_feedback_reply", $"{{\"feedback\":\"{foreign}\",\"answer\":\"Thank you\"}}"), FakeStep.Say("Not yours."));
            Assert.Null((await SendAsync(admin, "answer it"))["action"]);

            Script.Reset();
            Script.Enqueue(FakeStep.Call("propose_feedback_reply", $"{{\"feedback\":\"{mine}\",\"answer\":\"Thank you for your kind words.\"}}"), FakeStep.Say("Prepared."));
            var card = (await SendAsync(admin, "thank them"))["action"]!;
            Assert.Contains(card["fields"]!.AsArray(), f => f!["value"]!.GetValue<string>() == "Thank you for your kind words.");
            Assert.Null(await _app.WithContextAsync(db => db.ConsumerFeedback.Where(f => f.FeedbackId == mine).Select(f => f.Answer).FirstAsync()));

            var confirmed = (await DecideAsync(admin, card["actionId"]!.GetValue<string>(), "confirm")).Card!;
            Assert.Equal("confirmed", confirmed["state"]!.GetValue<string>());
            var saved = await _app.WithContextAsync(db => db.ConsumerFeedback.AsNoTracking().FirstAsync(f => f.FeedbackId == mine));
            Assert.Equal("Thank you for your kind words.", saved.Answer);
            Assert.Equal(ConsumerFeedbackStatus.Answered, saved.Status);
            Assert.Equal(1, await AuditAsync(card["actionId"]!.GetValue<string>()));
            Assert.Equal(1, await _app.WithContextAsync(db => db.AuditEntries.CountAsync(a => a.Entity == "ConsumerFeedback" && a.EntityKey == mine.ToString() && a.Action == "Answer")));
        }

        [Fact]
        public async Task Batch_status_finds_a_batch_by_title_and_signals_add_the_servers_part()
        {
            var org = await PlantAsync("zz_test AA title plant");
            var other = await PlantAsync("zz_test AA title other");
            var staff = await MemberAsync(org, "zz_test_aa_title", OrgRoles.Staff);
            await _app.WithContextAsync(async db =>
            {
                var w = new Wholesaler { WholesalerTitle = "zz_test AA title wholesaler", WholesalerIsActive = true, CreatedAt = DateTime.Now };
                db.Wholesalers.Add(w);
                await db.SaveChangesAsync();
                foreach (var (owner, title) in new[] { (org, "zz_test Kestane AA 1"), (org, "zz_test Kestane AA 2"), (org, "zz_test Ihlamur AA"), (other, "zz_test Lavanta AA") })
                    db.FinalHoneyProductions.Add(new FinalHoneyProduction
                    {
                        FinalHoneyProductionTitle = title, FinalHoneyProductionDate = DateTime.Today, FinalHoneyProductionTotalAmount = 10,
                        FinalHoneyProductionQR = Guid.NewGuid(), OwnerOrgId = owner, FinalHoneyProductionWholesalerId = w.WholesalerId
                    });
                return await db.SaveChangesAsync();
            });

            async Task<string> ResultAsync(string title)
            {
                Script.Reset();
                Script.Enqueue(FakeStep.Call("batch_status", new JsonObject { ["title"] = title }.ToJsonString()), FakeStep.Say("ok"));
                await SendAsync(staff, "status of " + title);
                return Script.Bodies[1];
            }
            var several = await ResultAsync("Kestane AA");
            Assert.Contains("several_batches", several);
            Assert.Contains("zz_test Kestane AA 2", several);
            var one = await ResultAsync("zz_test Ihlamur AA");
            Assert.DoesNotContain("several_batches", one);
            Assert.Contains("zz_test Ihlamur AA", one);
            // another organization's batch is not found by its title
            var foreign = await ResultAsync("Lavanta AA");
            Assert.Contains("No batch of your organization", foreign);
            Assert.DoesNotContain("several_batches", foreign);

            // open_page: the turn ends after its round and the server adds the checked link; not_in_records: the server's sentence
            Script.Reset();
            Script.Enqueue(FakeStep.Call("open_page", "{\"page\":\"MyWork\"}"), FakeStep.Say("never asked"));
            var navigate = await SendAsync(staff, "approve it for me");
            Assert.Single(Script.Bodies);
            List<string> Links(JsonNode reply) => reply["blocks"]!.AsArray().SelectMany(b => b!["items"]!.AsArray()).SelectMany(i => i!.AsArray())
                .Where(x => x!["t"]!.GetValue<string>() == "link").Select(x => x!["href"]!.GetValue<string>()).ToList();
            Assert.Equal(new[] { "/MyWork/Index" }, Links(navigate));
            // no page that matches: no link at all (never the last record looked up, never a default page), and the turn goes on
            Script.Reset();
            Script.Enqueue(FakeStep.Call("batch_status", new JsonObject { ["title"] = "zz_test Ihlamur AA" }.ToJsonString()), FakeStep.Call("open_page", "{}"),
                FakeStep.Say("There is no page for this."));
            var none = await SendAsync(staff, "start the thing");
            Assert.Equal(3, Script.Bodies.Count);
            Assert.Contains("No page or record was given", Script.Bodies[2]);
            Assert.Empty(Links(none));
            // a page the member cannot open is refused
            Script.Reset();
            Script.Enqueue(FakeStep.Call("open_page", "{\"page\":\"Compliance\"}"), FakeStep.Say("ok"));
            var closed = await SendAsync(staff, "open compliance");
            Assert.Contains("not one the member can open", Script.Bodies[1]);
            Assert.Empty(Links(closed));
            Script.Reset();
            Script.Enqueue(FakeStep.Call("not_in_records", "{\"topic\":\"legal\"}"));
            var outside = await SendAsync(staff, "what is the fine for a wrong label?");
            Assert.Equal("This is not in the platform's records.", outside["blocks"]![0]!["items"]![0]![0]!["v"]!.GetValue<string>());
        }
    }
}
