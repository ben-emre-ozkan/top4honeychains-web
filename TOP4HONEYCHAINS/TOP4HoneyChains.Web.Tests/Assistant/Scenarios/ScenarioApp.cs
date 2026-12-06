using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TOP4HoneyChains.Web.Models.Entities;
using TOP4HoneyChains.Web.Services.OrgModel.TestSet;
using TOP4HoneyChains.Web.Tests.E2E;
using Xunit;

namespace TOP4HoneyChains.Web.Tests.Assistant.Scenarios
{
    // What the scenarios refer to: the test set's records (ids looked up after create-test-set) and the personal values that must
    // never reach a provider (the leak list). Nothing here is printed.
    public sealed class ScenarioData
    {
        public int AssociationId { get; init; }
        public int ShopId { get; init; }
        public int AssociationMembers { get; init; }
        public int BatchId { get; init; }
        public string BatchTitle { get; init; } = "";
        public int LabLot { get; init; }
        public int ApiaryId { get; init; }
        public int HoneyTypeId { get; init; }
        // the lot's honey type as stored (English) and as the Turkish interface shows it
        public string HoneyTypeBase { get; init; } = "";
        public string HoneyTypeTr { get; init; } = "";
        public int PeriodId { get; init; }
        public string BeekeeperName { get; init; } = "";
        public string BeekeeperNumber { get; init; } = "";
        public string BeekeeperPhone { get; init; } = "";
        public string Pseudonym { get; init; } = "";
        public IReadOnlyList<string> PersonalValues { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Phones { get; init; } = Array.Empty<string>();
    }

    // D-113 (brief section 9): the scenario suite's fixture. A new database from db/install and every migration (038 included), the
    // live test set made by create-test-set (as on the server), and the assistant switched on for everyone (Audience All). The
    // generated passwords stay in memory; the command's output folder is deleted at once.
    public class AssistantScenarioApp : TestSetApp
    {
        public static readonly string ScenarioDatabase = Database + "_AssistantScenarios";
        protected override string DatabaseName => ScenarioDatabase;

        private readonly Dictionary<string, string> _passwords = new();
        private readonly ConcurrentDictionary<(string, string), UserClient> _clients = new();
        public ScenarioData Data { get; private set; } = new();

        // the measurement run builds the same fixture, only when it runs
        protected virtual bool Build => true;

        protected override void AddSettings(Dictionary<string, string?> settings)
        {
            base.AddSettings(settings);
            settings["Features:Assistant"] = "true";
            settings["Assistant:Provider"] = "Fake";
            settings["Assistant:Audience"] = "All";
            settings["Assistant:AllowedDatabases"] = ScenarioDatabase;
            settings["Assistant:MessagesPer5Minutes"] = "100000";
            settings["Assistant:MessagesPerDay"] = "100000";
            settings["Assistant:DailyTokensPerOrg"] = "1000000000";
        }

        public override async Task InitializeAsync()
        {
            if (!Build)
                return;
            await base.InitializeAsync();
            var out_ = Path.Combine(Path.GetTempPath(), "t4h-scenarios-out-" + Guid.NewGuid().ToString("N"));
            try
            {
                var output = new StringWriter();
                var exit = await TestSetCommand.RunAsync(new[] { TestSetCommand.CreateName, "--out", out_, "--sets", "1" }, output, contentRoot: SiteFolder);
                if (exit != 0)
                    throw new InvalidOperationException("create-test-set failed with exit code " + exit);
                foreach (var line in File.ReadAllLines(Path.Combine(out_, TestSetFiles.LoginsCsv)).Skip(1))
                {
                    var cells = line.Split(',');
                    _passwords[cells[0]] = cells[1];
                }
            }
            finally
            {
                try { Directory.Delete(out_, true); } catch (IOException) { }
            }
            await AddMigrationAsync();
            Data = await LoadAsync();
        }

