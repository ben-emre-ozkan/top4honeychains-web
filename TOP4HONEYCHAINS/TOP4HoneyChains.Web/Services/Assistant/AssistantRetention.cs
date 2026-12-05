using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    // Conversations older than Assistant:RetentionDays (default 90) are deleted with their messages, tool calls, actions and
    // aliases; usage rows and incidents (no text) after the same time. An own job: the existing retention run is for business
    // records, switched off by default and confirmed by a person. Runs only while the assistant is switched on and its tables exist.
    public class AssistantRetention : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly AssistantStartup _startup;
        private readonly AssistantTables _tables;
        private readonly ILogger<AssistantRetention> _log;

        public AssistantRetention(IServiceScopeFactory scopes, AssistantStartup startup, AssistantTables tables, ILogger<AssistantRetention> log)
        {
            _scopes = scopes;
            _startup = startup;
            _tables = tables;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_startup.Allowed)
                return;
            // the first run a few minutes after the start, not while the application (or a migration) is still coming up
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (await _tables.PresentAsync())
                    {
                        using var scope = _scopes.CreateScope();
                        var n = await RunAsync(scope.ServiceProvider, stoppingToken);
                        if (n > 0)
                            _log.LogInformation("Assistant retention: {Count} conversations deleted", n);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log.LogError(e, "Assistant retention failed");
                }
                await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
            }
        }

        public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct)
        {
            var options = services.GetRequiredService<IOptions<AssistantOptions>>().Value;
            var db = services.GetRequiredService<AssistantDbContext>();
            var cutoff = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime.AddDays(-Math.Max(1, options.RetentionDays));
            var n = await db.Conversations.Where(c => c.LastMessageAt < cutoff).ExecuteDeleteAsync(ct);
            await db.Usage.Where(u => u.At < cutoff).ExecuteDeleteAsync(ct);
            await db.Incidents.Where(i => i.At < cutoff).ExecuteDeleteAsync(ct);
            return n;
        }
    }
}
