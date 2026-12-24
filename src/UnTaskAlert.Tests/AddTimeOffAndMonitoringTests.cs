using System;
using System.Collections.Generic;
using System.Linq;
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

namespace UnTaskAlert.Tests;

[TestClass]
public sealed class AddTimeOffAndMonitoringTests
{
    [TestMethod]
    public void GetUpcomingWorkdays_SkipsWeekendsAndReturnsRequestedCount()
    {
        // Thursday 2026-12-24
        var days = AddTimeOff.GetUpcomingWorkdays(new DateTime(2026, 12, 24), count: 8);

        Assert.AreEqual(8, days.Count);
        Assert.IsTrue(days.All(d => d.DayOfWeek != DayOfWeek.Saturday && d.DayOfWeek != DayOfWeek.Sunday));
        Assert.AreEqual(new DateTime(2026, 12, 24), days[0]);
        Assert.AreEqual(new DateTime(2026, 12, 25), days[1]);
        Assert.AreEqual(new DateTime(2026, 12, 28), days[2]); // skips Sat 26, Sun 27
        Assert.AreEqual(new DateTime(2027, 01, 04), days[7]);
    }

    [TestMethod]
    public async Task AddTimeOff_InteractiveButtonFlow_SelectsDayThenHours()
    {
        var now = new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);
        var notifier = new FakeNotifier();
        var db = new FakeDbAccessor();
        db.Subscribers["42"] = new Subscriber
        {
            TelegramId = "42",
            Email = "dev@contoso.com",
            IsVerified = true,
            HoursPerDay = 8,
        };

        var processor = CreateCommandProcessor(notifier, db, now);

        // Step 1: /addtimeoff -> day picker keyboard
        await processor.Process(new Update
        {
            Message = new Message { Chat = new Chat { Id = 42 }, Text = "/addtimeoff" },
        }, NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(1, notifier.Keyboards.Count);
        var dayButtons = notifier.Keyboards[0].InlineKeyboard.SelectMany(r => r).ToList();
        Assert.AreEqual(8, dayButtons.Count);
        Assert.AreEqual("/addtimeoff 2026-12-24", dayButtons[0].CallbackData);
        Assert.AreEqual("/addtimeoff 2026-12-28", dayButtons[2].CallbackData);
        Assert.AreEqual(1, db.Subscribers["42"].ActiveWorkflowStep);

        // Step 2: click Monday 2026-12-28 -> hours picker keyboard
        await processor.Process(new Update
        {
            CallbackQuery = new CallbackQuery
            {
                Id = "cb-day",
                Data = "/addtimeoff 2026-12-28",
                Message = new Message { Chat = new Chat { Id = 42 } },
            },
        }, NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(2, notifier.Keyboards.Count);
        var hourButtons = notifier.Keyboards[1].InlineKeyboard.SelectMany(r => r).ToList();
        Assert.IsTrue(hourButtons.Any(b => b.CallbackData == "/addtimeoff 2026-12-28 8"));
        Assert.IsTrue(hourButtons.Any(b => b.CallbackData == "/addtimeoff 2026-12-28 4"));
        Assert.AreEqual(2, db.Subscribers["42"].ActiveWorkflowStep);
        Assert.AreEqual("2026-12-28", db.Subscribers["42"].ActiveWorkflowData);

        // Step 3: click Full day (8h) -> saves TimeOff and finishes workflow
        await processor.Process(new Update
        {
            CallbackQuery = new CallbackQuery
            {
                Id = "cb-hours",
                Data = "/addtimeoff 2026-12-28 8",
                Message = new Message { Chat = new Chat { Id = 42 } },
            },
        }, NullLogger.Instance, CancellationToken.None);

        var sub = db.Subscribers["42"];
        Assert.IsNull(sub.ActiveWorkflowName);
        Assert.IsNotNull(sub.TimeOff);
        Assert.AreEqual(1, sub.TimeOff.Count);
        Assert.AreEqual(new DateTime(2026, 12, 28), sub.TimeOff[0].Date);
        Assert.AreEqual(8, sub.TimeOff[0].HoursOff);
        StringAssert.Contains(notifier.Responses.Last(), "muted");
    }

    [TestMethod]
    public async Task AddTimeOff_InteractiveManualTextFlow_AcceptsCustomDateAndHours()
    {
        var now = new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);
        var notifier = new FakeNotifier();
        var db = new FakeDbAccessor();
        db.Subscribers["42"] = new Subscriber
        {
            TelegramId = "42",
            Email = "dev@contoso.com",
            IsVerified = true,
            HoursPerDay = 8,
        };

        var processor = CreateCommandProcessor(notifier, db, now);

        await processor.Process(new Update
        {
            Message = new Message { Chat = new Chat { Id = 42 }, Text = "/addtimeoff" },
        }, NullLogger.Instance, CancellationToken.None);

        // Clear in-memory ActiveWorkflow to verify Cosmos persistence restoration
        db.Subscribers["42"].ActiveWorkflow = null;

        await processor.Process(new Update
        {
            Message = new Message { Chat = new Chat { Id = 42 }, Text = "15/01/2027" },
        }, NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(2, db.Subscribers["42"].ActiveWorkflowStep);
        Assert.AreEqual("2027-01-15", db.Subscribers["42"].ActiveWorkflowData);

        db.Subscribers["42"].ActiveWorkflow = null;

        await processor.Process(new Update
        {
            Message = new Message { Chat = new Chat { Id = 42 }, Text = "6" },
        }, NullLogger.Instance, CancellationToken.None);

        var sub = db.Subscribers["42"];
        Assert.IsNull(sub.ActiveWorkflowName);
        Assert.AreEqual(1, sub.TimeOff.Count);
        Assert.AreEqual(new DateTime(2027, 01, 15), sub.TimeOff[0].Date);
        Assert.AreEqual(6, sub.TimeOff[0].HoursOff);
    }

    [TestMethod]
    public async Task AddTimeOff_DirectArguments_RemainBackwardsCompatible()
    {
        var now = new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);
        var notifier = new FakeNotifier();
        var db = new FakeDbAccessor();
        db.Subscribers["42"] = new Subscriber
        {
            TelegramId = "42",
            Email = "dev@contoso.com",
            IsVerified = true,
            HoursPerDay = 8,
        };

        var processor = CreateCommandProcessor(notifier, db, now);

        await processor.Process(new Update
        {
            Message = new Message { Chat = new Chat { Id = 42 }, Text = "/addtimeoff 8" },
        }, NullLogger.Instance, CancellationToken.None);

        var sub = db.Subscribers["42"];
        Assert.IsNull(sub.ActiveWorkflowName);
        Assert.AreEqual(1, sub.TimeOff.Count);
        Assert.AreEqual(now.LocalDateTime.Date, sub.TimeOff[0].Date);
        Assert.AreEqual(8, sub.TimeOff[0].HoursOff);
    }

