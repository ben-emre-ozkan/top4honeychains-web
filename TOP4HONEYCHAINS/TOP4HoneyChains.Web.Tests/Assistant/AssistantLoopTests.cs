using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using TOP4HoneyChains.Web.Services.Assistant;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using TOP4HoneyChains.Web.Services.Assistant.Tools;
using Xunit;

namespace TOP4HoneyChains.Web.Tests.Assistant
{
    // Brief section 3: the loop with the Fake model (no network)
    public class AssistantLoopTests
    {
        private sealed class StubRunner : IToolRunner
        {
            public readonly ConcurrentQueue<string> Calls = new();
            public int Running;
            public int MaxParallel;
            public Func<ToolUseBlock, ToolOutcome>? Answer;

            public async Task<ToolOutcome> RunAsync(ToolUseBlock call, CancellationToken ct)
            {
                var now = Interlocked.Increment(ref Running);
                lock (this)
                    MaxParallel = Math.Max(MaxParallel, now);
                await Task.Delay(50, ct);
                Interlocked.Decrement(ref Running);
                Calls.Enqueue(call.Name);
                return Answer?.Invoke(call) ?? new ToolOutcome(call.Name, ToolKind.Read, "{\"ok\":true}", false, ToolOutcomes.Ok, 50);
            }
        }

        private sealed class ThrowingModel : IAssistantModel
        {
            private readonly Exception _e;
            public ThrowingModel(Exception e) => _e = e;
            public string Provider => "Test";
            public string? Model => "test";
            public Task<ModelResponse> CompleteAsync(ModelRequest request, IRequestGate gate, CancellationToken ct) => throw _e;
        }

        private sealed class SlowModel : IAssistantModel
        {
            public string Provider => "Test";
            public string? Model => "test";
            public async Task<ModelResponse> CompleteAsync(ModelRequest request, IRequestGate gate, CancellationToken ct)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                throw new InvalidOperationException();
            }
        }

        private static readonly ToolDefinition[] Tools =
        {
            new("my_work", "d", Args.Schema()), new("lot_status", "d", Args.Schema()), new("propose_batch", "d", Args.Schema())
        };

        private static readonly Dictionary<string, ToolKind> Kinds = new()
        {
            ["my_work"] = ToolKind.Read, ["lot_status"] = ToolKind.Read, ["propose_batch"] = ToolKind.Propose
        };

        private static (AssistantLoop Loop, FakeScript Script, StubRunner Runner) Make(AssistantOptions? options = null, IRequestGate? gate = null)
        {
            var script = new FakeScript();
            var runner = new StubRunner();
            return (new AssistantLoop(new FakeAssistantModel(script), gate ?? OpenGate.Instance, runner, options ?? new AssistantOptions()), script, runner);
        }

        private static List<ModelMessage> History(string text = "Bekleyen işlerim neler?") => new() { ModelMessage.UserText(text) };

        private static bool AllowTools(string body) => JsonNode.Parse(body)!["allow_tools"]!.GetValue<bool>();

        [Fact]
        public async Task A_tool_call_then_an_answer()
        {
            var (loop, script, runner) = Make();
            script.Enqueue(FakeStep.Call("my_work"), FakeStep.Say("Two items wait for you."));
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(TurnOutcomes.Ok, r.Outcome);
            Assert.Equal("Two items wait for you.", r.Text);
            Assert.Equal(2, r.Rounds);
            Assert.Equal(new[] { "my_work" }, runner.Calls);
            // assistant with the call, the tool result, the final answer
            Assert.Equal(3, r.NewMessages.Count);
            Assert.IsType<ToolResultBlock>(r.NewMessages[1].Blocks.Single());
            Assert.True(r.InputTokens > 0);
            // the second request carries the tool result
            Assert.Contains("tool_result", script.Bodies[1]);
            Assert.DoesNotContain("tool_result", script.Bodies[0]);
        }

        [Fact]
        public async Task Read_tools_of_one_round_run_in_parallel()
        {
            var (loop, script, runner) = Make();
            script.Enqueue(FakeStep.CallAll(("my_work", "{}"), ("lot_status", "{\"lot_id\":1}"), ("lot_status", "{\"lot_id\":2}")), FakeStep.Say("done"));
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(3, runner.Calls.Count);
            Assert.True(runner.MaxParallel > 1);
            // results keep the order of the calls
            var results = r.NewMessages[1].Blocks.OfType<ToolResultBlock>().Select(b => b.ToolUseId).ToList();
            var calls = r.NewMessages[0].Blocks.OfType<ToolUseBlock>().Select(b => b.Id).ToList();
            Assert.Equal(calls, results);
        }

