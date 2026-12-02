using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ValuPro.Api.Security;
using ValuPro.Application.Notifications;
using ValuPro.Domain.Security;

namespace ValuPro.Api.Controllers;

/// <summary>The signed-in person's alerts (the bell) and their email choices.</summary>
[Route("api/notifications")]
[Authorize]
public sealed class NotificationsController(INotificationService notifications) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<NotificationList>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] bool unreadOnly, [FromQuery] int take = 30, CancellationToken ct = default) =>
        Ok(await notifications.ListAsync(unreadOnly, take, ct));

    /// <summary>Unread count for the bell badge (polled).</summary>
    [HttpGet("unread")]
    [ProducesResponseType<int>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Unread(CancellationToken ct) => Ok(await notifications.UnreadAsync(ct));

    [HttpPost("{id:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct)
    {
        await notifications.MarkReadAsync(id, ct);
        return NoContent();
    }

    [HttpPost("read-all")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ReadAll(CancellationToken ct)
    {
        await notifications.MarkAllReadAsync(ct);
        return NoContent();
    }

    [HttpGet("settings")]
    [ProducesResponseType<NotificationPrefs>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Prefs(CancellationToken ct) => Ok(await notifications.PrefsAsync(ct));

    [HttpPut("settings")]
    [ProducesResponseType<NotificationPrefs>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SavePrefs(SaveNotificationPrefs prefs, CancellationToken ct) => Ok(await notifications.SavePrefsAsync(prefs, ct));
}

/// <summary>Admin: run the morning job now (raises today's reminders and sends the summaries).</summary>
[Route("api/notifications/run-daily")]
[HasPermission(Permissions.Settings.Manage)]
public sealed class NotificationJobsController(INotificationJobs jobs) : ApiControllerBase
{
    [HttpPost]
    [ProducesResponseType<DailyRunResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Run(CancellationToken ct)
    {
        var r = await jobs.RunDailyAsync(force: true, ct);
        await jobs.SendPendingEmailsAsync(ct);
        return Ok(r);
    }
}
