using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.TeamFoundation.WorkItemTracking.WebApi.Models;
using Microsoft.VisualStudio.Services.WebApi;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;
using UnTaskAlert.Commands.Workflow;
using UnTaskAlert.Core.Models;
using UnTaskAlert.Models;
using UnTaskAlert.Reports;

namespace UnTaskAlert.Tests;

[TestClass]
public sealed class ImprovementsTests
{
    [TestMethod]
    public async Task MonitoringService_NoAlertNeeded_SkipsActiveTimeAndDbWrite()
    {
        // Wednesday 12:00 UTC, working hours 09:00-18:00 UTC, 1 active task -> no alert needed
        var fakeTime = new FixedTimeProvider(new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero));
        var notifier = new FakeNotifier();
        var backlog = new FakeBacklogAccessor
        {
            AllActiveTasks = new Dictionary<string, ActiveTasksInfo>(StringComparer.OrdinalIgnoreCase)
            {
                ["dev@contoso.com"] = new ActiveTasksInfo
                {
                    User = "dev@contoso.com",
                    ActiveTaskCount = 1,
                    TasksInfo = [new TaskInfo { Id = 101, Title = "Implement feature" }],
                },
            },
        };
        var db = new FakeDbAccessor();
        var service = new MonitoringService(notifier, backlog, new FakePrAccessor(), db, new FakeConnectionProvider(), fakeTime);

        var subscriber = new Subscriber
        {
            TelegramId = "123",
            Email = "dev@contoso.com",
            IsVerified = true,
            StartWorkingHoursUtc = TimeSpan.FromHours(9),
            EndWorkingHoursUtc = TimeSpan.FromHours(18),
        };

        await service.PerformMonitoringForAll([subscriber], "https://dev.azure.com/org", "pat", NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(1, backlog.GlobalQueryCalls);
        Assert.AreEqual(0, backlog.ActiveTimeCalls);
        Assert.AreEqual(0, db.UpsertCalls);
        Assert.AreEqual(0, notifier.DuplicateTaskAlerts);
    }

    [TestMethod]
    public async Task MonitoringService_DuplicateTasks_AlertsAfter10MinutesAndHydratesActiveTime()
    {
        var now = new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero);
        var fakeTime = new FixedTimeProvider(now);
        var notifier = new FakeNotifier();
        var backlog = new FakeBacklogAccessor
        {
            AllActiveTasks = new Dictionary<string, ActiveTasksInfo>(StringComparer.OrdinalIgnoreCase)
            {
                ["dev@contoso.com"] = new ActiveTasksInfo
                {
                    User = "dev@contoso.com",
                    ActiveTaskCount = 2,
                    TasksInfo =
                    [
                        new TaskInfo { Id = 101, Title = "Task A" },
                        new TaskInfo { Id = 102, Title = "Task B" },
                    ],
                },
            },
        };
        var db = new FakeDbAccessor();
        var service = new MonitoringService(notifier, backlog, new FakePrAccessor(), db, new FakeConnectionProvider(), fakeTime);

        var subscriber = new Subscriber
        {
            TelegramId = "123",
            Email = "dev@contoso.com",
            IsVerified = true,
            StartWorkingHoursUtc = TimeSpan.FromHours(9),
            EndWorkingHoursUtc = TimeSpan.FromHours(18),
            // Last duplicate alert was 11 minutes ago -> should trigger with 10m duplicate cooldown
            LastMoreThanSingleTaskIsActiveAlert = now.UtcDateTime.AddMinutes(-11),
        };

        await service.PerformMonitoringForAll([subscriber], "https://dev.azure.com/org", "pat", NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(1, notifier.DuplicateTaskAlerts);
        Assert.AreEqual(2, backlog.ActiveTimeCalls);
        Assert.AreEqual(1, db.UpsertCalls);
    }