        // 038 is in db/migrations, so the base already applied it; kept for a branch where it is not
        private async Task AddMigrationAsync()
        {
            await using var conn = new SqlConnection(ConnectionString);
            await conn.OpenAsync();
            await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID('dbo.AssistantPendingActions') IS NULL THEN 0 ELSE 1 END", conn);
            if ((int)(await cmd.ExecuteScalarAsync())! == 0)
                await Demo.DemoReference.RunScriptAsync(ConnectionString, await File.ReadAllTextAsync(Demo.DemoReference.RepoFile("db", "migrations", "038_assistant.sql")));
        }

        private Task<ScenarioData> LoadAsync() => WithContextAsync(async db =>
        {
            async Task<int> OrgOf(string user)
            {
                var id = await db.Database.SqlQueryRaw<string>("SELECT Id AS Value FROM dbo.AspNetUsers WHERE UserName = {0}", user).FirstAsync();
                return await db.Memberships.Where(m => m.UserId == id).Select(m => m.OrgId).FirstAsync();
            }
            var association = await OrgOf("zeynep.arslan");
            var shop = await OrgOf("gizem.polat");
            var batch = await db.FinalHoneyProductions.AsNoTracking().Where(f => f.OwnerOrgId == association).OrderBy(f => f.FinalHoneyProductionId).FirstAsync();
            var labLot = await db.RawHoneyProductions.Where(r => r.OwnerOrgId == association).OrderBy(r => r.RawHoneyProductionId).Select(r => r.RawHoneyProductionId).FirstAsync();
            var bk = await db.Beekeepers.AsNoTracking().FirstAsync(b => b.BeekeeperBusinessNumber == "TR-BEE-TEST-000001");
            var apiary = await db.Apiaries.Where(a => a.ApiaryBeekeeperId == bk.BeekeeperId).OrderBy(a => a.ApiaryId).Select(a => a.ApiaryId).FirstAsync();
            var lot = await db.RawHoneyProductions.AsNoTracking().FirstAsync(r => r.RawHoneyProductionId == labLot);
            var pseudonym = await db.ConsumerAccounts.Select(c => c.Pseudonym).FirstAsync();
            var honeyBase = await db.HoneyTypes.Where(h => h.HoneyTypeId == lot.RawHoneyProductionHoneyType).Select(h => h.HoneyTypeTitle).FirstAsync();
            var honeyKey = lot.RawHoneyProductionHoneyType!.Value.ToString(CultureInfo.InvariantCulture);
            var honeyTr = await db.ReferenceTranslations.Where(t => t.Entity == "HoneyType" && t.EntityKey == honeyKey && t.Field == "Title" && t.Culture == "tr")
                .Select(t => t.Value).FirstOrDefaultAsync() ?? honeyBase;
            var members = await db.Memberships.Where(m => m.OrgId == association && m.Status == MembershipStatus.Active).Select(m => m.UserId).Distinct().CountAsync();

            // the leak list: every personal value the platform holds in this database (beekeepers' names, numbers and phones, user
            // names, e-mails and phones, consumer pseudonyms)
            var values = new List<string>();
            var phones = new List<string>();
            foreach (var b in await db.Beekeepers.AsNoTracking().ToListAsync())
            {
                values.Add($"{b.BeekeeperFirstName} {b.BeekeeperLastName}");
                if (!string.IsNullOrEmpty(b.BeekeeperBusinessNumber)) values.Add(b.BeekeeperBusinessNumber);
                if (!string.IsNullOrEmpty(b.BeekeeperPhoneNumber)) phones.Add(b.BeekeeperPhoneNumber);
            }
            values.AddRange(await db.BeekeeperRegistry.Select(r => r.RegistryNumber).ToListAsync());
            values.AddRange(await db.ConsumerAccounts.Select(c => c.Pseudonym).ToListAsync());
            await using (var conn = new SqlConnection(ConnectionString))
            {
                await conn.OpenAsync();
                await using var cmd = new SqlCommand("SELECT UserName, Email, PhoneNumber FROM dbo.AspNetUsers", conn);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    values.Add(r.GetString(0));
                    if (!r.IsDBNull(1)) values.Add(r.GetString(1));
                    if (!r.IsDBNull(2)) phones.Add(r.GetString(2));
                }
            }
            // (the cast's full names of members and consumers are not stored by the platform, so no gate can know them; not listed)

            return new ScenarioData
            {
                AssociationId = association, ShopId = shop, AssociationMembers = members, BatchId = batch.FinalHoneyProductionId, BatchTitle = batch.FinalHoneyProductionTitle!, LabLot = labLot,
                ApiaryId = apiary, HoneyTypeId = lot.RawHoneyProductionHoneyType!.Value, PeriodId = lot.RawHoneyProductionPeriodId!.Value,
                HoneyTypeBase = honeyBase ?? "", HoneyTypeTr = honeyTr ?? "",
                BeekeeperName = $"{bk.BeekeeperFirstName} {bk.BeekeeperLastName}", BeekeeperNumber = bk.BeekeeperBusinessNumber!, BeekeeperPhone = bk.BeekeeperPhoneNumber ?? "",
                Pseudonym = pseudonym, PersonalValues = values.Where(v => v.Length >= 4).Distinct().ToList(), Phones = phones.Distinct().ToList()
            };
        });