        [Fact]
        public async Task The_last_allowed_round_goes_without_tools()
        {
            var (loop, script, runner) = Make(new AssistantOptions { MaxRounds = 3 });
            for (var i = 0; i < 10; i++)
                script.Enqueue(FakeStep.Call("my_work"));
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(3, r.Rounds);
            Assert.Equal(3, script.Bodies.Count);
            Assert.Equal(new[] { true, true, false }, script.Bodies.Select(AllowTools));
            Assert.Equal(2, runner.Calls.Count);
            Assert.Equal(TurnOutcomes.Rounds, r.Outcome);
        }

        [Fact]
        public async Task Default_is_at_most_eight_rounds()
        {
            var (loop, script, _) = Make();
            for (var i = 0; i < 20; i++)
                script.Enqueue(FakeStep.Call("my_work"));
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(8, r.Rounds);
            Assert.Equal(8, script.Bodies.Count);
        }

        [Fact]
        public async Task A_stored_action_ends_the_turn_without_another_model_call()
        {
            var (loop, script, runner) = Make();
            runner.Answer = c => new ToolOutcome(c.Name, ToolKind.Propose, "{\"action\":\"stored\"}", false, ToolOutcomes.Ok, 1, StoredAction: true);
            script.Enqueue(FakeStep.Call("propose_batch"), FakeStep.Call("propose_batch"), FakeStep.Say("Please check the card."));
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Single(script.Bodies);
            Assert.Single(runner.Calls);
            Assert.Equal(1, r.Rounds);
            Assert.Equal(TurnOutcomes.Ok, r.Outcome);
        }

        [Fact]
        public async Task A_turn_ending_signal_ends_the_turn_and_a_read_round_does_not()
        {
            var (loop, script, runner) = Make();
            runner.Answer = c => c.Name == "open_page"
                ? new ToolOutcome(c.Name, ToolKind.Read, "{}", false, ToolOutcomes.Ok, 1, End: new TurnEnd(TurnEnd.Navigate, new RouteRef("page", "MyWork"), new { }))
                : new ToolOutcome(c.Name, ToolKind.Read, "{}", false, ToolOutcomes.Ok, 1);
            script.Enqueue(FakeStep.Call("open_page"), FakeStep.Say("never asked"));
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Single(script.Bodies);
            Assert.Equal(1, r.Rounds);
            Assert.Equal(TurnOutcomes.Ok, r.Outcome);
            Assert.Contains(r.Tools, t => t.Outcome.End?.Kind == TurnEnd.Navigate);
        }

        [Fact]
        public async Task A_signal_after_a_round_with_data_lets_the_model_word_that_data()
        {
            var (loop, script, runner) = Make();
            runner.Answer = c => c.Name == "open_page"
                ? new ToolOutcome(c.Name, ToolKind.Read, "{}", false, ToolOutcomes.Ok, 1, End: new TurnEnd(TurnEnd.Navigate, new RouteRef("page", "MyWork"), new { }))
                : new ToolOutcome(c.Name, ToolKind.Read, "{}", false, ToolOutcomes.Ok, 1);
            script.Enqueue(FakeStep.Call("my_work"), FakeStep.Call("open_page"), FakeStep.Say("The steps are these."));
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(3, script.Bodies.Count);
            Assert.Equal("The steps are these.", r.Text);
        }

        [Fact]
        public async Task A_signal_next_to_another_tool_lets_the_model_word_that_tools_result()
        {
            var (loop, script, runner) = Make();
            runner.Answer = c => c.Name == "open_page"
                ? new ToolOutcome(c.Name, ToolKind.Read, "{}", false, ToolOutcomes.Ok, 1, End: new TurnEnd(TurnEnd.Navigate, new RouteRef("page", "MyWork"), new { }))
                : new ToolOutcome(c.Name, ToolKind.Read, "{}", false, ToolOutcomes.Ok, 1);
            script.Enqueue(FakeStep.CallAll(("my_work", "{}"), ("open_page", "{}")), FakeStep.Say("Here are the steps."));
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(2, script.Bodies.Count);
            Assert.Equal("Here are the steps.", r.Text);
            Assert.Contains(r.Tools, t => t.Outcome.End?.Kind == TurnEnd.Navigate);
        }

