using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace TOP4HoneyChains.Web.Services.Assistant.Model
{
    // ---------------------------------------------------------------- provider-neutral request and response

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
    [JsonDerivedType(typeof(TextBlock), "text")]
    [JsonDerivedType(typeof(ToolUseBlock), "tool_use")]
    [JsonDerivedType(typeof(ToolResultBlock), "tool_result")]
    public abstract record ContentBlock;

    public sealed record TextBlock(string Text) : ContentBlock;

    // Input: the tool's arguments as the model wrote them (aliases, never real values)
    public sealed record ToolUseBlock(string Id, string Name, JsonElement Input) : ContentBlock;

    // Content: the tool's result as JSON text (aliases only); text from other people sits in "untrusted_text" fields
    public sealed record ToolResultBlock(string ToolUseId, string Content, bool IsError) : ContentBlock;

    public static class Roles
    {
        public const string User = "user";
        public const string Assistant = "assistant";
    }

    // ProviderBlocks: the provider's own assistant content (e.g. thinking blocks) to send back unchanged to the same provider
    public sealed record ModelMessage(string Role, IReadOnlyList<ContentBlock> Blocks, string? ProviderBlocks = null, string? Provider = null)
    {
        public static ModelMessage UserText(string text) => new(Roles.User, new ContentBlock[] { new TextBlock(text) });
        public string Text => string.Concat(Blocks.OfType<TextBlock>().Select(b => b.Text));
    }

    public sealed record ToolDefinition(string Name, string Description, JsonObject InputSchema);

    // AllowTools = false: the last round after a stored action (tool_choice none), the tools stay defined for the history
    public sealed record ModelRequest(string System, IReadOnlyList<ModelMessage> Messages, IReadOnlyList<ToolDefinition> Tools, int MaxOutputTokens, bool AllowTools = true);

    public enum StopKind { EndTurn, ToolUse, MaxTokens, Refusal, Other }

    public sealed record ModelResponse(string Text, IReadOnlyList<ToolUseBlock> ToolCalls, StopKind Stop, int InputTokens, int OutputTokens,
        string? ProviderBlocks, string? ModelName);

    // A provider failure; Status and ErrorType only (never the body, which could echo the request)
    public class AssistantProviderException : Exception
    {
        public AssistantProviderException(int status, string? errorType) : base($"Provider error {status} {errorType}")
        {
            Status = status;
            ErrorType = errorType;
        }

        public int Status { get; }
        public string? ErrorType { get; }
    }

    // The last gate (brief section 5): every request body is checked before it leaves the server; a hit throws
    public interface IRequestGate
    {
        void Check(string body);
    }

    public sealed class OpenGate : IRequestGate
    {
        public static readonly OpenGate Instance = new();
        public void Check(string body) { }
    }

    public interface IAssistantModel
    {
        string Provider { get; }
        string? Model { get; }
        Task<ModelResponse> CompleteAsync(ModelRequest request, IRequestGate gate, CancellationToken ct);
    }

    // Serialize, pass the exact body through the gate, then send: the gate always sees what would leave the server
    public abstract class AssistantModelBase : IAssistantModel
    {
        public static readonly JsonSerializerOptions Json = new()
        {
            // letters stay as they are (Turkish names stay findable by the last gate); quotes and control characters are escaped
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public abstract string Provider { get; }
        public abstract string? Model { get; }

        public async Task<ModelResponse> CompleteAsync(ModelRequest request, IRequestGate gate, CancellationToken ct)
        {
            var body = Serialize(request);
            gate.Check(body);
            return await SendAsync(body, ct);
        }

        public abstract string Serialize(ModelRequest request);
        protected abstract Task<ModelResponse> SendAsync(string body, CancellationToken ct);
    }

    public class AssistantModelFactory
    {
        private readonly IServiceProvider _services;
        private readonly AssistantOptions _options;

        public AssistantModelFactory(IServiceProvider services, IOptions<AssistantOptions> options)
        {
            _services = services;
            _options = options.Value;
        }

        public IAssistantModel Current() => _options.IsFake
            ? _services.GetRequiredService<FakeAssistantModel>()
            : _services.GetRequiredService<OpenAICompatibleModel>();
    }
}