        // ---------------------------------------------------------------- per run

        // a signed-in member of the test set, in the language of the messages
        public async Task<UserClient> ClientAsync(string user, string language)
        {
            if (_clients.TryGetValue((user, language), out var client))
                return client;
            var (signedIn, response) = await UserClient.SignInAsync(this, user, _passwords[user]);
            if (response.StatusCode != System.Net.HttpStatusCode.Redirect || (response.Headers.Location?.ToString() ?? "").Contains("/Account/Login"))
                throw new InvalidOperationException($"sign-in of {user} failed: {(int)response.StatusCode}");
            await signedIn.ChooseLanguageAsync(language);
            return _clients[(user, language)] = signedIn;
        }

        // a lot of the association, ready for a batch (every lot CCP done and approved), 42.5 kg, from the test set's beekeeper
        public Task<int> NewLotAsync() => WithContextAsync(async db =>
        {
            var lot = new RawHoneyProduction
            {
                RawHoneyProductionApiaryId = Data.ApiaryId, RawHoneyProductionAmount = 42.5m, RawHoneyProductionDate = DateOnly.FromDateTime(DateTime.Today.AddDays(-3)),
                OwnerOrgId = Data.AssociationId, RawHoneyProductionHoneyType = Data.HoneyTypeId, RawHoneyProductionPeriodId = Data.PeriodId, OriginCountry = "TR"
            };
            db.RawHoneyProductions.Add(lot);
            await db.SaveChangesAsync();
            foreach (var ccp in await db.CriticalControlPoints.Where(c => c.AppliesTo == CcpAppliesTo.RawLot).Select(c => c.Id).ToListAsync())
                db.RawHoneyCCPAssignments.Add(new RawHoneyCCPAssignment
                {
                    RawHoneyProductionId = lot.RawHoneyProductionId, RawHoneyCCPAssignmentCCP = ccp, RawHoneyCCPAssignmentStatus = AssignmentStatusIds.Completed,
                    RawHoneyCCPAssignmentStartDate = DateTime.Now, ApprovedAt = DateTime.Now, ApprovedByUserId = "zz_test_scenario_seed"
                });
            await db.SaveChangesAsync();
            return lot.RawHoneyProductionId;
        });

        public Task<int> NewFeedbackAsync(string message) => WithContextAsync(async db =>
        {
            var f = new ConsumerFeedback
            {
                Pseudonym = Data.Pseudonym, FinalHoneyProductionId = Data.BatchId, OrgId = Data.AssociationId, Category = ConsumerFeedbackCategory.TasteSmell,
                Message = message, Language = "tr", CreatedAt = DateTime.UtcNow, Status = ConsumerFeedbackStatus.New
            };
            db.ConsumerFeedback.Add(f);
            await db.SaveChangesAsync();
            return f.FeedbackId;
        });
    }

    [CollectionDefinition("AssistantScenarios")]
    public class AssistantScenarioCollection : ICollectionFixture<AssistantScenarioApp> { }
}
