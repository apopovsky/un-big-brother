using Microsoft.VisualStudio.Services.WebApi;
using Microsoft.Extensions.Logging;
using UnTaskAlert.Common;
using UnTaskAlert.Models;

namespace UnTaskAlert;

public class MonitoringService(
    INotifier notifier,
    IBacklogAccessor backlogAccessor,
    IPrAccessor prAccessor,
    IDbAccessor dbAccessor,
    IAzureDevOpsConnectionProvider connectionProvider,
    TimeProvider timeProvider = null)
    : IMonitoringService
{
    private const int MaxSubscriberConcurrency = 4;
    private readonly INotifier _notifier = Arg.NotNull(notifier, nameof(notifier));
    private readonly IBacklogAccessor _backlogAccessor = Arg.NotNull(backlogAccessor, nameof(backlogAccessor));
    private readonly IPrAccessor _prAccessor = Arg.NotNull(prAccessor, nameof(prAccessor));
    private readonly IDbAccessor _dbAccessor = Arg.NotNull(dbAccessor, nameof(dbAccessor));
    private readonly IAzureDevOpsConnectionProvider _connectionProvider = Arg.NotNull(connectionProvider, nameof(connectionProvider));
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public static readonly TimeSpan PauseBetweenAlerts = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan PauseBetweenDuplicateAlerts = TimeSpan.FromMinutes(10);

    public async Task PerformMonitoringForAll(
        IReadOnlyList<Subscriber> subscribers,
        string url,
        string token,
        ILogger log,
        CancellationToken cancellationToken)
    {
        if (subscribers == null || subscribers.Count == 0)
        {
            return;
        }

        var eligible = subscribers.Where(IsEligibleForMonitoring).ToList();
        if (eligible.Count == 0)
        {
            return;
        }

        var connection = _connectionProvider.GetConnection(url, token);
        Dictionary<string, ActiveTasksInfo> allActiveTasks = null;
        try
        {
            allActiveTasks = await _backlogAccessor.GetAllActiveWorkItems(connection, log);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Global active work items query failed. Falling back to per-subscriber queries.");
        }

        await Parallel.ForEachAsync(
            eligible,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxSubscriberConcurrency,
                CancellationToken = cancellationToken,
            },
            async (subscriber, ct) =>
            {
                try
                {
                    ActiveTasksInfo activeTaskInfo;
                    if (allActiveTasks != null)
                    {
                        activeTaskInfo = allActiveTasks.TryGetValue(subscriber.Email, out var found)
                            ? found
                            : new ActiveTasksInfo { User = subscriber.Email, ActiveTaskCount = 0, TasksInfo = [] };
                    }
                    else
                    {
                        activeTaskInfo = await _backlogAccessor.GetActiveWorkItems(connection, subscriber.Email, log);
                    }

                    await EvaluateSubscriberAsync(subscriber, activeTaskInfo, connection, url, log, ct);
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "An error occurred while monitoring subscriber {TelegramId}.", subscriber.TelegramId);
                }
            });
    }

    public async Task PerformMonitoring(Subscriber subscriber, string url, string token, ILogger log, CancellationToken cancellationToken)
    {
        if (!IsEligibleForMonitoring(subscriber))
        {
            log.LogInformation("Subscriber {TelegramId} is not eligible for monitoring (unverified, missing email, or no working hours).", subscriber?.TelegramId);
            return;
        }

        var connection = _connectionProvider.GetConnection(url, token);
        var activeTaskInfo = await _backlogAccessor.GetActiveWorkItems(connection, subscriber.Email, log);
        await EvaluateSubscriberAsync(subscriber, activeTaskInfo, connection, url, log, cancellationToken);
    }

    public static bool HasFullDayTimeOff(Subscriber subscriber, DateTime utcNow)
    {
        if (subscriber?.TimeOff == null || subscriber.TimeOff.Count == 0)
        {
            return false;
        }

        var fullDayHours = subscriber.HoursPerDay > 0 ? subscriber.HoursPerDay : ReportingService.HoursPerDay;
        var hoursOffToday = subscriber.TimeOff
            .Where(t => t.Date.Date == utcNow.Date)
            .Sum(t => t.HoursOff);

        return hoursOffToday >= fullDayHours;
    }

    private static bool IsEligibleForMonitoring(Subscriber subscriber) =>
        subscriber != null
        && !string.IsNullOrWhiteSpace(subscriber.Email)
        && subscriber.StartWorkingHoursUtc != TimeSpan.Zero
        && subscriber.EndWorkingHoursUtc != TimeSpan.Zero;

    private async Task EvaluateSubscriberAsync(
        Subscriber subscriber,
        ActiveTasksInfo activeTaskInfo,
        VssConnection connection,
        string url,
        ILogger log,
        CancellationToken cancellationToken)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        if (subscriber.SnoozeAlertsUntil.GetValueOrDefault(DateTime.MinValue) > utcNow)
        {
            log.LogInformation("Alert checks snoozed for subscriber {TelegramId} until {SnoozeAlertsUntil:G}", subscriber.TelegramId, subscriber.SnoozeAlertsUntil);
            return;
        }

        if (HasFullDayTimeOff(subscriber, utcNow))
        {
            log.LogInformation("Alert checks muted for subscriber {TelegramId} due to full-day time off on {Date:yyyy-MM-dd}.", subscriber.TelegramId, utcNow.Date);
            return;
        }

        var isDirty = false;
        var activeTimesHydrated = false;

        async Task EnsureActiveTimesHydratedAsync()
        {
            if (activeTimesHydrated || activeTaskInfo.TasksInfo == null || activeTaskInfo.TasksInfo.Count == 0)
            {
                return;
            }

            await Task.WhenAll(activeTaskInfo.TasksInfo.Select(async taskInfo =>
            {
                taskInfo.ActiveTime = (await _backlogAccessor.GetWorkItemActiveTime(connection, taskInfo.Id)).TotalHours;
            }));
            activeTimesHydrated = true;
        }

        var now = utcNow.TimeOfDay;
        if (now > subscriber.StartWorkingHoursUtc && now < subscriber.EndWorkingHoursUtc && utcNow.IsWeekDay())
        {
            if (!activeTaskInfo.HasActiveTasks && utcNow - subscriber.LastNoActiveTasksAlert >= PauseBetweenAlerts)
            {
                log.LogInformation("No active tasks during working hours for subscriber {TelegramId}.", subscriber.TelegramId);
                subscriber.LastNoActiveTasksAlert = utcNow;
                await _notifier.NoActiveTasksDuringWorkingHours(subscriber);
                isDirty = true;
            }
        }
        else
        {
            if (activeTaskInfo.HasActiveTasks && utcNow - subscriber.LastActiveTaskOutsideOfWorkingHoursAlert >= PauseBetweenAlerts)
            {
                log.LogWarning("Active task outside of working hours for subscriber {TelegramId}.", subscriber.TelegramId);
                await EnsureActiveTimesHydratedAsync();
                subscriber.LastActiveTaskOutsideOfWorkingHoursAlert = utcNow;
                await _notifier.ActiveTaskOutsideOfWorkingHours(subscriber, activeTaskInfo);
                isDirty = true;
            }
        }

        if (activeTaskInfo.ActiveTaskCount > 1 && utcNow - subscriber.LastMoreThanSingleTaskIsActiveAlert >= PauseBetweenDuplicateAlerts)
        {
            log.LogInformation("{ActiveTaskCount} active tasks simultaneously for subscriber {TelegramId}.", activeTaskInfo.ActiveTaskCount, subscriber.TelegramId);
            await EnsureActiveTimesHydratedAsync();
            subscriber.LastMoreThanSingleTaskIsActiveAlert = utcNow;
            await _notifier.MoreThanSingleTaskIsActive(subscriber, activeTaskInfo);
            isDirty = true;
        }

        if (await CheckPullRequestAlertAsync(subscriber, connection, url, utcNow, log))
        {
            isDirty = true;
        }

        if (isDirty)
        {
            await _dbAccessor.AddOrUpdateSubscriber(subscriber, cancellationToken);
        }
    }

    private async Task<bool> CheckPullRequestAlertAsync(
        Subscriber subscriber,
        VssConnection connection,
        string azureDevOpsAddress,
        DateTime utcNow,
        ILogger log)
    {
        if (subscriber.AzureDevOpsProjects == null || subscriber.AzureDevOpsProjects.Count == 0)
        {
            return false;
        }

        if (!TryGetPrAlertSlot(subscriber, utcNow, out var slot))
        {
            return false;
        }

        var slotHourUtc = new DateTime(utcNow.Year, utcNow.Month, utcNow.Day, utcNow.Hour, 0, 0, DateTimeKind.Utc);
        if (slot == 1 && subscriber.LastActivePullRequestsStartSlotAlertUtc == slotHourUtc)
        {
            return false;
        }
        if (slot == 2 && subscriber.LastActivePullRequestsMidSlotAlertUtc == slotHourUtc)
        {
            return false;
        }

        var prs = await _prAccessor.GetActivePullRequests(connection, azureDevOpsAddress, subscriber.Email, subscriber.AzureDevOpsProjects, log);
        if (!prs.HasActivePullRequests)
        {
            log.LogInformation("No active pull requests for subscriber {TelegramId} in PR alert slot {Slot}.", subscriber.TelegramId, slot);
            return false;
        }

        if (slot == 1)
        {
            subscriber.LastActivePullRequestsStartSlotAlertUtc = slotHourUtc;
        }
        else
        {
            subscriber.LastActivePullRequestsMidSlotAlertUtc = slotHourUtc;
        }

        await _notifier.ActivePullRequestsReminder(subscriber, prs);
        return true;
    }

    private static bool TryGetPrAlertSlot(Subscriber subscriber, DateTime utcNow, out int slot)
    {
        slot = 0;
        if (!utcNow.IsWeekDay())
        {
            return false;
        }

        var now = utcNow.TimeOfDay;
        if (now <= subscriber.StartWorkingHoursUtc || now >= subscriber.EndWorkingHoursUtc)
        {
            return false;
        }

        var slot1Start = subscriber.StartWorkingHoursUtc;
        var slot1End = slot1Start.Add(TimeSpan.FromHours(1));

        var slot2Start = subscriber.StartWorkingHoursUtc.Add(TimeSpan.FromHours(4));
        var slot2End = slot2Start.Add(TimeSpan.FromHours(1));

        if (now >= slot1Start && now < slot1End)
        {
            slot = 1;
            return true;
        }

        if (now >= slot2Start && now < slot2End)
        {
            slot = 2;
            return true;
        }

        return false;
    }
}