    [TestMethod]
    public async Task CommandProcessor_UnknownCommand_RespondsGracefullyWithoutThrowing()
    {
        var notifier = new FakeNotifier();
        var db = new FakeDbAccessor();
        db.Subscribers["42"] = new Subscriber { TelegramId = "42", Email = "dev@contoso.com", IsVerified = true };

        var services = new ServiceCollection();
        services.AddSingleton<INotifier>(notifier);
        services.AddSingleton<IReportingService>(new FakeReportingService());
        using var provider = services.BuildServiceProvider();

        var processor = new CommandProcessor(
            notifier,
            db,
            new PinGenerator(),
            Options.Create(new Config()),
            provider,
            [new HelpWorkflow(), new SnoozeAlertWorkflow()]);

        var update = new Update
        {
            Message = new Message
            {
                Chat = new Chat { Id = 42 },
                Text = "/doesnotexist",
            },
        };

        await processor.Process(update, NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(1, notifier.Responses.Count);
        StringAssert.Contains(notifier.Responses[0], "/help");
    }

    [TestMethod]
    public async Task CommandProcessor_CallbackQuery_AnswersCallbackAndExecutesSnooze()
    {
        var notifier = new FakeNotifier();
        var db = new FakeDbAccessor();
        db.Subscribers["42"] = new Subscriber { TelegramId = "42", Email = "dev@contoso.com", IsVerified = true };

        var services = new ServiceCollection();
        services.AddSingleton<INotifier>(notifier);
        services.AddSingleton<IReportingService>(new FakeReportingService());
        using var provider = services.BuildServiceProvider();

        var processor = new CommandProcessor(
            notifier,
            db,
            new PinGenerator(),
            Options.Create(new Config()),
            provider,
            [new HelpWorkflow(), new SnoozeAlertWorkflow()]);

        var update = new Update
        {
            CallbackQuery = new CallbackQuery
            {
                Id = "cb-1",
                Data = "/snooze 30",
                Message = new Message { Chat = new Chat { Id = 42 } },
            },
        };

        await processor.Process(update, NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(1, notifier.AnsweredCallbacks.Count);
        Assert.AreEqual("cb-1", notifier.AnsweredCallbacks[0]);
        Assert.IsNotNull(db.Subscribers["42"].SnoozeAlertsUntil);
        Assert.AreEqual(1, db.UpsertCalls);
    }

    [TestMethod]
    public void StpdReportGenerator_EncodesHtmlAndHandlesZeroActiveSafely()
    {
        var report = new TimeReport
        {
            StartDate = new DateTime(2026, 03, 01),
            EndDate = new DateTime(2026, 03, 31),
            Expected = 160,
            HoursOff = 8,
        };
        report.AddWorkItem(new WorkItemTime
        {
            Id = 999,
            Date = new DateTime(2026, 03, 10),
            Title = "Fix <script>alert(1)</script> & encoding",
            Estimated = 4,
            Completed = 2,
            Active = 0,
        });

        var html = new StpdReportGenerator("https://dev.azure.com/org").GenerateReport(report);

        StringAssert.Contains(html, "Fix &lt;script&gt;alert(1)&lt;/script&gt; &amp; encoding");
        StringAssert.Contains(html, "#999");
        StringAssert.Contains(html, "badge-ok");
        StringAssert.Contains(html, "0.0 %");
        Assert.IsFalse(html.Contains(">NaN<", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void StpdReportGenerator_GroupsByDayWithDailySubtotalsAndLightThemeOnly()
    {
        var report = new TimeReport
        {
            StartDate = new DateTime(2026, 03, 10),
            EndDate = new DateTime(2026, 03, 11),
            Expected = 16,
            HoursOff = 0,
        };
        report.AddWorkItem(new WorkItemTime
        {
            Id = 101,
            Date = new DateTime(2026, 03, 10),
            Title = "Task 1",
            Estimated = 4,
            Completed = 3,
            Active = 4,
        });
        report.AddWorkItem(new WorkItemTime
        {
            Id = 102,
            Date = new DateTime(2026, 03, 10),
            Title = "Task 2",
            Estimated = 4,
            Completed = 5,
            Active = 4,
        });
        report.AddWorkItem(new WorkItemTime
        {
            Id = 103,
            Date = new DateTime(2026, 03, 11),
            Title = "Task 3",
            Estimated = 3,
            Completed = 2.5,
            Active = 2.0,
        });

        var html = new StpdReportGenerator("https://dev.azure.com/org").GenerateReport(report);

        Assert.IsFalse(html.Contains("prefers-color-scheme: dark", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(html, "color-scheme\" content=\"light\"");
        StringAssert.Contains(html, "Tue 10/03/2026");
        StringAssert.Contains(html, "(2 tasks)");
        StringAssert.Contains(html, "8.00");
        StringAssert.Contains(html, "Wed 11/03/2026");
        StringAssert.Contains(html, "(1 task)");
        StringAssert.Contains(html, "2.50");
    }

    [TestMethod]
    public async Task DeleteWorkflow_TwoStepConfirmation_DeletesAndDoesNotReUpsert()
    {
        var notifier = new FakeNotifier();
        var db = new FakeDbAccessor();
        db.Subscribers["42"] = new Subscriber { TelegramId = "42", Email = "dev@contoso.com", IsVerified = true };

        var services = new ServiceCollection();
        services.AddSingleton<INotifier>(notifier);
        services.AddSingleton<IReportingService>(new FakeReportingService());
        services.AddSingleton<IDbAccessor>(db);
        using var provider = services.BuildServiceProvider();

        var processor = new CommandProcessor(
            notifier,
            db,
            new PinGenerator(),
            Options.Create(new Config()),
            provider,
            [new DeleteWorkflow()]);

        await processor.Process(new Update
        {
            Message = new Message { Chat = new Chat { Id = 42 }, Text = "/delete" },
        }, NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(1, db.UpsertCalls);
        Assert.AreEqual(1, db.Subscribers["42"].ActiveWorkflowStep);
        Assert.IsNotNull(db.Subscribers["42"].ActiveWorkflowName);

        await processor.Process(new Update
        {
            Message = new Message { Chat = new Chat { Id = 42 }, Text = " yes " },
        }, NullLogger.Instance, CancellationToken.None);

        Assert.IsFalse(db.Subscribers.ContainsKey("42"));
        Assert.AreEqual(1, db.UpsertCalls);
        Assert.AreEqual(1, db.DeleteCalls);
    }

    [TestMethod]
    public void CommandWorkflow_BoundaryMatching_PreventsPrefixCollisionsAndAllowsBotMention()
    {
        var info = new InfoWorkflow();
        var pr = new PullRequestsWorkflow();
        var prApproval = new PullRequestsApprovalWorkflow();
        var help = new HelpWorkflow();

        Assert.IsTrue(info.Accepts("/info"));
        Assert.IsFalse(info.Accepts("/informacion"));

        Assert.IsTrue(pr.Accepts("/pr"));
        Assert.IsFalse(pr.Accepts("/prapproval"));
        Assert.IsTrue(prApproval.Accepts("/prapproval"));

        Assert.IsTrue(help.Accepts("/help@MyBot"));
    }

    [TestMethod]
    public async Task HealthcheckWorkflow_ParsesPercentAndCommaDecimalsInvariant()
    {
        var notifier = new FakeNotifier();
        var reporting = new FakeReportingService();
        var subscriber = new Subscriber { TelegramId = "42", Email = "dev@contoso.com", IsVerified = true };

        var services = new ServiceCollection();
        services.AddSingleton<INotifier>(notifier);
        services.AddSingleton<IReportingService>(reporting);
        using var provider = services.BuildServiceProvider();

        var wf1 = new HealthcheckWorkflow();
        wf1.Inject(provider, new Config { AzureDevOpsAddress = "https://dev.azure.com/org", AzureDevOpsAccessToken = "pat" }, NullLogger.Instance);
        await wf1.Step("/healthcheck 25%", subscriber, 42, CancellationToken.None);

        var wf2 = new HealthcheckWorkflow();
        wf2.Inject(provider, new Config { AzureDevOpsAddress = "https://dev.azure.com/org", AzureDevOpsAccessToken = "pat" }, NullLogger.Instance);
        await wf2.Step("/healthcheck 0,5", subscriber, 42, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { 0.25, 0.5 }, reporting.HealthCheckThresholds);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class FakeConnectionProvider : IAzureDevOpsConnectionProvider
    {
        public VssConnection GetConnection(string url, string token) => null!;
    }

    private sealed class FakeBacklogAccessor : IBacklogAccessor
    {
        public int GlobalQueryCalls { get; private set; }
        public int ActiveTimeCalls { get; private set; }
        public Dictionary<string, ActiveTasksInfo> AllActiveTasks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<ActiveTasksInfo> GetActiveWorkItems(VssConnection connection, string username, ILogger log) =>
            Task.FromResult(AllActiveTasks.TryGetValue(username, out var info)
                ? info
                : new ActiveTasksInfo { User = username, ActiveTaskCount = 0, TasksInfo = [] });

        public Task<Dictionary<string, ActiveTasksInfo>> GetAllActiveWorkItems(VssConnection connection, ILogger log)
        {
            GlobalQueryCalls++;
            return Task.FromResult(AllActiveTasks);
        }

        public Task<List<int>> GetWorkItemsForPeriod(VssConnection connection, string username, DateTime dateTime, DateTime? dateTo, ILogger log) =>
            Task.FromResult(new List<int>());

        public Task<IList<WorkItem>> GetWorkItemsById(VssConnection connection, List<int> workItemsIds, WorkItemExpand expand = WorkItemExpand.Fields) =>
            Task.FromResult<IList<WorkItem>>([]);

        public Task<IList<WorkItemUpdate>> GetWorkItemUpdates(VssConnection connection, int workItemId) =>
            Task.FromResult<IList<WorkItemUpdate>>([]);

        public Task<TimeSpan> GetWorkItemActiveTime(VssConnection connection, int workItemId)
        {
            ActiveTimeCalls++;
            return Task.FromResult(TimeSpan.FromHours(1.5));
        }

        public Task<WorkItem> GetParentUserStory(VssConnection connection, int workItemId) =>
            Task.FromResult<WorkItem>(null!);

        public List<int> GetChildTaskIds(VssConnection connection, WorkItem userStory) => [];
    }

    private sealed class FakePrAccessor : IPrAccessor
    {
        public Task<ActivePullRequestsInfo> GetActivePullRequests(VssConnection connection, string azureDevOpsAddress, string userEmail, IEnumerable<string> projectNames, ILogger log) =>
            Task.FromResult(new ActivePullRequestsInfo { User = userEmail, ActivePullRequestCount = 0, PullRequests = [] });
    }

    private sealed class FakeDbAccessor : IDbAccessor
    {
        public Dictionary<string, Subscriber> Subscribers { get; } = new(StringComparer.Ordinal);
        public int UpsertCalls { get; private set; }
        public int DeleteCalls { get; private set; }

        public Task AddOrUpdateSubscriber(Subscriber subscriber, CancellationToken cancellationToken)
        {
            UpsertCalls++;
            Subscribers[subscriber.TelegramId] = subscriber;
            return Task.CompletedTask;
        }

        public Task<Subscriber> GetSubscriberById(string telegramId, ILogger logger) =>
            Task.FromResult(Subscribers.TryGetValue(telegramId, out var sub) ? sub : null!);

        public Task<List<Subscriber>> GetSubscribers() =>
            Task.FromResult(new List<Subscriber>(Subscribers.Values));

        public Task DeleteIfExists(Subscriber subscriber)
        {
            DeleteCalls++;
            Subscribers.Remove(subscriber.TelegramId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeReportingService : IReportingService
    {
        public List<double> HealthCheckThresholds { get; } = [];

        public Task CreateWorkHoursReport(Subscriber subscriber, string url, string token, DateTime startDate, ILogger log, DateTime? endDate = null) => Task.CompletedTask;
        public Task<ActiveTasksInfo> ActiveTasksReport(Subscriber subscriber, string url, string token, DateTime startDate, ILogger log) => Task.FromResult(new ActiveTasksInfo());
        public Task<ActivePullRequestsInfo> ActivePullRequestsReport(Subscriber subscriber, string url, string token, ILogger log) => Task.FromResult(new ActivePullRequestsInfo());
        public Task<ActivePullRequestsInfo> ActivePullRequestsApprovalRequestReport(Subscriber subscriber, string url, string token, ILogger log) => Task.FromResult(new ActivePullRequestsInfo());
        public Task CreateHealthCheckReport(Subscriber subscriber, string url, string token, DateTime startDate, double threshold, ILogger log)
        {
            HealthCheckThresholds.Add(threshold);
            return Task.CompletedTask;
        }
        public Task CreateStandupReport(Subscriber subscriber, string url, string token, ILogger log) => Task.CompletedTask;
        public Task StoryInfoReport(Subscriber subscriber, string url, string token, int storyId, ILogger log) => Task.CompletedTask;
    }

    private sealed class FakeNotifier : INotifier
    {
        public int DuplicateTaskAlerts { get; private set; }
        public List<string> Responses { get; } = [];
        public List<string> AnsweredCallbacks { get; } = [];

        public Task Instruction(Subscriber subscriber) => Task.CompletedTask;
        public Task NoActiveTasksDuringWorkingHours(Subscriber subscriber) => Task.CompletedTask;
        public Task ActiveTaskOutsideOfWorkingHours(Subscriber subscriber, ActiveTasksInfo activeTasksInfo) => Task.CompletedTask;
        public Task MoreThanSingleTaskIsActive(Subscriber subscriber, ActiveTasksInfo activeTasksInfo)
        {
            DuplicateTaskAlerts++;
            return Task.CompletedTask;
        }
        public Task Ping(Subscriber subscriber) => Task.CompletedTask;
        public Task SendTimeReport(Subscriber subscriber, TimeReport timeReport) => Task.CompletedTask;
        public Task SendDetailedTimeReport(Subscriber subscriber, TimeReport timeReport, double offsetThreshold, bool includeSummary = true) => Task.CompletedTask;
        public Task Progress(Subscriber subscriber) => Task.CompletedTask;
        public Task ActiveTasks(Subscriber subscriber, ActiveTasksInfo activeTasksInfo) => Task.CompletedTask;
        public Task ActivePullRequests(Subscriber subscriber, ActivePullRequestsInfo activePullRequestsInfo) => Task.CompletedTask;
        public Task DetailedPullRequests(Subscriber subscriber, IReadOnlyList<PrDetailedInfo> pullRequests) => Task.CompletedTask;
        public Task ActivePullRequestsReminder(Subscriber subscriber, ActivePullRequestsInfo activePullRequestsInfo) => Task.CompletedTask;
        public Task ActivePullRequestsApprovalRequest(Subscriber subscriber, ActivePullRequestsInfo activePullRequestsInfo) => Task.CompletedTask;
        public Task IncorrectEmail(long chatId) => Task.CompletedTask;
        public Task EmailUpdated(Subscriber subscriber) => Task.CompletedTask;
        public Task NoEmail(long chatId) => Task.CompletedTask;
        public Task AccountVerified(Subscriber subscriber) => Task.CompletedTask;
        public Task CouldNotVerifyAccount(Subscriber subscriber) => Task.CompletedTask;
        public Task Typing(long chatId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AnswerCallbackQuery(string callbackQueryId, string text = null!, CancellationToken cancellationToken = default)
        {
            AnsweredCallbacks.Add(callbackQueryId);
            return Task.CompletedTask;
        }
        public Task RequestEmail(long chatId) => Task.CompletedTask;
        public Task Respond(long chatId, string message)
        {
            Responses.Add(message);
            return Task.CompletedTask;
        }
        public Task SendHtmlMessage(long chatId, string html, InlineKeyboardMarkup replyMarkup = null!)
        {
            Responses.Add(html);
            return Task.CompletedTask;
        }
        public Task DeleteMessageSafe(long chatId, int messageId) => Task.CompletedTask;
        public Task AccountInfo(Subscriber subscriber) => Task.CompletedTask;
    }
}
