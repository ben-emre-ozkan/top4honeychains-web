using Microsoft.Extensions.Options;
using TOP4HoneyChains.Web.Data;
using TOP4HoneyChains.Web.Models.Entities;

namespace TOP4HoneyChains.Web.Services.OrgModel
{
    // D-87: who reads and answers consumer feedback, moved out of ConsumerFeedbackController so the page and the assistant
    // (feedback_list) use the same rule: members whose role holds "Consumer feedback" Read in a verified organization see their
    // organization's feedback; Enter answers; the platform administrator reads the reports of a suspected fake (read-only).
    public class ConsumerFeedbackAccess
    {
        public record Access(int? OrgId, bool CanAnswer, bool Admin);

        private readonly TOP4HoneyChainsContext _context;
        private readonly ICurrentOrg _current;
        private readonly Permissions _perm;
        private readonly FeatureFlags _flags;
        private readonly AuditWriter _audit;

        public ConsumerFeedbackAccess(TOP4HoneyChainsContext context, ICurrentOrg current, Permissions perm, IOptionsSnapshot<FeatureFlags> flags, AuditWriter audit)
        {
            _context = context;
            _audit = audit;
            _current = current;
            _perm = perm;
            _flags = flags.Value;
        }

        // the organization whose feedback the user reads, or the administrator's view of suspected fakes; null = no access
        public async Task<Access?> ForCurrentAsync()
        {
            if (!_flags.ConsumerAccounts)
                return null;
            if (_current.IsPlatformAdmin)
                return new Access(null, false, true);
            if (await _current.GetAsync() is not { } m || !m.IsVerified || !_perm.Allows(PermissionAreas.ConsumerFeedback, PermissionAreas.Read, m.OrgRole))
                return null;
            return new Access(m.OrgId, _perm.Allows(PermissionAreas.ConsumerFeedback, PermissionAreas.Enter, m.OrgRole), false);
        }

        public IQueryable<ConsumerFeedback> Scope(Access access) => access.Admin
            ? _context.ConsumerFeedback.Where(f => f.Category == ConsumerFeedbackCategory.SuspectedFake)
            : _context.ConsumerFeedback.Where(f => f.OrgId == access.OrgId);

        // The organization's answer (moved out of ConsumerFeedbackController.Answer; the page and the assistant's confirmed action
        // use it). Why the answer cannot be saved, in English (translated at display time); null when it can.
        public static string? AnswerProblem(ConsumerFeedback feedback, string? answer)
        {
            answer = answer?.Trim();
            if (string.IsNullOrEmpty(answer) || answer.Length > ConsumerService.MessageLimit)
                return "Write an answer of at most 1000 characters.";
            if (feedback.Status == ConsumerFeedbackStatus.Closed)
                return "This feedback is closed.";
            return null;
        }

        // Saves the answer of the signed-in member and writes the audit row of the page; call AnswerProblem first
        public async Task SaveAnswerAsync(ConsumerFeedback feedback, string answer)
        {
            var now = DateTime.UtcNow;
            feedback.Answer = answer.Trim();
            feedback.AnsweredAt = now;
            feedback.AnsweredByUserId = _current.UserId;
            feedback.ReadAt ??= now;
            feedback.ReadByUserId ??= _current.UserId;
            feedback.Status = ConsumerFeedbackStatus.Answered;
            await _context.SaveChangesAsync();
            await _audit.WriteAsync("Answer", "ConsumerFeedback", feedback.FeedbackId.ToString(System.Globalization.CultureInfo.InvariantCulture), null,
                new { feedback.FeedbackId, feedback.OrgId, Status = feedback.Status });
        }
    }
}
