using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot.Types.ReplyMarkups;
using UnTaskAlert.Commands.Workflow;
using UnTaskAlert.Core.Models;
using UnTaskAlert.Models;

namespace UnTaskAlert.Tests;

[TestClass]
public sealed class SnoozeAlertWorkflowTests
{
    [TestMethod]
    [DataRow("30", 30 * 60)]
    [DataRow("0", 0)]
    [DataRow("1.5", 90)]
    [DataRow("1,5", 90)]
    [DataRow("8h 30m", 8 * 3600 + 30 * 60)]
    [DataRow("8h30m", 8 * 3600 + 30 * 60)]
    [DataRow("8 h 30 m", 8 * 3600 + 30 * 60)]
    [DataRow("3d", 3 * 86400)]
    [DataRow("3D", 3 * 86400)]
    [DataRow("1d 2h 30m", 86400 + 2 * 3600 + 30 * 60)]
    [DataRow("2w", 14 * 86400)]
    [DataRow("1w 2d", 9 * 86400)]
    [DataRow("90s", 90)]
    [DataRow("1.5h", 5400)]
    [DataRow("1,5h", 5400)]
    [DataRow("0.5d", 43200)]
    [DataRow("2horas 15min", 2 * 3600 + 15 * 60)]
    [DataRow("3días", 3 * 86400)]
    [DataRow("1semana", 7 * 86400)]
    [DataRow("0h", 0)]
    public void TryParseDuration_ValidInputs_ReturnsExpectedTimeSpan(string rawArgs, int expectedSeconds)
    {
        var ok = SnoozeAlertWorkflow.TryParseDuration(rawArgs, out var duration);

        Assert.IsTrue(ok, $"Expected '{rawArgs}' to parse successfully.");
        Assert.AreEqual(TimeSpan.FromSeconds(expectedSeconds), duration);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("-5")]
    [DataRow("-2h")]
    [DataRow("abc")]
    [DataRow("8x")]
    [DataRow("8h foo")]
    [DataRow("8h 30")]
    [DataRow("400d")]
    [DataRow("999999999")]
    public void TryParseDuration_InvalidInputs_ReturnsFalse(string rawArgs)
    {
        var ok = SnoozeAlertWorkflow.TryParseDuration(rawArgs, out _);

        Assert.IsFalse(ok, $"Expected '{rawArgs}' to fail parsing.");
    }

    [TestMethod]
    public async Task Step_NoArgs_DefaultsTo30Minutes()
    {
        var now = new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero);
        var (workflow, notifier, subscriber) = CreateWorkflow(now);

        await workflow.Step("/snooze", subscriber, 42, CancellationToken.None);

        Assert.AreEqual(now.UtcDateTime.AddMinutes(30), subscriber.SnoozeAlertsUntil);
        Assert.AreEqual(1, notifier.Responses.Count);
        StringAssert.Contains(notifier.Responses[0], "12:30");
    }

    [TestMethod]
    public async Task Step_HoursAndMinutes_SetsExpectedSnoozeUntil()
    {
        var now = new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero);
        var (workflow, notifier, subscriber) = CreateWorkflow(now);

        await workflow.Step("/snooze 8h 30m", subscriber, 42, CancellationToken.None);

        Assert.AreEqual(now.UtcDateTime.AddHours(8).AddMinutes(30), subscriber.SnoozeAlertsUntil);
        Assert.AreEqual(1, notifier.Responses.Count);
        StringAssert.Contains(notifier.Responses[0], "20:30");
    }

    [TestMethod]
    public async Task Step_Days_SetsExpectedSnoozeUntil()
    {
        var now = new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero);
        var (workflow, notifier, subscriber) = CreateWorkflow(now);

        await workflow.Step("/snooze 3d", subscriber, 42, CancellationToken.None);

        Assert.AreEqual(now.UtcDateTime.AddDays(3), subscriber.SnoozeAlertsUntil);
        Assert.AreEqual(1, notifier.Responses.Count);
        StringAssert.Contains(notifier.Responses[0], "Saturday 21 March 2026 12:00");
    }

    [TestMethod]
    public async Task Step_Zero_ResumesAlerts()
    {
        var now = new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero);
        var (workflow, notifier, subscriber) = CreateWorkflow(now);

        await workflow.Step("/snooze 0", subscriber, 42, CancellationToken.None);

        Assert.AreEqual(now.UtcDateTime, subscriber.SnoozeAlertsUntil);
        Assert.AreEqual(1, notifier.Responses.Count);
        Assert.AreEqual("Alerts are no longer snoozed.", notifier.Responses[0]);
    }

    [TestMethod]
    public async Task Step_InvalidDuration_DoesNotModifySubscriberAndExplainsUsage()
    {
        var now = new DateTimeOffset(2026, 03, 18, 12, 0, 0, TimeSpan.Zero);
        var (workflow, notifier, subscriber) = CreateWorkflow(now);

        await workflow.Step("/snooze 3z", subscriber, 42, CancellationToken.None);

        Assert.IsNull(subscriber.SnoozeAlertsUntil);
        Assert.AreEqual(1, notifier.Responses.Count);
        StringAssert.Contains(notifier.Responses[0], "8h 30m");
        StringAssert.Contains(notifier.Responses[0], "3d");
    }

    private static (SnoozeAlertWorkflow Workflow, FakeNotifier Notifier, Subscriber Subscriber) CreateWorkflow(DateTimeOffset utcNow)
    {
        var notifier = new FakeNotifier();
        var services = new ServiceCollection();
        services.AddSingleton<INotifier>(notifier);
        services.AddSingleton<IReportingService>(new FakeReportingService());
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(utcNow));
        var provider = services.BuildServiceProvider();

        var workflow = new SnoozeAlertWorkflow();
        workflow.Inject(provider, new Config(), NullLogger.Instance);

        var subscriber = new Subscriber
        {
            TelegramId = "42",
            Email = "dev@contoso.com",
            IsVerified = true,
        };

        return (workflow, notifier, subscriber);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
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
        public List<string> Responses { get; } = [];

        public Task Instruction(Subscriber subscriber) => Task.CompletedTask;
        public Task NoActiveTasksDuringWorkingHours(Subscriber subscriber) => Task.CompletedTask;
        public Task ActiveTaskOutsideOfWorkingHours(Subscriber subscriber, ActiveTasksInfo activeTasksInfo) => Task.CompletedTask;
        public Task MoreThanSingleTaskIsActive(Subscriber subscriber, ActiveTasksInfo activeTasksInfo) => Task.CompletedTask;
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
        public Task SendHtmlMessage(long chatId, string html, InlineKeyboardMarkup replyMarkup = null!) => Task.CompletedTask;
        public Task DeleteMessageSafe(long chatId, int messageId) => Task.CompletedTask;
        public Task AccountInfo(Subscriber subscriber) => Task.CompletedTask;
    }
}
