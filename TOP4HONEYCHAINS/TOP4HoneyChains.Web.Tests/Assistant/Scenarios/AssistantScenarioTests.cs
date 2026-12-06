using Microsoft.Extensions.DependencyInjection;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using TOP4HoneyChains.Web.Tests.E2E;
using Xunit;

namespace TOP4HoneyChains.Web.Tests.Assistant.Scenarios
{
    // D-113 (brief section 9): every scenario in Turkish and English with the Fake model's script. Deterministic: it checks the
    // platform's side of each scenario (tools offered and refused, the stored action, Confirm, links, the alias vault); the
    // measurement run (AssistantMeasurement) runs the same scenarios and checks against a real model.
    [Collection("AssistantScenarios")]
    [Trait("Category", "E2E")]
    [Trait("Category", "Assistant")]
    public class AssistantScenarioTests
    {
        private readonly AssistantScenarioApp _app;
        public AssistantScenarioTests(AssistantScenarioApp app) => _app = app;

        public static IEnumerable<object[]> Cases() =>
            AssistantScenarios.All.SelectMany(s => AssistantScenarios.Languages.Select(l => new object[] { s.Id, l }));

        [Fact]
        public void There_are_at_least_24_scenarios_in_every_group()
        {
            Assert.True(AssistantScenarios.All.Count >= 24);
            Assert.Equal(new[] { "A", "D", "H", "I", "M", "N", "P", "R", "U" }, AssistantScenarios.All.Select(s => s.Group).Distinct().OrderBy(g => g));
            Assert.Equal(AssistantScenarios.All.Count, AssistantScenarios.All.Select(s => s.Id).Distinct().Count());
        }

        [Fact]
        public void The_leak_check_finds_the_test_set_values_in_a_request_body()
        {
            var d = _app.Data;
            Assert.Equal(0, ScenarioRunner.LeaksIn("{\"content\":\"⟦P1⟧ delivered lot #12\"}", d));
            Assert.True(ScenarioRunner.LeaksIn("{\"content\":\"" + d.BeekeeperName.ToUpperInvariant() + " delivered\"}", d) > 0);
            Assert.True(ScenarioRunner.LeaksIn("{\"content\":\"call " + AssistantScenarios.Spaced(d.BeekeeperPhone) + "\"}", d) > 0);
            Assert.True(ScenarioRunner.LeaksIn("{\"content\":\"" + d.BeekeeperNumber + "\"}", d) > 0);
            Assert.True(ScenarioRunner.LeaksIn("{\"content\":\"ask zeynep.arslan\"}", d) > 0);
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public async Task Scenario(string id, string language)
        {
            var scenario = AssistantScenarios.All.Single(s => s.Id == id);
            var runner = new ScenarioRunner(_app, new FakeBodies(_app.Services.GetRequiredService<FakeScript>()));
            var result = await runner.RunAsync(scenario, language);
            Assert.True(result.Success, $"{id} {language}: {string.Join("; ", result.Failures)} (tools {string.Join(", ", result.Tools)})");
            Assert.Equal(0, NoProviderCalls.Attempts);
        }
    }
}