    [TestMethod]
    public async Task MonitoringService_FullDayTimeOff_SuppressesAllAlertsLikeSnooze()
    {
        // Wednesday 12:00 UTC, working hours 09:00-18:00 UTC, 0 active tasks -> normally triggers NoActiveTasks alert
        var now = new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero);
        var notifier = new FakeNotifier();
        var backlog = new FakeBacklogAccessor();
        var db = new FakeDbAccessor();
        var service = new MonitoringService(notifier, backlog, new FakePrAccessor(), db, new FakeConnectionProvider(), new FixedTimeProvider(now));

        var subscriber = new Subscriber
        {
            TelegramId = "123",
            Email = "dev@contoso.com",
            IsVerified = true,
            HoursPerDay = 8,
            StartWorkingHoursUtc = TimeSpan.FromHours(9),
            EndWorkingHoursUtc = TimeSpan.FromHours(18),
            TimeOff = [new TimeOff { Date = new DateTime(2026, 03, 18), HoursOff = 8 }],
        };

        await service.PerformMonitoringForAll([subscriber], "https://dev.azure.com/org", "pat", NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(0, notifier.NoActiveTasksAlerts);
        Assert.AreEqual(0, notifier.OutsideHoursAlerts);
        Assert.AreEqual(0, notifier.DuplicateTaskAlerts);
        Assert.AreEqual(0, db.UpsertCalls);
    }

    [TestMethod]
    public async Task MonitoringService_PartialDayTimeOff_StillSendsAlerts()
    {
        // Wednesday 12:00 UTC, working hours 09:00-18:00 UTC, 0 active tasks, only 4h time off -> still alerts
        var now = new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero);
        var notifier = new FakeNotifier();
        var backlog = new FakeBacklogAccessor();
        var db = new FakeDbAccessor();
        var service = new MonitoringService(notifier, backlog, new FakePrAccessor(), db, new FakeConnectionProvider(), new FixedTimeProvider(now));

        var subscriber = new Subscriber
        {
            TelegramId = "123",
            Email = "dev@contoso.com",
            IsVerified = true,
            HoursPerDay = 8,
            StartWorkingHoursUtc = TimeSpan.FromHours(9),
            EndWorkingHoursUtc = TimeSpan.FromHours(18),
            TimeOff = [new TimeOff { Date = new DateTime(2026, 03, 18), HoursOff = 4 }],
        };

        await service.PerformMonitoringForAll([subscriber], "https://dev.azure.com/org", "pat", NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(1, notifier.NoActiveTasksAlerts);
        Assert.AreEqual(1, db.UpsertCalls);
    }

    [TestMethod]
    public async Task MonitoringService_FullDayTimeOffOnDifferentDay_StillSendsAlertsToday()
    {
        var now = new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero);
        var notifier = new FakeNotifier();
        var backlog = new FakeBacklogAccessor();
        var db = new FakeDbAccessor();
        var service = new MonitoringService(notifier, backlog, new FakePrAccessor(), db, new FakeConnectionProvider(), new FixedTimeProvider(now));

        var subscriber = new Subscriber
        {
            TelegramId = "123",
            Email = "dev@contoso.com",
            IsVerified = true,
            HoursPerDay = 8,
            StartWorkingHoursUtc = TimeSpan.FromHours(9),
            EndWorkingHoursUtc = TimeSpan.FromHours(18),
            TimeOff = [new TimeOff { Date = new DateTime(2026, 03, 19), HoursOff = 8 }],
        };

