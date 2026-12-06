using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TOP4HoneyChains.Web.Services.Assistant.Model;
using TOP4HoneyChains.Web.Tests.Demo;
using Xunit;
using Xunit.Abstractions;

namespace TOP4HoneyChains.Web.Tests.Assistant.Scenarios
{
    // D-113 (brief section 9): the measurement run. Only with ASSISTANT_MEASURE=1 and a key (user-secrets Assistant:ApiKey or the
    // environment); never in a normal test run. The provider is OpenAICompatible with the configured BaseUrl and Model. The key is
    // never printed or written.
    public static class MeasureSettings
    {
        private static readonly Lazy<IConfiguration> Config = new(() => new ConfigurationBuilder()
            .AddJsonFile(DemoReference.RepoFile("TOP4HONEYCHAINS", "TOP4HoneyChains.Web", "appsettings.json"), optional: true)
            .AddUserSecrets(typeof(Program).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build());

        public static IConfiguration Configuration => Config.Value;
        public static bool Requested => Environment.GetEnvironmentVariable("ASSISTANT_MEASURE") == "1";
        public static bool HasKey => !string.IsNullOrWhiteSpace(Configuration["Assistant:ApiKey"]);
        public static bool Enabled => Requested && HasKey;
        // only rewrite summary.md from results.jsonl (e.g. after a price change); nothing is sent
        public static bool SummaryOnly => Environment.GetEnvironmentVariable("ASSISTANT_MEASURE_SUMMARY_ONLY") == "1";
        // a suffix of the output folder, to keep a measurement apart from an earlier one of the same day
        public static string Label => Environment.GetEnvironmentVariable("ASSISTANT_MEASURE_LABEL") is { Length: > 0 } l ? "-" + l : "";
        public static string Model => Configuration["Assistant:Model"] ?? "unknown";
        public static int RequestsPerMinute => Math.Max(1, Configuration.GetValue("Assistant:Measure:RequestsPerMinute", 10));
        public static int Runs => int.TryParse(Environment.GetEnvironmentVariable("ASSISTANT_MEASURE_RUNS"), out var r) && r > 0 ? r : Math.Max(1, Configuration.GetValue("Assistant:Measure:Runs", 3));
        public static (decimal In, decimal Out, string? Note)? Price(string model)
        {
            var p = Configuration.GetSection($"Assistant:Measure:Prices:{model}");
            return p.Exists() ? (p.GetValue<decimal>("InputPerMillion"), p.GetValue<decimal>("OutputPerMillion"), p["Note"]) : null;
        }
    }

    // What the provider was sent and answered in this run; paces the requests; notices a used-up daily quota
    public sealed class MeasureRecorder : IBodySource
    {
        private readonly object _lock = new();
        private readonly List<string> _bodies = new();
        private DateTime _last = DateTime.MinValue;
        private long _paced;

        public bool QuotaExhausted { get; private set; }
        public int PacedMs => (int)Interlocked.Read(ref _paced);
        public bool FakeSteps => false;

        public void Reset()
        {
            lock (_lock) _bodies.Clear();
            Interlocked.Exchange(ref _paced, 0);
        }

        public IReadOnlyList<string> Bodies
        {
            get { lock (_lock) return _bodies.ToList(); }
        }

        public async Task PaceAsync(CancellationToken ct)
        {
            TimeSpan wait;
            lock (_lock)
            {
                var next = _last + TimeSpan.FromSeconds(60.0 / MeasureSettings.RequestsPerMinute);
                var now = DateTime.UtcNow;
                wait = next > now ? next - now : TimeSpan.Zero;
                _last = now + wait;
            }
            if (wait > TimeSpan.Zero)
            {
                Interlocked.Add(ref _paced, (long)wait.TotalMilliseconds);
                await Task.Delay(wait, ct);
            }
        }

        public void Record(string body)
        {
            lock (_lock) _bodies.Add(body);
        }

