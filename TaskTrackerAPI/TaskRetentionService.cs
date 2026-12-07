using Microsoft.EntityFrameworkCore;
using TaskTrackerAPI.Data;
using TaskTrackerAPI.Hubs;

namespace TaskTrackerAPI;

public sealed class TaskRetentionService(
    IServiceScopeFactory scopeFactory,
    ILogger<TaskRetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DeleteExpiredTasks(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Could not delete expired tasks");
            }

            try
            {
                await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task DeleteExpiredTasks(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var utcNow = DateTime.UtcNow;
        var today = DateTime.Today;
        var expiredTasks = db.Tasks.Where(task =>
            (task.IsCompleted && task.CompletedAtUtc.HasValue &&
                task.CompletedAtUtc.Value.AddMonths(1) <= utcNow) ||
            (!task.IsCompleted && task.DueDate.HasValue &&
                task.DueDate.Value.Date.AddDays(1).AddMonths(1) <= today));

        var affectedTasks = await expiredTasks
            .Select(task => new { task.UserId, task.TeamId })
            .ToListAsync(cancellationToken);
        if (affectedTasks.Count == 0) return;

        var teamIds = affectedTasks.Where(task => task.TeamId.HasValue)
            .Select(task => task.TeamId!.Value).Distinct().ToArray();
        var affectedUsers = affectedTasks.Select(task => task.UserId).ToList();
        affectedUsers.AddRange(await db.TeamMemberships
            .Where(member => teamIds.Contains(member.TeamId))
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken));

        var deletedCount = await expiredTasks.ExecuteDeleteAsync(cancellationToken);
        if (deletedCount == 0) return;

        logger.LogInformation("Deleted {TaskCount} expired tasks", deletedCount);
        await scope.ServiceProvider.GetRequiredService<NotificationDelivery>()
            .RefreshWorkspaceAsync(affectedUsers);
    }
}
