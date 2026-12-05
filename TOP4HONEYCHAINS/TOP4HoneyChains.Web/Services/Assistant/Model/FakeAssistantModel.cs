using System.Text.Json;
using System.Text.Json.Nodes;

namespace TOP4HoneyChains.Web.Services.Assistant.Model
{
    // One scripted answer of the fake model: a text, or tool calls (name and JSON arguments)
    public sealed record FakeStep(string? Text, IReadOnlyList<(string Name, string Arguments)> Calls, StopKind Stop = StopKind.EndTurn)
    {
        public static FakeStep Say(string text) => new(text, Array.Empty<(string, string)>());
        public static FakeStep Call(string name, string arguments = "{}") => new(null, new[] { (name, arguments) }, StopKind.ToolUse);
        public static FakeStep CallAll(params (string Name, string Arguments)[] calls) => new(null, calls, StopKind.ToolUse);
        public static FakeStep Refuse() => new(null, Array.Empty<(string, string)>(), StopKind.Refusal);
    }

    // The script the fake model replays, and every request body it was given (tests check them: tools offered, no real values)
    public sealed class FakeScript
    {
        private readonly object _lock = new();
        private readonly Queue<FakeStep> _steps = new();
        private readonly List<string> _bodies = new();

        public const string Unscripted = "This is the test assistant (Fake provider); it has no script for this message.";

        public void Enqueue(params FakeStep[] steps)
        {
            lock (_lock)
                foreach (var s in steps)
                    _steps.Enqueue(s);
        }

        public void Reset()
        {
            lock (_lock)
            {
                _steps.Clear();
                _bodies.Clear();
            }
        }

        public IReadOnlyList<string> Bodies
        {
            get { lock (_lock) return _bodies.ToList(); }
        }

        internal FakeStep Next(string body)
        {
            lock (_lock)
            {
                _bodies.Add(body);
                return _steps.Count > 0 ? _steps.Dequeue() : FakeStep.Say(Unscripted);
            }
        }
    }

    // The default provider (brief section 3): no network; the loop, the tools and the alias vault run as with a real provider,
    // including the last gate on the serialized request
    public class FakeAssistantModel : AssistantModelBase
    {
        private readonly FakeScript _script;
        private int _ids;

        public FakeAssistantModel(FakeScript script) => _script = script;

        public override string Provider => AssistantProviders.Fake;
        public override string? Model => "fake";

        public override string Serialize(ModelRequest request)
        {
            var body = new JsonObject
            {
                ["system"] = request.System,
                ["max_tokens"] = request.MaxOutputTokens,
                ["allow_tools"] = request.AllowTools,
                ["tools"] = new JsonArray(request.Tools.Select(t => (JsonNode)new JsonObject
                {
                    ["name"] = t.Name, ["description"] = t.Description, ["input_schema"] = t.InputSchema.DeepClone()
                }).ToArray()),
                ["messages"] = JsonSerializer.SerializeToNode(request.Messages.Select(m => new { m.Role, m.Blocks }), Json)
            };
            return body.ToJsonString(Json);
        }

        protected override Task<ModelResponse> SendAsync(string body, CancellationToken ct)
        {
            var step = _script.Next(body);
            var calls = step.Calls.Select(c => new ToolUseBlock("fake_" + Interlocked.Increment(ref _ids), c.Name,
                JsonDocument.Parse(c.Arguments).RootElement.Clone())).ToList();
            var stop = calls.Count > 0 ? StopKind.ToolUse : step.Stop;
            // token counts: a stable estimate (characters / 4), so budgets and the usage log can be tested
            return Task.FromResult(new ModelResponse(step.Text ?? "", calls, stop, body.Length / 4, (step.Text?.Length ?? 0) / 4 + calls.Count * 10, null, Model));
        }
    }
}