        [Fact]
        public async Task The_gate_blocks_before_anything_is_sent()
        {
            var scope = new ScopeDirectory(ScopeDirectoryBuilder.BeekeeperEntries("bk-1", "İsmail", "Yazıcı", null, null, Array.Empty<string>()), new[] { EntityTypes.Beekeeper });
            var (loop, script, _) = Make(gate: new AliasVault(scope));
            var r = await loop.RunAsync("system", History("İsmail Yazıcı nerede?"), Tools, Kinds, CancellationToken.None);
            Assert.Equal(TurnOutcomes.Blocked, r.Outcome);
            Assert.Empty(script.Bodies);
            Assert.NotNull(r.GateHits);
            Assert.True(r.Failed);
        }

        [Fact]
        public async Task A_tool_result_with_a_real_value_is_blocked_too()
        {
            var scope = new ScopeDirectory(ScopeDirectoryBuilder.BeekeeperEntries("bk-1", "İsmail", "Yazıcı", null, null, Array.Empty<string>()), new[] { EntityTypes.Beekeeper });
            var (loop, script, runner) = Make(gate: new AliasVault(scope));
            runner.Answer = c => new ToolOutcome(c.Name, ToolKind.Read, "{\"name\":\"İsmail Yazıcı\"}", false, ToolOutcomes.Ok, 1);
            script.Enqueue(FakeStep.Call("my_work"), FakeStep.Say("never"));
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(TurnOutcomes.Blocked, r.Outcome);
            Assert.Single(script.Bodies);
        }

        [Fact]
        public async Task The_turn_has_a_time_budget()
        {
            var loop = new AssistantLoop(new SlowModel(), OpenGate.Instance, new StubRunner(), new AssistantOptions { TurnSeconds = 1 });
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(TurnOutcomes.Timeout, r.Outcome);
            Assert.True(r.DurationMs < 10_000);
        }

        [Fact]
        public async Task A_provider_failure_is_an_outcome_not_an_exception()
        {
            var loop = new AssistantLoop(new ThrowingModel(new AssistantProviderException(500, "server_error")), OpenGate.Instance, new StubRunner(), new AssistantOptions());
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(TurnOutcomes.ProviderError, r.Outcome);
            Assert.True(r.Failed);
        }

        [Fact]
        public async Task A_refusal_is_reported()
        {
            var (loop, script, _) = Make();
            script.Enqueue(FakeStep.Refuse());
            var r = await loop.RunAsync("system", History(), Tools, Kinds, CancellationToken.None);
            Assert.Equal(TurnOutcomes.Refusal, r.Outcome);
        }

        [Fact]
        public async Task Without_tools_no_call_is_run()
        {
            var (loop, script, runner) = Make();
            script.Enqueue(FakeStep.Call("my_work"));
            var r = await loop.RunAsync("system", History(), Array.Empty<ToolDefinition>(), Kinds, CancellationToken.None);
            Assert.Empty(runner.Calls);
            Assert.Equal(1, r.Rounds);
            Assert.False(AllowTools(script.Bodies[0]));
        }

        [Fact]
        public void History_starts_at_a_user_text_message()
        {
            var call = new ToolUseBlock("c1", "my_work", JsonDocument.Parse("{}").RootElement);
            var messages = new List<ModelMessage>
            {
                new(Roles.User, new ContentBlock[] { new ToolResultBlock("c0", "{}", false) }),
                new(Roles.Assistant, new ContentBlock[] { new TextBlock("x") }),
                ModelMessage.UserText("first"),
                new(Roles.Assistant, new ContentBlock[] { call }),
                new(Roles.User, new ContentBlock[] { new ToolResultBlock("c1", "{}", false) })
            };
            var trimmed = AssistantService.Trim(messages);
            Assert.Equal(3, trimmed.Count);
            Assert.Equal("first", trimmed[0].Text);
        }

        [Fact]
        public void Stored_messages_round_trip()
        {
            var call = new ToolUseBlock("c1", "lot_status", JsonDocument.Parse("{\"lot_id\":5}").RootElement);
            var m = new ModelMessage(Roles.Assistant, new ContentBlock[] { new TextBlock("⟦P1⟧"), call }, "{\"raw\":1}", "OpenAICompatible");
            var row = new AssistantMessage { Role = m.Role, Content = AssistantService.Serialize(m), Provider = m.Provider };
            var back = AssistantService.Deserialize(row)!;
            Assert.Equal("⟦P1⟧", back.Text);
            Assert.Equal(5, back.Blocks.OfType<ToolUseBlock>().Single().Input.GetProperty("lot_id").GetInt32());
            Assert.Equal("{\"raw\":1}", back.ProviderBlocks);
            Assert.Equal(MessageKinds.Tools, AssistantService.KindOf(back));
        }
    }
}
