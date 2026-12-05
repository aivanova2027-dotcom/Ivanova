using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using TaskTracker.Api.Data;

namespace TaskTracker.Api.Integrations;

public sealed record TaskTrackerNotification(DateTime CreatedAtUtc, string Type, string Message, Guid? TaskId = null);

public sealed class NotificationStore
{
    private readonly ConcurrentQueue<TaskTrackerNotification> _notifications = new();

    public IReadOnlyCollection<TaskTrackerNotification> GetAll() => _notifications.Reverse().Take(100).ToArray();

    public void Add(TaskTrackerNotification notification)
    {
        _notifications.Enqueue(notification);
        while (_notifications.Count > 100 && _notifications.TryDequeue(out _)) { }
    }
}

public interface IWebhookPublisher
{
    Task PublishAsync(string eventName, object payload, CancellationToken cancellationToken = default);
}

public sealed class WebhookPublisher(HttpClient httpClient, IConfiguration configuration, ILogger<WebhookPublisher> logger) : IWebhookPublisher
{
    public async Task PublishAsync(string eventName, object payload, CancellationToken cancellationToken = default)
    {
        var webhookUrl = configuration["Integrations:WebhookUrl"];
        if (string.IsNullOrWhiteSpace(webhookUrl)) return;

        using var request = new HttpRequestMessage(HttpMethod.Post, webhookUrl);
        request.Headers.TryAddWithoutValidation("X-TaskTracker-Event", eventName);
        request.Content = JsonContent.Create(payload);

        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Webhook {EventName} could not be delivered to {WebhookUrl}.", eventName, webhookUrl);
        }
    }
}

public sealed class OverdueTaskBackgroundService(
    IServiceScopeFactory scopeFactory,
    NotificationStore notifications,
    IWebhookPublisher webhookPublisher,
    IConfiguration configuration,
    ILogger<OverdueTaskBackgroundService> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, DateTime> _reportedTasks = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var enabled = configuration.GetValue("Integrations:EnableOverdueScan", true);
        if (!enabled)
        {
            logger.LogInformation("Overdue task background scan is disabled.");
            return;
        }

        var intervalSeconds = configuration.GetValue("Integrations:OverdueScanIntervalSeconds", 60);
        intervalSeconds = Math.Clamp(intervalSeconds, 10, 86400);

        while (!stoppingToken.IsCancellationRequested)
        {
            await ScanAsync(stoppingToken);
            try { await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), stoppingToken); }
            catch (OperationCanceledException) { }
        }
    }

    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
            var now = DateTime.UtcNow;
            var overdueTasks = await db.Tasks.AsNoTracking()
                .Where(task => task.Status != Domain.TaskStatus.Done && task.DueAtUtc != null && task.DueAtUtc < now)
                .Select(task => new { task.Id, task.Title, task.DueAtUtc })
                .ToListAsync(cancellationToken);

            foreach (var task in overdueTasks)
            {
                if (!_reportedTasks.TryAdd(task.Id, task.DueAtUtc!.Value)) continue;

                var notification = new TaskTrackerNotification(now, "OverdueTask",
                    $"Задача \"{task.Title}\" прострочена (термін: {task.DueAtUtc:dd.MM.yyyy}).", task.Id);
                notifications.Add(notification);
                await webhookPublisher.PublishAsync("task.overdue", notification, cancellationToken);
            }

            var currentIds = overdueTasks.Select(task => task.Id).ToHashSet();
            foreach (var taskId in _reportedTasks.Keys.Where(taskId => !currentIds.Contains(taskId)).ToArray())
                _reportedTasks.TryRemove(taskId, out _);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Overdue task background scan failed.");
        }
    }
}
