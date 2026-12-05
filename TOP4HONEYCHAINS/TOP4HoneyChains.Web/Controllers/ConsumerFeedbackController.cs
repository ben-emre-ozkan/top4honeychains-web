using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TOP4HoneyChains.Web.Data;
using TOP4HoneyChains.Web.Models.Entities;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Controllers
{
    // D-87: consumer feedback about the organization's batches. Members whose role holds "Consumer feedback" Read see the list and
    // the messages; Enter marks them read, answers and closes them. The platform administrator reads the reports of a suspected fake
    // or opened jar (read-only). Nobody sees more of the consumer than the pseudonym; audit entries carry ids only.
    [RequireOrgModel]
    [Authorize(Policy = AuthPolicies.PanelUser)]
    public class ConsumerFeedbackController : Controller
    {
        private readonly TOP4HoneyChainsContext _context;
        private readonly ICurrentOrg _current;
        private readonly Permissions _perm;
        private readonly AuditWriter _audit;

        public ConsumerFeedbackController(TOP4HoneyChainsContext context, ICurrentOrg current, Permissions perm, AuditWriter audit)
        {
            _context = context;
            _current = current;
            _perm = perm;
            _audit = audit;
        }

        // D-87: the rule lives in ConsumerFeedbackAccess (shared with the assistant)
        private ConsumerFeedbackAccess Rules => HttpContext.RequestServices.GetRequiredService<ConsumerFeedbackAccess>();

        private Task<ConsumerFeedbackAccess.Access?> AccessAsync() => Rules.ForCurrentAsync();

        private IQueryable<ConsumerFeedback> Scope(ConsumerFeedbackAccess.Access access) => Rules.Scope(access);

        public async Task<IActionResult> Index(string? status)
        {
            if (await AccessAsync() is not { } access)
                return NotFound();
            var query = Scope(access).AsNoTracking().Include(f => f.Batch).Include(f => f.Org).AsQueryable();
            if (status != null && ConsumerFeedbackStatus.All.Contains(status))
                query = query.Where(f => f.Status == status);
            ViewBag.Status = status;
            ViewBag.Admin = access.Admin;
            ViewBag.Controller = "ConsumerFeedback";
            return View(await query.OrderBy(f => f.Status == ConsumerFeedbackStatus.Closed).ThenByDescending(f => f.CreatedAt).Take(500).ToListAsync());
        }

        public async Task<IActionResult> Details(int id)
        {
            if (await AccessAsync() is not { } access)
                return NotFound();
            var feedback = await Scope(access).AsNoTracking().Include(f => f.Batch).Include(f => f.Org).FirstOrDefaultAsync(f => f.FeedbackId == id);
            if (feedback == null)
                return NotFound();
            ViewBag.CanAnswer = access.CanAnswer;
            ViewBag.Admin = access.Admin;
            ViewBag.Controller = "ConsumerFeedback";
            return View(feedback);
        }

        private async Task<(ConsumerFeedback? Feedback, IActionResult? Refused)> ForAnswerAsync(int id)
        {
            if (await AccessAsync() is not { CanAnswer: true } access)
                return (null, NotFound());
            var feedback = await Scope(access).FirstOrDefaultAsync(f => f.FeedbackId == id);
            return feedback == null ? (null, NotFound()) : (feedback, null);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkRead(int id)
        {
            var (feedback, refused) = await ForAnswerAsync(id);
            if (refused != null)
                return refused;
            if (feedback!.Status == ConsumerFeedbackStatus.New)
            {
                feedback.Status = ConsumerFeedbackStatus.Read;
                feedback.ReadAt = DateTime.UtcNow;
                feedback.ReadByUserId = _current.UserId;
                await _context.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Answer(int id, string? answer)
        {
            var (feedback, refused) = await ForAnswerAsync(id);
            if (refused != null)
                return refused;
            // the rule and the save live in ConsumerFeedbackAccess (shared with the assistant's confirmed action)
            if (ConsumerFeedbackAccess.AnswerProblem(feedback!, answer) is { } problem)
                TempData["Error"] = problem;
            else
            {
                await Rules.SaveAnswerAsync(feedback!, answer!);
                TempData["Success"] = "The answer was sent to the consumer.";
            }
            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Close(int id)
        {
            var (feedback, refused) = await ForAnswerAsync(id);
            if (refused != null)
                return refused;
            if (feedback!.Status != ConsumerFeedbackStatus.Closed)
            {
                var old = feedback.Status;
                feedback.Status = ConsumerFeedbackStatus.Closed;
                feedback.ClosedAt = DateTime.UtcNow;
                feedback.ClosedByUserId = _current.UserId;
                await _context.SaveChangesAsync();
                await _audit.WriteAsync("Close", "ConsumerFeedback", id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    new { FeedbackId = id, Status = old }, new { FeedbackId = id, feedback.OrgId, Status = feedback.Status });
                TempData["Success"] = "The feedback was closed.";
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
