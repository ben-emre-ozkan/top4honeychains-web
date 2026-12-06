using System.Diagnostics;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using TOP4HoneyChains.Web.Services.Assistant.Tools;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    public static class TurnOutcomes
    {
        public const string Ok = "ok";
        public const string Refusal = "refusal";
        public const string MaxTokens = "max_tokens";
        public const string Rounds = "rounds_exhausted";
        public const string Timeout = "timeout";
        public const string ProviderError = "provider_error";
        public const string Blocked = "blocked";
        public const string Budget = "budget";
        public const string RateLimited = "rate_limited";
    }

    public sealed record TurnResult(
        string Text, string Outcome, IReadOnlyList<ModelMessage> NewMessages, IReadOnlyList<(ToolUseBlock Call, ToolOutcome Outcome)> Tools,
        int Rounds, int InputTokens, int OutputTokens, int DurationMs, string? ModelName, IReadOnlyList<GateHit>? GateHits = null, int? ProviderStatus = null)
    {
        public bool Failed => Outcome is TurnOutcomes.Timeout or TurnOutcomes.ProviderError or TurnOutcomes.Blocked;
    }

    // The loop (brief section 3): at most MaxRounds model calls; the last allowed call goes without tools; a stored action or a
    // round of turn-ending tool signals only ends the turn after that round (no extra model call); read tools of one round run in parallel, propose tools one after the other; the whole turn has TurnSeconds.
    // Every request passes the gate (the alias vault's last gate) inside the model layer before it is sent.
    public class AssistantLoop
    {
        private readonly IAssistantModel _model;
        private readonly IRequestGate _gate;
        private readonly IToolRunner _runner;
        private readonly AssistantOptions _options;

        public AssistantLoop(IAssistantModel model, IRequestGate gate, IToolRunner runner, AssistantOptions options)
        {
            _model = model;
            _gate = gate;
            _runner = runner;
            _options = options;
        }

        public async Task<TurnResult> RunAsync(string system, IReadOnlyList<ModelMessage> history, IReadOnlyList<ToolDefinition> tools,
            IReadOnlyDictionary<string, ToolKind> kinds, CancellationToken ct)
        {
            var watch = Stopwatch.StartNew();
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TurnSeconds)));

            var messages = history.ToList();
            var added = new List<ModelMessage>();
            var called = new List<(ToolUseBlock Call, ToolOutcome Outcome)>();
            int tokensIn = 0, tokensOut = 0, rounds = 0;
            string? modelName = null;
            var actionStored = false;
            var maxRounds = Math.Max(1, _options.MaxRounds);

            TurnResult Result(string text, string outcome, IReadOnlyList<GateHit>? hits = null, int? status = null) =>
                new(text, outcome, added, called, rounds, tokensIn, tokensOut, (int)watch.ElapsedMilliseconds, modelName ?? _model.Model, hits, status);

            try
            {
                while (true)
                {
                    rounds++;
                    var allowTools = tools.Count > 0 && !actionStored && rounds < maxRounds;
                    var response = await _model.CompleteAsync(
                        new ModelRequest(system, messages, tools, _options.MaxOutputTokens, allowTools), _gate, budget.Token);
                    tokensIn += response.InputTokens;
                    tokensOut += response.OutputTokens;
                    modelName ??= response.ModelName;

                    var calls = allowTools ? response.ToolCalls : Array.Empty<ToolUseBlock>();
                    if (calls.Count == 0)
                    {
                        var final = new ModelMessage(Roles.Assistant, new ContentBlock[] { new TextBlock(response.Text) });
                        added.Add(final);
                        var outcome = response.Stop switch
                        {
                            StopKind.Refusal => TurnOutcomes.Refusal,
                            StopKind.MaxTokens => TurnOutcomes.MaxTokens,
                            _ when response.ToolCalls.Count > 0 && rounds >= maxRounds => TurnOutcomes.Rounds,
                            _ => TurnOutcomes.Ok
                        };
                        return Result(response.Text, outcome);
                    }

                    var blocks = new List<ContentBlock>();
                    if (!string.IsNullOrEmpty(response.Text))
                        blocks.Add(new TextBlock(response.Text));
                    blocks.AddRange(calls);
                    var assistant = new ModelMessage(Roles.Assistant, blocks, response.ProviderBlocks, _model.Provider);
                    messages.Add(assistant);
                    added.Add(assistant);

                    var outcomes = await RunToolsAsync(calls, kinds, budget.Token);
                    var results = new List<ContentBlock>();
                    foreach (var (call, outcome) in calls.Zip(outcomes))
                    {
                        called.Add((call, outcome));
                        results.Add(new ToolResultBlock(call.Id, outcome.Content, outcome.IsError));
                        actionStored |= outcome.StoredAction;
                    }
                    var toolMessage = new ModelMessage(Roles.User, results);
                    messages.Add(toolMessage);
                    added.Add(toolMessage);

                    // a stored action (its card speaks for itself) or a turn-ending signal (the server adds the page link or the
                    // "not in the records" sentence): no further model call; the reply is the text of this response plus the server's part
                    // (a signal next to other tools of the same round does not end it: the model still words what those returned,
                    // and the server adds its part at the end of the turn)
                    // (nor after earlier rounds that returned data: the model words that data, e.g. how_to's steps, in one more round)
                    var earlierData = called.Take(called.Count - calls.Count).Any(c => !c.Outcome.EndsTurn && !c.Outcome.IsError);
                    if (outcomes.Any(o => o.StoredAction) || (outcomes.All(o => o.EndsTurn) && !earlierData))
                    {
                        if (!string.IsNullOrWhiteSpace(response.Text))
                            added.Add(new ModelMessage(Roles.Assistant, new ContentBlock[] { new TextBlock(response.Text) }));
                        return Result(response.Text ?? "", TurnOutcomes.Ok);
                    }
                }
            }
            catch (LastGateException e)
            {
                return Result("", TurnOutcomes.Blocked, e.Hits);
            }
            catch (AssistantProviderException e)
            {
                return Result("", e.ErrorType == "rate_limited" && budget.IsCancellationRequested ? TurnOutcomes.Timeout : TurnOutcomes.ProviderError, status: e.Status);
            }
            catch (OperationCanceledException) when (budget.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return Result("", TurnOutcomes.Timeout);
            }
            catch (HttpRequestException)
            {
                return Result("", TurnOutcomes.ProviderError);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                // the HttpClient's own timeout
                return Result("", TurnOutcomes.Timeout);
            }
        }

        // read tools in parallel; propose tools after them, one at a time, in the order the model gave
        private async Task<ToolOutcome[]> RunToolsAsync(IReadOnlyList<ToolUseBlock> calls, IReadOnlyDictionary<string, ToolKind> kinds, CancellationToken ct)
        {
            var outcomes = new ToolOutcome[calls.Count];
            var reads = new List<Task>();
            for (var i = 0; i < calls.Count; i++)
            {
                var index = i;
                if (!kinds.TryGetValue(calls[i].Name, out var kind) || kind == ToolKind.Read)
                    reads.Add(Task.Run(async () => outcomes[index] = await _runner.RunAsync(calls[index], ct), ct));
            }
            await Task.WhenAll(reads);
            for (var i = 0; i < calls.Count; i++)
                if (outcomes[i] == null)
                    outcomes[i] = await _runner.RunAsync(calls[i], ct);
            return outcomes;
        }
    }
}