        await service.PerformMonitoringForAll([subscriber], "https://dev.azure.com/org", "pat", NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(1, notifier.NoActiveTasksAlerts);
        Assert.AreEqual(1, db.UpsertCalls);
    }

    private static CommandProcessor CreateCommandProcessor(FakeNotifier notifier, FakeDbAccessor db, DateTimeOffset now)
    {
        var services = new ServiceCollection();
        services.AddSingleton<INotifier>(notifier);
        services.AddSingleton<IReportingService>(new FakeReportingService());
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(now));
        var provider = services.BuildServiceProvider();

        return new CommandProcessor(
            notifier,
            db,
            new PinGenerator(),
            Options.Create(new Config()),
            provider,
            [new AddTimeOff()]);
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
        public Dictionary<string, ActiveTasksInfo> AllActiveTasks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<ActiveTasksInfo> GetActiveWorkItems(VssConnection connection, string username, ILogger log) =>
            Task.FromResult(AllActiveTasks.TryGetValue(username, out var info)
                ? info
                : new ActiveTasksInfo { User = username, ActiveTaskCount = 0, TasksInfo = [] });

        public Task<Dictionary<string, ActiveTasksInfo>> GetAllActiveWorkItems(VssConnection connection, ILogger log) =>
            Task.FromResult(AllActiveTasks);

        public Task<List<int>> GetWorkItemsForPeriod(VssConnection connection, string username, DateTime dateTime, DateTime? dateTo, ILogger log) =>
            Task.FromResult(new List<int>());

        public Task<IList<WorkItem>> GetWorkItemsById(VssConnection connection, List<int> workItemsIds, WorkItemExpand expand = WorkItemExpand.Fields) =>
            Task.FromResult<IList<WorkItem>>([]);

        public Task<IList<WorkItemUpdate>> GetWorkItemUpdates(VssConnection connection, int workItemId) =>
            Task.FromResult<IList<WorkItemUpdate>>([]);

        public Task<TimeSpan> GetWorkItemActiveTime(VssConnection connection, int workItemId) =>
            Task.FromResult(TimeSpan.FromHours(1));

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
            Subscribers.Remove(subscriber.TelegramId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeReportingService : IReportingService
    {
        public Task CreateWorkHoursReport(Subscriber subscriber, string url, string token, DateTime startDate, ILogger log, DateTime? endDate = null) => Task.CompletedTask;
        public Task<ActiveTasksInfo> ActiveTasksReport(Subscriber subscriber, string url, string token, DateTime startDate, ILogger log) => Task.FromResult(new ActiveTasksInfo());
        public Task<ActivePullRequestsInfo> ActivePullRequestsReport(Subscriber subscriber, string url, string token, ILogger log) => Task.FromResult(new ActivePullRequestsInfo());
        public Task<ActivePullRequestsInfo> ActivePullRequestsApprovalRequestReport(Subscriber subscriber, string url, string token, ILogger log) => Task.FromResult(new ActivePullRequestsInfo());
        public Task CreateHealthCheckReport(Subscriber subscriber, string url, string token, DateTime startDate, double threshold, ILogger log) => Task.CompletedTask;
        public Task CreateStandupReport(Subscriber subscriber, string url, string token, ILogger log) => Task.CompletedTask;
        public Task StoryInfoReport(Subscriber subscriber, string url, string token, int storyId, ILogger log) => Task.CompletedTask;
    }

    private sealed class FakeNotifier : INotifier
    {
        public int NoActiveTasksAlerts { get; private set; }
        public int OutsideHoursAlerts { get; private set; }
        public int DuplicateTaskAlerts { get; private set; }
        public List<string> Responses { get; } = [];
        public List<InlineKeyboardMarkup> Keyboards { get; } = [];

        public Task Instruction(Subscriber subscriber) => Task.CompletedTask;
        public Task NoActiveTasksDuringWorkingHours(Subscriber subscriber)
        {
            NoActiveTasksAlerts++;
            return Task.CompletedTask;
        }
        public Task ActiveTaskOutsideOfWorkingHours(Subscriber subscriber, ActiveTasksInfo activeTasksInfo)
        {
            OutsideHoursAlerts++;
            return Task.CompletedTask;
        }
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
        public Task AnswerCallbackQuery(string callbackQueryId, string text = null!, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RequestEmail(long chatId) => Task.CompletedTask;
        public Task Respond(long chatId, string message)
        {
            Responses.Add(message);
            return Task.CompletedTask;
        }
        public Task SendHtmlMessage(long chatId, string html, InlineKeyboardMarkup replyMarkup = null!)
        {
            Responses.Add(html);
            if (replyMarkup != null)
            {
                Keyboards.Add(replyMarkup);
            }
            return Task.CompletedTask;
        }
        public Task DeleteMessageSafe(long chatId, int messageId) => Task.CompletedTask;
        public Task AccountInfo(Subscriber subscriber) => Task.CompletedTask;
    }
}