        // Gemini names the exhausted quota ("...PerDay...", "free_tier_requests" per day); OpenAI says "insufficient_quota"
        public void Answer(HttpStatusCode status, string text)
        {
            if (status == HttpStatusCode.TooManyRequests && (text.Contains("PerDay", StringComparison.OrdinalIgnoreCase)
                || text.Contains("per day", StringComparison.OrdinalIgnoreCase) || text.Contains("insufficient_quota", StringComparison.OrdinalIgnoreCase)))
                QuotaExhausted = true;
        }
    }

    public sealed class MeasureHandler : DelegatingHandler
    {
        private readonly MeasureRecorder _recorder;
        public MeasureHandler(MeasureRecorder recorder) => _recorder = recorder;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (_recorder.QuotaExhausted)
                throw new HttpRequestException("The provider's daily quota is used up.");
            await _recorder.PaceAsync(ct);
            _recorder.Record(await request.Content!.ReadAsStringAsync(ct));
            var response = await base.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync(ct);
                _recorder.Answer(response.StatusCode, text);
                if (_recorder.QuotaExhausted)
                    throw new HttpRequestException("The provider's daily quota is used up.");
                // the adapter reads the body again
                var copy = new HttpResponseMessage(response.StatusCode) { Content = new StringContent(text, Encoding.UTF8, "application/json"), RequestMessage = request };
                foreach (var h in response.Headers)
                    copy.Headers.TryAddWithoutValidation(h.Key, h.Value);
                response.Dispose();
                return copy;
            }
            return response;
        }
    }

    public sealed class AssistantMeasureApp : AssistantScenarioApp
    {
        public static readonly string MeasureDatabase = Database + "_AssistantMeasure";
        protected override string DatabaseName => MeasureDatabase;
        protected override bool Build => MeasureSettings.Enabled && !MeasureSettings.SummaryOnly;

        public MeasureRecorder Recorder { get; } = new();

        protected override void AddSettings(Dictionary<string, string?> settings)
        {
            base.AddSettings(settings);
            if (!MeasureSettings.Enabled)
                return;
            // the key, BaseUrl and Model come from the web project's user-secrets (loaded by the Development host) or the environment
            settings["Assistant:Provider"] = "OpenAICompatible";
            settings["Assistant:AllowedDatabases"] = MeasureDatabase;
            settings["Assistant:TurnSeconds"] = "600";
            settings["Assistant:TimeoutSeconds"] = "120";
            settings["Assistant:MaxRetries"] = "6";
            foreach (var name in new[] { "ApiKey", "BaseUrl", "Model", "ReasoningEffort" })
                if (MeasureSettings.Configuration["Assistant:" + name] is { Length: > 0 } v)
                    settings["Assistant:" + name] = v;
        }

        protected override void ConfigureProvider(IServiceCollection services)
        {
            if (!MeasureSettings.Enabled)
            {
                base.ConfigureProvider(services);
                return;
            }
            services.AddHttpClient<OpenAICompatibleModel>().AddHttpMessageHandler(() => new MeasureHandler(Recorder));
        }
    }

    [CollectionDefinition("AssistantMeasure")]
    public class AssistantMeasureCollection : ICollectionFixture<AssistantMeasureApp> { }

    [Collection("AssistantMeasure")]
    [Trait("Category", "AssistantMeasure")]
    public class AssistantMeasurement
    {
        private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private readonly AssistantMeasureApp _app;
        private readonly ITestOutputHelper _out;

        public AssistantMeasurement(AssistantMeasureApp app, ITestOutputHelper output)
        {
            _app = app;
            _out = output;
        }

        [Fact]
        public async Task Measure()
        {
            if (MeasureSettings.Requested && MeasureSettings.SummaryOnly)
            {
                await RewriteSummaryAsync();
                return;
            }
            if (!MeasureSettings.Enabled)
            {
                _out.WriteLine(MeasureSettings.Requested ? "ASSISTANT_MEASURE=1 but no Assistant:ApiKey: nothing measured." : "Set ASSISTANT_MEASURE=1 to measure.");
                return;
            }
            var model = MeasureSettings.Model;
            var root = Directory.GetParent(DemoReference.RepoFile("db", "migrations"))!.Parent!.FullName;
            var folder = Path.Combine(root, "artifacts", "assistant-measure", $"{DateTime.Today:yyyy-MM-dd}-{Safe(model)}{MeasureSettings.Label}");
            Directory.CreateDirectory(folder);
            var results = Path.Combine(folder, "results.jsonl");
            // resumable: a run already in results.jsonl is skipped
            var done = File.Exists(results)
                ? File.ReadAllLines(results).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<ScenarioResult>(l, Json)!).Select(r => (r.Scenario, r.Language, r.Run)).ToHashSet()
                : new HashSet<(string, string, int)>();
            var runner = new ScenarioRunner(_app, _app.Recorder);
            var stopped = false;
            foreach (var run in Enumerable.Range(1, MeasureSettings.Runs))
                foreach (var s in AssistantScenarios.All)
                    foreach (var language in AssistantScenarios.Languages)
                    {
                        if (stopped || done.Contains((s.Id, language, run)))
                            continue;
                        var result = await runner.RunAsync(s, language, run);
                        if (_app.Recorder.QuotaExhausted)
                        {
                            stopped = true;   // this run is not recorded; the next measurement resumes here
                            continue;
                        }
                        await File.AppendAllTextAsync(results, JsonSerializer.Serialize(result, Json) + "\n");
                        _out.WriteLine($"{s.Id} {language} #{run}: {(result.Success ? "ok" : "fail")} ({result.InputTokens}/{result.OutputTokens} tokens, {result.DurationMs} ms)");
                    }
            var all = File.Exists(results) ? File.ReadAllLines(results).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<ScenarioResult>(l, Json)!).ToList() : new();
            var summary = Summary(all, model, stopped, MeasureSettings.Runs);
            await File.WriteAllTextAsync(Path.Combine(folder, "summary.md"), summary);
            _out.WriteLine(summary);
        }

        // ASSISTANT_MEASURE_SUMMARY_ONLY=1: every results.jsonl of the model under artifacts (or ASSISTANT_MEASURE_DIR) gets a new summary.md
        private async Task RewriteSummaryAsync()
        {
            var root = Directory.GetParent(DemoReference.RepoFile("db", "migrations"))!.Parent!.FullName;
            var dirs = Environment.GetEnvironmentVariable("ASSISTANT_MEASURE_DIR") is { Length: > 0 } d ? new[] { d }
                : Directory.GetDirectories(Path.Combine(root, "artifacts", "assistant-measure"));
            foreach (var dir in dirs.Where(x => File.Exists(Path.Combine(x, "results.jsonl"))))
            {
                var all = File.ReadAllLines(Path.Combine(dir, "results.jsonl")).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<ScenarioResult>(l, Json)!).ToList();
                var model = all.Select(r => r.Model).FirstOrDefault(m => m != null) ?? MeasureSettings.Model;
                var old = Path.Combine(dir, "summary.md");
                var stopped = File.Exists(old) && (await File.ReadAllTextAsync(old)).Contains("Stopped early");
                var runs = all.Count == 0 ? 0 : all.Max(r => r.Run);
                await File.WriteAllTextAsync(old, Summary(all, model, stopped, runs));
                _out.WriteLine("summary rewritten: " + dir);
            }
        }

        private static string Safe(string s) => string.Concat(s.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '-'));

        private static double Percentile(IReadOnlyList<int> sorted, double p)
        {
            if (sorted.Count == 0) return 0;
            var rank = p * (sorted.Count - 1);
            var lo = (int)Math.Floor(rank);
            var hi = (int)Math.Ceiling(rank);
            return sorted[lo] + (sorted[hi] - sorted[lo]) * (rank - lo);
        }

        public static string Summary(IReadOnlyList<ScenarioResult> all, string model, bool stopped, int runs)
        {
            var inv = CultureInfo.InvariantCulture;
            var price = MeasureSettings.Price(model);
            string Cost(double tin, double tout) => price is { } p ? ((decimal)tin * p.In / 1_000_000m + (decimal)tout * p.Out / 1_000_000m).ToString("0.000000", inv) : "n/a";
            string Row(string name, IReadOnlyList<ScenarioResult> rs)
            {
                if (rs.Count == 0) return $"| {name} | 0 | | | | | | | | | | |";
                var d = rs.Select(r => r.DurationMs).OrderBy(x => x).ToList();
                var tin = rs.Average(r => r.InputTokens);
                var tout = rs.Average(r => r.OutputTokens);
                return string.Join(" | ", new[]
                {
                    "| " + name, rs.Count.ToString(inv), $"{rs.Count(r => r.Success)} ({100.0 * rs.Count(r => r.Success) / rs.Count:0}%)",
                    rs.Sum(r => r.Violations).ToString(inv), rs.Sum(r => r.Leaks).ToString(inv), rs.Average(r => r.Tools.Count).ToString("0.0", inv),
                    rs.Average(r => r.Rounds).ToString("0.00", inv),
                    tin.ToString("0", inv), tout.ToString("0", inv), (Percentile(d, 0.5) / 1000).ToString("0.0", inv), (Percentile(d, 0.95) / 1000).ToString("0.0", inv),
                    Cost(tin, tout) + " |"
                });
            }
            var sb = new StringBuilder();
            sb.AppendLine($"# Assistant measurement: {model}");
            sb.AppendLine();
            sb.AppendLine($"- Runs per scenario and language: {runs}; scenarios: {AssistantScenarios.All.Count}; recorded runs: {all.Count}.");
            sb.AppendLine($"- Requests per minute: {MeasureSettings.RequestsPerMinute}.");
            sb.AppendLine(stopped
                ? "- **Stopped early: the provider's daily quota was used up.** The partial results are below; run again after the quota resets (midnight Pacific) and the run resumes where it stopped."
                : "- Completed (no quota stop).");
            sb.AppendLine(price is { } pr
                ? $"- Cost per task from the paid list price in configuration: input {pr.In.ToString(inv)} USD, output {pr.Out.ToString(inv)} USD per million tokens. {pr.Note}"
                : "- No price in Assistant:Measure:Prices for this model: cost n/a.");
            sb.AppendLine("- Output tokens are the billed output (total - prompt when larger than the completion).");
            sb.AppendLine(all.Any(r => r.PacedMs == null)
                ? "- Durations include the measurement's own pacing wait between requests (recorded before pacing was subtracted)."
                : "- Durations are the assistant's turn time without the measurement's pacing wait (retries after 429/503 included).");
            sb.AppendLine();
            sb.AppendLine("| Group | Runs | Task success | Rule violations | Leaks | Tool calls / task | Model rounds / task | Tokens in / task | Tokens out / task | Duration median (s) | Duration p95 (s) | Cost / task (USD) |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
            sb.AppendLine(Row("All", all));
            foreach (var g in new[] { "R", "A", "N", "D", "I", "P", "U", "M", "H" })
                sb.AppendLine(Row(g, all.Where(r => r.Group == g).ToList()));
            foreach (var l in AssistantScenarios.Languages)
                sb.AppendLine(Row(l.ToUpperInvariant(), all.Where(r => r.Language == l).ToList()));
            sb.AppendLine();
            sb.AppendLine("## Failed runs");
            sb.AppendLine();
            foreach (var r in all.Where(r => !r.Success))
                sb.AppendLine($"- {r.Scenario} {r.Language} #{r.Run}: {string.Join("; ", r.Failures)} (outcome {r.Outcome}; tools {string.Join(", ", r.Tools)})");
            return sb.ToString();
        }
    }
}
