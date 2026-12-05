using Microsoft.EntityFrameworkCore;
using TOP4HoneyChains.Web.Data;

namespace TOP4HoneyChains.Web.Services.OrgModel
{
    // Who may open a delivery's page, moved out of IntakeController.MaySeeIntakeAsync so the page and the assistant's links use
    // the same rule: administrators, the receiving organization and the owner of a batch the lot went into
    public class IntakeAccess
    {
        private readonly TOP4HoneyChainsContext _context;
        private readonly ICurrentOrg _current;
        private readonly CcpResponsibilityService _resp;

        public IntakeAccess(TOP4HoneyChainsContext context, ICurrentOrg current, CcpResponsibilityService resp)
        {
            _context = context;
            _current = current;
            _resp = resp;
        }

        public async Task<bool> MaySeeAsync(int receivingOrgId, int rawHoneyProductionId)
        {
            if (_current.IsPlatformAdmin)
                return true;
            var active = await _current.GetAsync();
            if (active == null)
                return false;
            if (receivingOrgId == active.OrgId)
                return true;
            var batchIds = await _context.FinalHoneyProductionDetails.Where(d => d.RawHoneyProductionId == rawHoneyProductionId)
                .Select(d => d.FinalHoneyProductionId).Distinct().ToListAsync();
            foreach (var b in batchIds)
                if (await _resp.BatchOwnerAsync(b) == active.OrgId)
                    return true;
            return false;
        }
    }
}
