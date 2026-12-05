using Microsoft.EntityFrameworkCore;
using TOP4HoneyChains.Web.Data;
using TOP4HoneyChains.Web.Models.Entities;

namespace TOP4HoneyChains.Web.Services.OrgModel
{
    // The delivery form's beekeeper lookup and who may record deliveries (ROLE-MODEL section 6, D-41), moved out of
    // IntakeController so the page and the assistant (find_beekeeper) use the same rule
    public class BeekeeperLookup
    {
        private readonly TOP4HoneyChainsContext _context;
        private readonly ICurrentOrg _current;
        private readonly Permissions _perm;

        public BeekeeperLookup(TOP4HoneyChainsContext context, ICurrentOrg current, Permissions perm)
        {
            _context = context;
            _current = current;
            _perm = perm;
        }

        // why the current user may not record deliveries; null when they may
        public async Task<string?> IntakeDeniedAsync()
        {
            if (_current.IsPlatformAdmin)
                return "Platform administrators are read-only on business data; request a correction instead.";
            var active = await _current.GetAsync();
            if (active == null)
                return "No active membership.";
            if (!active.IsVerified)
                return $"Your organization is {active.OrgStatus}; only verified organizations can enter data.";
            if (!active.Has(Capabilities.Processing))
                return "Only a Processing organization records deliveries.";
            if (!_perm.Allows(PermissionAreas.Intake, PermissionAreas.Enter, active.OrgRole))
                return $"Your role ({active.OrgRole}) cannot record deliveries; roles: {string.Join(", ", _perm.Roles(PermissionAreas.Intake, PermissionAreas.Enter))}.";
            return null;
        }

        // Beekeeper by business number or verified registry number (exact match only, no browsing)
        public async Task<Beekeeper?> ForIntakeAsync(string? number)
        {
            number = number?.Trim();
            if (string.IsNullOrEmpty(number) || number.Length > 50)
                return null;
            var viaRegistry = _context.BeekeeperRegistry.Where(r => r.RegistryNumber == number && r.Status == RegistryStatus.Verified).Select(r => r.BeekeeperId);
            // D-78 (D78-SPEC 4.1 step 8): a beekeeper whose latest registration waits for (or failed) the review of its signed photo cannot deliver
            var notCleared = _context.BeekeeperRegistrations
                .Where(g => g.RegistrationId == _context.BeekeeperRegistrations.Where(x => x.BeekeeperId == g.BeekeeperId).Max(x => x.RegistrationId)
                            && g.EvidenceStatus != EvidenceStatus.Accepted)
                .Select(g => g.BeekeeperId);
            return await _context.Beekeepers.Include(b => b.Apiaries)
                .FirstOrDefaultAsync(b => b.IsActive && (b.BeekeeperBusinessNumber == number || viaRegistry.Contains(b.BeekeeperId)) && !notCleared.Contains(b.BeekeeperId));
        }
    }
}
