using Microsoft.Data.SqlClient;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    public static class AssistantProviders
    {
        public const string Fake = "Fake";
        // an OpenAI-compatible chat completions endpoint (Gemini's compatible endpoint, a local Ollama server, other hosted providers)
        public const string OpenAICompatible = "OpenAICompatible";
        public static readonly string[] All = { Fake, OpenAICompatible };
    }

    public static class AssistantAudiences
    {
        // only memberships of organizations with IsTestData = 1 (the test set, D-112)
        public const string TestOrganizations = "TestOrganizations";
        public const string All = "All";
    }

    // Section "Assistant" (docs/design/assistant.md). The switch itself is Features:Assistant. The key comes from user-secrets or
    // the environment only, never from a tracked file.
    public class AssistantOptions
    {
        public string Provider { get; set; } = AssistantProviders.Fake;
        public string? Model { get; set; }
        public string? ApiKey { get; set; }
        // the endpoint's base address up to the version, e.g. https://generativelanguage.googleapis.com/v1beta/openai or
        // http://localhost:11434/v1; the adapter appends /chat/completions
        public string? BaseUrl { get; set; }
        // retries after HTTP 429 (and 503), with backoff, honouring Retry-After, always inside the turn's time budget
        public int MaxRetries { get; set; } = 4;
        // optional reasoning effort of the OpenAI-compatible endpoint (e.g. low, medium, high), sent as reasoning_effort only when set
        public string? ReasoningEffort { get; set; }
        public string Audience { get; set; } = AssistantAudiences.TestOrganizations;
        // a real provider runs only against a database listed here (comma separated); TOP4HoneyChainsDb never belongs here
        public string AllowedDatabases { get; set; } = "";

        public int MaxRounds { get; set; } = 8;
        public int TurnSeconds { get; set; } = 60;
        public int TimeoutSeconds { get; set; } = 55;
        public int MaxOutputTokens { get; set; } = 1500;
        public int HistoryMessages { get; set; } = 20;
        public int MessageMaxLength { get; set; } = 2000;

        public int MessagesPer5Minutes { get; set; } = 20;
        public int MessagesPerDay { get; set; } = 200;
        public int DailyTokensPerOrg { get; set; } = 200_000;
        public int RetentionDays { get; set; } = 90;
        public int ActionMinutes { get; set; } = 10;

        public bool IsFake => string.Equals(Provider, AssistantProviders.Fake, StringComparison.OrdinalIgnoreCase);
        public bool AllAudience => string.Equals(Audience, AssistantAudiences.All, StringComparison.OrdinalIgnoreCase);

        public IReadOnlySet<string> AllowedDatabaseSet =>
            AllowedDatabases.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        public static string? DatabaseOf(string? connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                return null;
            try { return new SqlConnectionStringBuilder(connectionString).InitialCatalog; }
            catch (ArgumentException) { return null; }
        }

        // Errors that stop the start (only while the switch is on): an unknown provider or audience
        public IEnumerable<string> StartErrors()
        {
            if (!AssistantProviders.All.Contains(Provider, StringComparer.OrdinalIgnoreCase))
                yield return $"Assistant:Provider '{Provider}' is unknown (allowed: {string.Join(", ", AssistantProviders.All)}).";
            if (Audience is not (AssistantAudiences.TestOrganizations or AssistantAudiences.All))
                yield return $"Assistant:Audience '{Audience}' is unknown (allowed: {AssistantAudiences.TestOrganizations}, {AssistantAudiences.All}).";
        }

        // The startup guard (brief section 6): why a real provider may not run here; null = allowed. Never contains a key or a value.
        public string? GuardRefusal(string? database)
        {
            if (IsFake)
                return null;
            if (string.IsNullOrWhiteSpace(database) || !AllowedDatabaseSet.Contains(database))
                return "the database is not listed in Assistant:AllowedDatabases";
            if (string.IsNullOrWhiteSpace(Model))
                return "Assistant:Model is not set";
            if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))
                return "Assistant:BaseUrl is not an absolute http(s) address";
            if (url.Scheme == "http" && !url.IsLoopback)
                return "Assistant:BaseUrl must use https unless it is a local server";
            // a local server (Ollama) needs no key; a hosted endpoint does
            if (!url.IsLoopback && string.IsNullOrWhiteSpace(ApiKey))
                return "Assistant:ApiKey is not set";
            return null;
        }
    }

    // The result of the startup guard, decided once when the application is built
    public sealed class AssistantStartup
    {
        public AssistantStartup(bool switchedOn, string? refusal)
        {
            SwitchedOn = switchedOn;
            Refusal = refusal;
        }

        public bool SwitchedOn { get; }
        public string? Refusal { get; }
        public bool Allowed => SwitchedOn && Refusal == null;
    }
}
