using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ValuPro.Application.Notifications;

namespace ValuPro.Infrastructure.Notifications;

/// <summary>
/// Every minute: send queued alert emails. From 7 am India time: run the morning job once a day.
/// Turned off with Notifications:Enabled = false.
/// </summary>
public sealed class NotificationWorker(IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock, ILogger<NotificationWorker> log)
    : BackgroundService
{
    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (config.GetValue("Notifications:Enabled", true) is false) return;
        var morningHour = config.GetValue("Notifications:MorningHour", 7);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var jobs = scope.ServiceProvider.GetRequiredService<INotificationJobs>();
                await jobs.SendPendingEmailsAsync(stoppingToken);
                if (clock.GetUtcNow().ToOffset(India).Hour >= morningHour)
                {
                    var r = await jobs.RunDailyAsync(false, stoppingToken);
                    if (!r.AlreadyRan) log.LogInformation("Morning notifications for {Date}: {Created} alerts, {Digests} summaries", r.Date, r.Created, r.Digests);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Notification worker failed; will retry");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
