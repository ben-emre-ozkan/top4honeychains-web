using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace TOP4HoneyChains.Web.Services.Assistant.Model
{
    // The one real adapter (brief 1.1): an OpenAI-compatible chat completions client, POST {Assistant:BaseUrl}/chat/completions.
    // It serves Google's Gemini API through its OpenAI-compatible endpoint, a local Ollama server (no key) and other hosted
    // providers, so the Phase 3 comparison needs no new code. Raw HTTP on purpose: the last gate checks the exact body that
    // leaves the server. The model name comes only from Assistant:Model. On 429 (and 503) it waits and retries with backoff,
    // honouring Retry-After, inside the turn's time budget (the caller's cancellation token).
    public class OpenAICompatibleModel : AssistantModelBase
    {
        private readonly HttpClient _http;
        private readonly AssistantOptions _options;
        private readonly ILogger<OpenAICompatibleModel> _log;

        public OpenAICompatibleModel(HttpClient http, IOptions<AssistantOptions> options, ILogger<OpenAICompatibleModel> log)
        {
            _http = http;
            _options = options.Value;
            _log = log;
        }

        public override string Provider => AssistantProviders.OpenAICompatible;
        public override string? Model => _options.Model;

        // test seam: how long to wait before a retry
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

        public override string Serialize(ModelRequest request)
        {
            var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.System } };
            foreach (var m in request.Messages)
            {
                if (m.Role == Roles.Assistant)
                {
                    // the provider's own message goes back unchanged (e.g. Gemini's thought signatures on tool calls)
                    if (m.ProviderBlocks != null && m.Provider == Provider && JsonNode.Parse(m.ProviderBlocks) is JsonObject raw)
                    {
                        raw["role"] = "assistant";
                        messages.Add(raw);
                        continue;
                    }
                    var text = string.Concat(m.Blocks.OfType<TextBlock>().Select(b => b.Text));
                    var message = new JsonObject { ["role"] = "assistant", ["content"] = text.Length > 0 ? text : null };
                    var calls = m.Blocks.OfType<ToolUseBlock>().ToList();
                    if (calls.Count > 0)
                        message["tool_calls"] = new JsonArray(calls.Select(c => (JsonNode)new JsonObject
                        {
                            ["id"] = c.Id, ["type"] = "function",
                            ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Input.GetRawText() }
                        }).ToArray());
                    messages.Add(message);
                    continue;
                }
                // a user message: its text, and one "tool" message per tool result
                foreach (var r in m.Blocks.OfType<ToolResultBlock>())
                    messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = r.ToolUseId, ["content"] = r.Content });
                var userText = string.Concat(m.Blocks.OfType<TextBlock>().Select(b => b.Text));
                if (userText.Length > 0)
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = userText });
            }

            var body = new JsonObject
            {
                ["model"] = _options.Model,
                ["messages"] = messages,
                ["max_tokens"] = request.MaxOutputTokens
            };
            if (!string.IsNullOrWhiteSpace(_options.ReasoningEffort))
                body["reasoning_effort"] = _options.ReasoningEffort.Trim();
            if (request.Tools.Count > 0)
            {
                body["tools"] = new JsonArray(request.Tools.Select(t => (JsonNode)new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.InputSchema.DeepClone() }
                }).ToArray());
                body["tool_choice"] = request.AllowTools ? "auto" : "none";
            }
            return body.ToJsonString(Json);
        }

        protected override async Task<ModelResponse> SendAsync(string body, CancellationToken ct)
        {
            for (var attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, _options.BaseUrl!.TrimEnd('/') + "/chat/completions")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrWhiteSpace(_options.ApiKey))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                using var response = await _http.SendAsync(request, ct);
                var text = await response.Content.ReadAsStringAsync(ct);
                if (response.IsSuccessStatusCode)
                    return Parse(text);
                var status = (int)response.StatusCode;
                // a used-up daily quota does not come back within a turn: say so at once instead of waiting until the turn times out
                if (response.StatusCode == HttpStatusCode.TooManyRequests && DailyQuota(text))
                    throw new AssistantProviderException(status, "quota_exhausted");
                if ((response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.ServiceUnavailable)
                    && attempt < _options.MaxRetries)
                {
                    var wait = RetryAfter(response) ?? RetryDelay(text) ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
                    // a wait longer than a member waits for a reply: give up now (the turn has TurnSeconds in all)
                    if (wait > MaxWait)
                        throw new AssistantProviderException(status, "rate_limited");
                    _log.LogInformation("Assistant provider answered {Status}; retry {Attempt} in {Seconds} s", status, attempt + 1, (int)wait.TotalSeconds);
                    try
                    {
                        await Delay(wait, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        // the turn's time budget ended while waiting
                        throw new AssistantProviderException(status, "rate_limited");
                    }
                    continue;
                }
                throw new AssistantProviderException(status, ErrorType(text));
            }
        }

        private static TimeSpan? RetryAfter(HttpResponseMessage response)
        {
            var header = response.Headers.RetryAfter;
            if (header?.Delta is TimeSpan delta)
                return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
            if (header?.Date is DateTimeOffset date)
            {
                var wait = date - DateTimeOffset.UtcNow;
                return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
            }
            return null;
        }

        // Gemini's endpoint gives the wait in the body (google.rpc.RetryInfo "retryDelay": "37s"), not in a Retry-After header
        public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

        // Gemini names the exhausted quota ("...PerDay...", "per day"); OpenAI says "insufficient_quota"
        public static bool DailyQuota(string? text) =>
            text != null && (text.Contains("PerDay", StringComparison.OrdinalIgnoreCase) || text.Contains("per day", StringComparison.OrdinalIgnoreCase)
                || text.Contains("insufficient_quota", StringComparison.OrdinalIgnoreCase));

        public static TimeSpan? RetryDelay(string text)
        {
            var m = System.Text.RegularExpressions.Regex.Match(text ?? "", @"""retryDelay""\s*:\s*""(\d+(?:\.\d+)?)s""");
            return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s)
                ? TimeSpan.FromSeconds(Math.Min(s, 300)) : null;
        }

        private static string? ErrorType(string text)
        {
            try
            {
                var error = JsonNode.Parse(text) is JsonObject o ? o["error"] : null;
                // OpenAI: error.type or error.code; Gemini's compatible endpoint: an array of such objects or error.status
                var e = error is JsonArray a && a.Count > 0 ? a[0]?["error"] ?? a[0] : error;
                return (e?["type"] ?? e?["status"] ?? e?["code"])?.ToString();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static ModelResponse Parse(string text)
        {
            var root = JsonNode.Parse(text) as JsonObject ?? throw new AssistantProviderException(200, "invalid_response");
            var choice = (root["choices"] as JsonArray)?.FirstOrDefault() as JsonObject;
            var message = choice?["message"] as JsonObject;
            var calls = new List<ToolUseBlock>();
            var n = 0;
            foreach (var call in (message?["tool_calls"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var fn = call["function"] as JsonObject;
                var name = fn?["name"]?.GetValue<string>();
                if (name == null)
                    continue;
                var id = call["id"]?.GetValue<string>();
                if (string.IsNullOrEmpty(id))
                    call["id"] = id = "call_" + (++n).ToString(CultureInfo.InvariantCulture);
                // arguments arrive as a JSON string (sometimes as an object)
                var args = fn!["arguments"];
                JsonElement input;
                try
                {
                    var raw = args is JsonValue v && v.TryGetValue<string>(out var s) ? s : args?.ToJsonString() ?? "{}";
                    input = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw).RootElement.Clone();
                }
                catch (JsonException)
                {
                    input = JsonDocument.Parse("{\"_invalid\":true}").RootElement.Clone();
                }
                calls.Add(new ToolUseBlock(id, name, input));
            }
            var content = message?["content"] is JsonValue cv && cv.TryGetValue<string>(out var c) ? c : "";
            var stop = choice?["finish_reason"]?.ToString() switch
            {
                "tool_calls" or "function_call" => StopKind.ToolUse,
                "length" => StopKind.MaxTokens,
                "content_filter" => StopKind.Refusal,
                "stop" => calls.Count > 0 ? StopKind.ToolUse : StopKind.EndTurn,
                _ => calls.Count > 0 ? StopKind.ToolUse : StopKind.Other
            };
            int Usage(string name) => root["usage"]?[name] is JsonValue u && u.TryGetValue<int>(out var i) ? i : 0;
            // a reasoning model bills its thinking as output: total_tokens can exceed prompt + completion, so the billed output
            // is total - prompt when that is larger (the usage log and the cost per task use this number)
            var prompt = Usage("prompt_tokens");
            var output = Math.Max(Usage("completion_tokens"), Usage("total_tokens") - prompt);
            return new ModelResponse(content, calls, stop, prompt, output,
                message?.ToJsonString(), root["model"]?.ToString());
        }
    }
}
