using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TOP4HoneyChains.Web.Data;
using TOP4HoneyChains.Web.Models.Entities;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Services.Assistant.Privacy
{
    // Builds the scope directory of the active membership (docs/design/assistant.md 4): the organization's active members, its
    // beekeepers (registered by it, associated with it, or with a lot it owns or received) and the pseudonyms of its consumer
    // feedback. The entries are cached per organization for 60 seconds, in memory only; each request gets its own directory.
    public class ScopeDirectoryBuilder
    {
        private readonly TOP4HoneyChainsContext _context;
        private readonly ApplicationDbContext _identity;
        private readonly IMemoryCache _cache;
        private readonly Permissions _perm;
        private readonly ConsumerFeedbackAccess _feedback;

        public ScopeDirectoryBuilder(TOP4HoneyChainsContext context, ApplicationDbContext identity, IMemoryCache cache, Permissions perm, ConsumerFeedbackAccess feedback)
        {
            _context = context;
            _identity = identity;
            _cache = cache;
            _perm = perm;
            _feedback = feedback;
        }

        public async Task<ScopeDirectory> BuildAsync(ActiveMembership active)
        {
            var entries = await _cache.GetOrCreateAsync("assistant-scope:" + active.OrgId, async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60);
                return await EntriesAsync(active.OrgId);
            }) ?? new List<ScopeEntry>();

            // whether the role may read each kind of person on a page; otherwise replies show a neutral chip
            var visible = new List<string> { EntityTypes.Member };
            if (_perm.Allows(PermissionAreas.Intake, PermissionAreas.Read, active.OrgRole) || MemberMenu.Registration(active, _perm))
                visible.Add(EntityTypes.Beekeeper);
            if (await _feedback.ForCurrentAsync() != null)
                visible.Add(EntityTypes.Consumer);
            return new ScopeDirectory(entries, visible);
        }

        public static IEnumerable<ScopeEntry> BeekeeperEntries(string id, string? first, string? last, string? phone, string? businessNumber, IEnumerable<string?> registryNumbers)
        {
            var entity = new EntityRef(EntityTypes.Beekeeper, id);
            foreach (var p in ScopeDirectory.Person(entity, first, last))
                yield return p;
            if (!string.IsNullOrWhiteSpace(phone))
                yield return new ScopeEntry(entity, Fields.Phone, AliasKinds.Phone, phone, MatchMode.Phone);
            if (!string.IsNullOrWhiteSpace(businessNumber))
                yield return new ScopeEntry(entity, Fields.BusinessNumber, AliasKinds.Number, businessNumber, MatchMode.Token);
            var i = 0;
            foreach (var r in registryNumbers.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct())
                yield return new ScopeEntry(entity, i++ == 0 ? Fields.RegistryNumber : Fields.RegistryNumber + ":" + i, AliasKinds.Number, r!, MatchMode.Token);
        }

        private async Task<List<ScopeEntry>> EntriesAsync(int orgId)
        {
            var entries = new List<ScopeEntry>();

            var memberIds = await _context.Memberships.AsNoTracking()
                .Where(m => m.OrgId == orgId && m.Status == MembershipStatus.Active).Select(m => m.UserId).Distinct().ToListAsync();
            foreach (var u in await _identity.Users.AsNoTracking().Where(u => memberIds.Contains(u.Id))
                         .Select(u => new { u.Id, u.UserName, u.Email, u.PhoneNumber }).ToListAsync())
            {
                var entity = new EntityRef(EntityTypes.Member, u.Id);
                if (!string.IsNullOrWhiteSpace(u.UserName))
                    entries.Add(new ScopeEntry(entity, Fields.UserName, AliasKinds.Person, u.UserName, MatchMode.Token));
                if (!string.IsNullOrWhiteSpace(u.Email))
                    entries.Add(new ScopeEntry(entity, Fields.Email, AliasKinds.Email, u.Email, MatchMode.Token));
                if (!string.IsNullOrWhiteSpace(u.PhoneNumber))
                    entries.Add(new ScopeEntry(entity, Fields.Phone, AliasKinds.Phone, u.PhoneNumber, MatchMode.Phone));
            }

            var registered = _context.BeekeeperRegistrations.Where(r => r.RegisteringOrgId == orgId).Select(r => r.BeekeeperId);
            var associated = _context.BeekeeperAssociations.Where(a => a.AssociationOrgId == orgId && a.ValidTo == null).Select(a => a.BeekeeperId);
            var ofLots = _context.RawHoneyProductions
                .Where(r => r.OwnerOrgId == orgId || _context.LotIntakes.Any(i => i.RawHoneyProductionId == r.RawHoneyProductionId && i.ReceivingOrgId == orgId))
                .Select(r => r.RawHoneyProductionApiary!.ApiaryBeekeeperId);
            var beekeepers = await _context.Beekeepers.AsNoTracking()
                .Where(b => b.BeekeeperId != null && (registered.Contains(b.BeekeeperId) || associated.Contains(b.BeekeeperId) || ofLots.Contains(b.BeekeeperId)))
                .Select(b => new { b.BeekeeperId, b.BeekeeperFirstName, b.BeekeeperLastName, b.BeekeeperPhoneNumber, b.BeekeeperBusinessNumber })
                .ToListAsync();
            var ids = beekeepers.Select(b => b.BeekeeperId!).ToList();
            var registry = (await _context.BeekeeperRegistry.AsNoTracking().Where(r => ids.Contains(r.BeekeeperId) && r.RegistryNumber != null)
                    .Select(r => new { r.BeekeeperId, r.RegistryNumber }).ToListAsync())
                .Concat(await _context.BeekeeperRegistrations.AsNoTracking().Where(r => ids.Contains(r.BeekeeperId) && r.RegistryNumber != null)
                    .Select(r => new { r.BeekeeperId, r.RegistryNumber }).ToListAsync())
                .ToLookup(r => r.BeekeeperId, r => r.RegistryNumber);
            foreach (var b in beekeepers)
                entries.AddRange(BeekeeperEntries(b.BeekeeperId!, b.BeekeeperFirstName, b.BeekeeperLastName, b.BeekeeperPhoneNumber, b.BeekeeperBusinessNumber, registry[b.BeekeeperId!]));

            // one consumer per pseudonym; the key is the first feedback row with it (not the pseudonym itself)
            foreach (var c in await _context.ConsumerFeedback.AsNoTracking().Where(f => f.OrgId == orgId)
                         .GroupBy(f => f.Pseudonym).Select(g => new { Pseudonym = g.Key, First = g.Min(f => f.FeedbackId) }).ToListAsync())
                entries.Add(new ScopeEntry(new EntityRef(EntityTypes.Consumer, c.First.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    Fields.Pseudonym, AliasKinds.Person, c.Pseudonym, MatchMode.Token));
            return entries;
        }
    }
}
