using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using TOP4HoneyChains.Web.Data;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    // Whether the assistant's tables exist (038). Checked once while the switch is on; nothing is read while it is off,
    // so the application starts on a database without them.
    public sealed class AssistantTables
    {
        private readonly string? _connectionString;
        private volatile bool _present;
        private DateTime _checkedAt = DateTime.MinValue;

        public AssistantTables(IConfiguration config) => _connectionString = config.GetConnectionString("DefaultConnection");

        public async Task<bool> PresentAsync()
        {
            if (_present || _connectionString == null)
                return _present;
            if (DateTime.UtcNow - _checkedAt < TimeSpan.FromSeconds(60))
                return false;
            _checkedAt = DateTime.UtcNow;
            try
            {
                await using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.AssistantConversations', N'U') IS NULL OR OBJECT_ID(N'dbo.AssistantAliases', N'U') IS NULL THEN 0 ELSE 1 END", conn);
                _present = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
            }
            catch (SqlException)
            {
                _present = false;
            }
            return _present;
        }
    }

    public record AssistantUser(string UserId, ActiveMembership Membership);

    // Who gets the assistant (brief rule 9): members of organizations only, not the platform administrator, not beekeepers or
    // consumers (they hold no membership); with Assistant:Audience = TestOrganizations only organizations of the test set.
    public class AssistantGate
    {
        private readonly AssistantStartup _startup;
        private readonly AssistantTables _tables;
        private readonly ICurrentOrg _current;
        private readonly TOP4HoneyChainsContext _context;
        private readonly AssistantOptions _options;
        private AssistantUser? _user;
        private bool _loaded;

        public AssistantGate(AssistantStartup startup, AssistantTables tables, ICurrentOrg current, TOP4HoneyChainsContext context, IOptions<AssistantOptions> options)
        {
            _startup = startup;
            _tables = tables;
            _current = current;
            _context = context;
            _options = options.Value;
        }

        public bool SwitchedOn => _startup.Allowed;

        // the signed-in member the assistant serves in this request, or null (then every assistant endpoint answers 404)
        public async Task<AssistantUser?> ForCurrentAsync()
        {
            if (_loaded)
                return _user;
            _loaded = true;
            if (!_startup.Allowed || !_current.Enabled || _current.UserId == null || _current.IsPlatformAdmin)
                return null;
            var active = await _current.GetAsync();
            if (active == null || active.IsPlatform)
                return null;
            if (!_options.AllAudience && !await TestData.IsTestOrgAsync(_context, active.OrgId))
                return null;
            if (!await _tables.PresentAsync())
                return null;
            _user = new AssistantUser(_current.UserId, active);
            return _user;
        }
    }

    // Every assistant endpoint answers 404 unless the gate lets the current user in (brief rule 7: off means no trace). An
    // authorization filter ordered before the antiforgery check, so a POST is a 404 as well.
    public class RequireAssistantAttribute : Attribute, IAsyncAuthorizationFilter, IOrderedFilter
    {
        public int Order => -1000;

        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            var gate = context.HttpContext.RequestServices.GetRequiredService<AssistantGate>();
            if (await gate.ForCurrentAsync() != null)
                return;
            context.Result = new NotFoundResult();
            // a GET shows the site's usual 404 page; a POST would be re-executed as a POST to the status page and fail its
            // antiforgery check (400), so it gets a plain 404
            if (!HttpMethods.IsGet(context.HttpContext.Request.Method) && context.HttpContext.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages)
                pages.Enabled = false;
        }
    }
}
