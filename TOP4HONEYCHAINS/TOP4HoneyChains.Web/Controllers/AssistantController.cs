using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TOP4HoneyChains.Web.Services.Assistant;
using TOP4HoneyChains.Web.Services.OrgModel;

namespace TOP4HoneyChains.Web.Controllers
{
    // The assistant's endpoints (docs/design/assistant.md). JSON only. Every action answers 404 unless the switch is on, the
    // startup guard allowed it, the tables exist and the signed-in user is a member the audience lets in (RequireAssistant).
    [Route("assistant")]
    [Authorize(Policy = AuthPolicies.PanelUser)]
    [RequireAssistant]
    public class AssistantController : Controller
    {
        public const string RatePolicy = "assistant";

        private readonly AssistantGate _gate;
        private readonly AssistantService _assistant;

        public AssistantController(AssistantGate gate, AssistantService assistant)
        {
            _gate = gate;
            _assistant = assistant;
        }

        public sealed record SendModel(Guid? ConversationId, string? Text);

        // One message, one answer (no streaming in Phase 1). The antiforgery token is checked by the global filter.
        [HttpPost("messages")]
        [EnableRateLimiting(RatePolicy)]
        public async Task<IActionResult> Send([FromBody] SendModel model, CancellationToken ct)
        {
            var user = (await _gate.ForCurrentAsync())!;
            return Json(await _assistant.SendAsync(user, model.ConversationId, model.Text ?? "", ct));
        }

        [HttpGet("conversations")]
        public async Task<IActionResult> Conversations(CancellationToken ct) =>
            Json(await _assistant.ListAsync((await _gate.ForCurrentAsync())!, ct));

        [HttpGet("conversations/{id:guid}")]
        public async Task<IActionResult> Conversation(Guid id, CancellationToken ct)
        {
            var messages = await _assistant.MessagesAsync((await _gate.ForCurrentAsync())!, id, ct);
            return messages == null ? NotFound() : Json(messages);
        }

        [HttpPost("conversations/{id:guid}/delete")]
        public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
            await _assistant.DeleteAsync((await _gate.ForCurrentAsync())!, id, ct) ? NoContent() : NotFound();
    }
}
