using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
using TOP4HoneyChains.Web.Models.Entities;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    // The names the interface shows, in the current UI culture, for what tool results and the system text mention: roles,
    // permission areas and actions, capabilities. Raw keys (SampleAcceptanceOfficer, "Intake Enter") never reach the model, so
    // they cannot reach a reply (docs/design/assistant.md 10).
    public sealed class AssistantNames
    {
        private readonly RefText _ref;
        private readonly IStringLocalizer<SharedResource> _l;

        public AssistantNames(RefText refText, IStringLocalizer<SharedResource> l)
        {
            _ref = refText;
            _l = l;
        }

        public static AssistantNames From(IServiceProvider services) =>
            new(services.GetRequiredService<RefText>(), services.GetRequiredService<IStringLocalizer<SharedResource>>());

        public string Role(string code) => _ref.Role(code);
        public string[] Roles(IEnumerable<string> codes) => codes.OrderBy(c => Array.IndexOf(OrgRoles.All, c)).Select(Role).ToArray();
        public string Area(string area) => _l["Area." + area].Value;
        public string Action(string action) => _l[action].Value;
        // "Lot intake: Enter", as the Compliance page's rights table shows it
        public string Right(string area, string action) => Area(area) + ": " + Action(action);
        public string Capability(string code) => _ref.Capability(code);
        public string[] Capabilities(IEnumerable<string> codes) => codes.OrderBy(c => c, StringComparer.Ordinal).Select(Capability).ToArray();

        // The last step before a tool result goes to the model: any key a service message still carries ("Batches are created by
        // Staff or OrgAdmin", "Intake Enter") becomes the interface's name. Roles everywhere; areas only in "Area Action" pairs and
        // capabilities only where the key is not an ordinary English word.
        private static readonly string[] CamelCapabilities =
            { Models.Entities.Capabilities.BeekeeperRegistration, Models.Entities.Capabilities.CentralAssociation, Models.Entities.Capabilities.PublicAuthority, Models.Entities.Capabilities.PlatformAdmin };

        private const string WordEdge = "\\b";

        private static readonly Regex KeyPattern = new(
            WordEdge + "(?:" + string.Join("|", AllRights().Select(r => r.Area + " " + r.Action).Concat(OrgRoles.All).Concat(CamelCapabilities)
                .OrderByDescending(k => k.Length).Select(Regex.Escape)) + ")" + WordEdge,
            RegexOptions.Compiled);

        public string Localize(string text) => KeyPattern.Replace(text, m =>
        {
            var key = m.Value;
            var space = key.IndexOf(' ');
            if (space > 0)
                return Right(key[..space], key[(space + 1)..]);
            return OrgRoles.All.Contains(key) ? Role(key) : Capability(key);
        });

        // the "who may" table of the role matrix: every area and action of the permission screen
        public static IEnumerable<(string Area, string Action)> AllRights() =>
            PermissionAreas.Functions.SelectMany(f => f.Actions.Select(a => (f.Area, a)));
    }
}
