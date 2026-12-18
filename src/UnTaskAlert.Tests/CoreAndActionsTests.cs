using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.TeamFoundation.SourceControl.WebApi;
using Microsoft.VisualStudio.Services.WebApi;
using Telegram.Bot.Types.ReplyMarkups;
using UnTaskAlert.Commands.Workflow;
using UnTaskAlert.Core.Models;
using UnTaskAlert.Core.Services;
using UnTaskAlert.Models;

namespace UnTaskAlert.Tests;

[TestClass]
public sealed class CoreAndActionsTests
{
    [TestMethod]
    public void HoursHelper_QuarterRounding_WorksAsExpected()
    {
        Assert.AreEqual(2.00, HoursHelper.RoundDownQuarter(2.18), 0.001);
        Assert.AreEqual(2.25, HoursHelper.RoundUpQuarter(2.18), 0.001);
        Assert.AreEqual(2.25, HoursHelper.RoundNearestQuarter(2.18), 0.001);
        Assert.AreEqual(0.25, HoursHelper.RoundDownQuarter(0.05), 0.001);
        Assert.AreEqual(0.25, HoursHelper.RoundNearestQuarter(0.05), 0.001);
    }

    [TestMethod]
    public void HoursHelper_TryParseHours_AcceptsDotCommaAndSuffix()
    {
        Assert.IsTrue(HoursHelper.TryParseHours("3.25", out var h1));
        Assert.AreEqual(3.25, h1, 0.001);

        Assert.IsTrue(HoursHelper.TryParseHours("2,5h", out var h2));
        Assert.AreEqual(2.5, h2, 0.001);

        Assert.IsFalse(HoursHelper.TryParseHours("0", out _));
        Assert.IsFalse(HoursHelper.TryParseHours("-1.5", out _));
        Assert.IsFalse(HoursHelper.TryParseHours("25", out _));
        Assert.IsFalse(HoursHelper.TryParseHours("abc", out _));
    }

    [TestMethod]
    public void HoursHelper_BuildCloseSuggestions_AccountsForTimeOffAndDailyTarget()
    {
        // Target 8h, 2h time off -> effective target 6h. Already completed 4.25h -> remaining 1.75h.
        var suggestions = HoursHelper.BuildCloseSuggestions(
            rawActiveHours: 1.40,
            todayCompletedHours: 4.25,
            dailyTargetHours: 8.0,
            todayTimeOffHours: 2.0);

        Assert.AreEqual(1.25, suggestions.RoundDownQuarter, 0.001);
        Assert.AreEqual(1.50, suggestions.RoundUpQuarter, 0.001);
        Assert.AreEqual(6.0, suggestions.DailyProgress.EffectiveTargetHours, 0.001);
        Assert.AreEqual(1.75, suggestions.DailyProgress.RemainingHours, 0.001);
        Assert.AreEqual(1.75, suggestions.RemainingToTargetQuarter!.Value, 0.001);
    }

    [TestMethod]
    public void HoursHelper_BuildChildTaskTitle_FollowsUserConvention()
    {
        var title = HoursHelper.BuildChildTaskTitle(
            621991,
            "User Story",
            @"MeetingChannel\eAPG",
            "[eAPG] - [AdvSec] Exposed credentials");

        Assert.AreEqual("US 621991 - eAPG - [AdvSec] Exposed credentials", title);

        var bugTitle = HoursHelper.BuildChildTaskTitle(
            618863,
            "Bug",
            @"MeetingChannel\eAPG",
            "Fix crash",
            "Custom fix");

        Assert.AreEqual("Bug 618863 - eAPG - Custom fix", bugTitle);
    }

    [TestMethod]
    public void AesGcmPatProtector_RoundTripAndWrongKey()
    {
        var protector = new AesGcmPatProtector("super-secret-master-key-123");
        Assert.IsTrue(protector.IsConfigured);

        var encrypted1 = protector.Protect("my-ado-pat-token-value");
        var encrypted2 = protector.Protect("my-ado-pat-token-value");

        Assert.AreNotEqual(encrypted1, encrypted2);
        Assert.AreEqual("my-ado-pat-token-value", protector.Unprotect(encrypted1));
        Assert.AreEqual("my-ado-pat-token-value", protector.Unprotect(encrypted2));

        var wrongKeyProtector = new AesGcmPatProtector("different-key");
        Assert.Throws<CryptographicException>(() => wrongKeyProtector.Unprotect(encrypted1));
    }

    [TestMethod]
    public void PrThreadAnalyzer_DetectsSonarCopilotAndApprovalStatus()
    {
        var reviewers = new List<IdentityRefWithVote>
        {
            new() { DisplayName = "Alice", Vote = 10, IsRequired = true },
            new() { DisplayName = "Bob", Vote = 0, IsRequired = false }
        };

        var (status, approvedCount, totalReviewers, pending) = PrThreadAnalyzer.AnalyzeReviewers(reviewers);
        Assert.AreEqual(PrApprovalStatus.Approved, status);
        Assert.AreEqual(1, approvedCount);
        Assert.AreEqual(2, totalReviewers);
        CollectionAssert.AreEqual(new[] { "Bob" }, pending);

        var threads = new List<GitPullRequestCommentThread>
        {
            new()
            {
                Status = CommentThreadStatus.Active,
                Comments = [new Comment { Author = new IdentityRef { DisplayName = "SonarCloud" }, Content = "Code smell detected", CommentType = CommentType.Text }]
            },
            new()
            {
                Status = CommentThreadStatus.Active,
                Comments = [new Comment { Author = new IdentityRef { DisplayName = "GitHub Copilot" }, Content = "Consider null check", CommentType = CommentType.Text }]
            },
            new()
            {
                Status = CommentThreadStatus.Active,
                Comments = [new Comment { Author = new IdentityRef { DisplayName = "Alice" }, Content = "Rename variable", CommentType = CommentType.Text }]
            },
            new()
            {
                Status = CommentThreadStatus.Fixed,
                Comments = [new Comment { Author = new IdentityRef { DisplayName = "SonarCloud" }, Content = "Already fixed", CommentType = CommentType.Text }]
            },
            new()
            {
                Status = CommentThreadStatus.Active,
                Comments = [new Comment { Author = new IdentityRef { DisplayName = "System" }, Content = "Policy updated", CommentType = CommentType.System }]
            }
        };

        var (activeTotal, sonarCount, copilotCount, humanCount) = PrThreadAnalyzer.AnalyzeThreads(threads);
        Assert.AreEqual(3, activeTotal);
        Assert.AreEqual(1, sonarCount);
        Assert.AreEqual(1, copilotCount);
        Assert.AreEqual(1, humanCount);
    }

    [TestMethod]
    public async Task CloseTaskWorkflow_WithExplicitHours_ClosesSingleActiveTask()
    {
        var fakeAction = new FakeWorkItemActionService
        {
            ActiveTasks = [new WorkItemSummary { Id = 627566, Title = "US 621991 - eAPG - Task", ActiveHours = 3.1 }],
            TodayCompletedHours = 4.75
        };
        var notifier = new StubNotifier();
        var workflow = CreateWorkflow<CloseTaskWorkflow>(notifier, fakeAction);
        var subscriber = new Subscriber { TelegramId = "10", Email = "dev@contoso.com", IsVerified = true, HoursPerDay = 8 };

        var result = await workflow.Step("/close 3.25", subscriber, 10, CancellationToken.None);

        Assert.AreEqual(WorkflowResult.Finished, result);
        Assert.AreEqual(627566, fakeAction.LastClosedTaskId);
        Assert.AreEqual(3.25, fakeAction.LastClosedHours, 0.001);
        Assert.IsTrue(notifier.HtmlMessages.Any(m => m.Contains("Closed") && m.Contains("3.25h")));
    }

    [TestMethod]
    public async Task CloseTaskWorkflow_WithMultipleActiveTasks_ListsOldestFirst()
    {
        var fakeAction = new FakeWorkItemActionService
        {
            ActiveTasks =
            [
                new WorkItemSummary { Id = 1001, Title = "Older task", ActiveHours = 2.5, ActiveSinceUtc = DateTime.UtcNow.AddHours(-3) },
                new WorkItemSummary { Id = 1002, Title = "Newer task", ActiveHours = 0.2, ActiveSinceUtc = DateTime.UtcNow.AddMinutes(-10) }
            ]
        };
        var notifier = new StubNotifier();
        var workflow = CreateWorkflow<CloseTaskWorkflow>(notifier, fakeAction);
        var subscriber = new Subscriber { TelegramId = "10", Email = "dev@contoso.com", IsVerified = true, HoursPerDay = 8 };

        var result = await workflow.Step("/close", subscriber, 10, CancellationToken.None);

        Assert.AreEqual(WorkflowResult.Finished, result);
        Assert.IsNull(fakeAction.LastClosedTaskId);
        Assert.IsTrue(notifier.HtmlMessages.Any(m => m.Contains("2 active tasks") && m.Contains("oldest")));
        Assert.IsNotNull(notifier.LastMarkup);
        var firstCallback = notifier.LastMarkup.InlineKeyboard.First().First().CallbackData;
        Assert.AreEqual("/close 1001", firstCallback);
    }

    [TestMethod]
    public async Task SetPatWorkflow_DeletesUserMessageAndStoresEncryptedPat()
    {
        var fakeAction = new FakeWorkItemActionService { ConnectionValid = true };
        var notifier = new StubNotifier();
        var protector = new AesGcmPatProtector("test-encryption-key");
        var workflow = CreateWorkflow<SetPatWorkflow>(notifier, fakeAction, protector);
        var subscriber = new Subscriber { TelegramId = "10", Email = "dev@contoso.com", IsVerified = true };

        var step0 = await workflow.Step("/setpat", subscriber, 10, CancellationToken.None);
        Assert.AreEqual(WorkflowResult.Continue, step0);

        subscriber.LastIncomingMessageId = 999;
        var step1 = await workflow.Step("valid-pat-token-123456", subscriber, 10, CancellationToken.None);
        Assert.AreEqual(WorkflowResult.Finished, step1);
        CollectionAssert.Contains(notifier.DeletedMessageIds, 999);
        Assert.IsFalse(string.IsNullOrWhiteSpace(subscriber.EncryptedPersonalAccessToken));
        Assert.AreEqual("valid-pat-token-123456", protector.Unprotect(subscriber.EncryptedPersonalAccessToken!));
    }

    [TestMethod]
    public async Task CommandProcessor_CallbackWhileSameWorkflowAtStep1_ResetsStepAndExecutesCallback()
    {
        var fakeAction = new FakeWorkItemActionService
        {
            ActiveTasks = [new WorkItemSummary { Id = 621546, Title = "US 621061 - eAPG", ActiveHours = 2.81 }]
        };
        var notifier = new StubNotifier();
        var services = new ServiceCollection();
        services.AddSingleton<INotifier>(notifier);
        services.AddSingleton<IReportingService>(new DummyReportingService());
        services.AddSingleton<IWorkItemActionService>(fakeAction);
        services.AddSingleton<IAzureDevOpsConnectionProvider>(new DummyConnectionProvider());
        services.AddSingleton<ISubscriberTokenResolver>(new DummyTokenResolver());
        services.AddSingleton<IPatProtector>(new AesGcmPatProtector("test-key"));
        using var provider = services.BuildServiceProvider();

        var db = new InMemoryTestDb();
        db.Subscribers["10"] = new Subscriber
        {
            TelegramId = "10",
            Email = "dev@contoso.com",
            IsVerified = true,
            HoursPerDay = 8,
            ActiveWorkflowName = typeof(CloseTaskWorkflow).FullName,
            ActiveWorkflowStep = 1,
            ActiveWorkflowData = "621546",
            ActiveWorkflowExpirationUtc = DateTime.UtcNow.AddMinutes(5)
        };

        var processor = new CommandProcessor(
            notifier,
            db,
            new PinGenerator(),
            Options.Create(new Config { AzureDevOpsAddress = "https://dev.azure.com/org", AzureDevOpsAccessToken = "pat" }),
            provider,
            [new CloseTaskWorkflow()]);

        var callbackUpdate = new Telegram.Bot.Types.Update
        {
            CallbackQuery = new Telegram.Bot.Types.CallbackQuery
            {
                Id = "cb-1",
                Data = "/close 621546 2.75",
                Message = new Telegram.Bot.Types.Message { Chat = new Telegram.Bot.Types.Chat { Id = 10 } }
            }
        };

        await processor.Process(callbackUpdate, NullLogger.Instance, CancellationToken.None);

        Assert.AreEqual(621546, fakeAction.LastClosedTaskId);
        Assert.AreEqual(2.75, fakeAction.LastClosedHours, 0.001);
        Assert.IsNull(db.Subscribers["10"].ActiveWorkflowName);
    }

    [TestMethod]
    public async Task LocalJsonDbAccessor_CrudRoundTrip_PersistsAndDeletes()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"untaskalert_test_{Guid.NewGuid():N}", "subscribers.json");
        try
        {
            var db = new LocalJsonDbAccessor(tempFile, NullLogger<LocalJsonDbAccessor>.Instance);
            var sub = new Subscriber
            {
                TelegramId = "777",
                Email = "dev@contoso.com",
                IsVerified = true,
                HoursPerDay = 8,
                AzureDevOpsProjects = ["MeetingChannel"]
            };

            await db.AddOrUpdateSubscriber(sub, CancellationToken.None);

            var fetched = await db.GetSubscriberById("777", NullLogger.Instance);
            Assert.IsNotNull(fetched);
            Assert.AreEqual("dev@contoso.com", fetched.Email);
            Assert.AreEqual(1, (await db.GetSubscribers()).Count);

            await db.DeleteIfExists(sub);
            Assert.IsNull(await db.GetSubscriberById("777", NullLogger.Instance));
        }
        finally
        {
            var dir = Path.GetDirectoryName(tempFile);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static T CreateWorkflow<T>(
        INotifier notifier,
        IWorkItemActionService actionService,
        IPatProtector? protector = null) where T : CommandWorkflow, new()
    {
        var services = new ServiceCollection();
        services.AddSingleton(notifier);
        services.AddSingleton<IReportingService>(new DummyReportingService());
        services.AddSingleton(actionService);
        services.AddSingleton<IAzureDevOpsConnectionProvider>(new DummyConnectionProvider());
        services.AddSingleton<ISubscriberTokenResolver>(new DummyTokenResolver());
        services.AddSingleton<IPatProtector>(protector ?? new AesGcmPatProtector("default-test-key"));

        var provider = services.BuildServiceProvider();
        var wf = new T();
        wf.Inject(provider, new Config { AzureDevOpsAddress = "https://dev.azure.com/org", AzureDevOpsAccessToken = "pat" }, NullLogger.Instance);
        return wf;
    }

    private sealed class DummyTokenResolver : ISubscriberTokenResolver
    {
        public string ResolveToken(Subscriber subscriber) => "pat";
        public bool HasPersonalPat(Subscriber subscriber) => !string.IsNullOrWhiteSpace(subscriber.EncryptedPersonalAccessToken);
    }

    private sealed class InMemoryTestDb : IDbAccessor
    {
        public Dictionary<string, Subscriber> Subscribers { get; } = new();
        public Task AddOrUpdateSubscriber(Subscriber subscriber, CancellationToken cancellationToken) { Subscribers[subscriber.TelegramId] = subscriber; return Task.CompletedTask; }
        public Task<Subscriber> GetSubscriberById(string telegramId, ILogger logger) => Task.FromResult(Subscribers.TryGetValue(telegramId, out var s) ? s : null!);
        public Task<List<Subscriber>> GetSubscribers() => Task.FromResult(Subscribers.Values.ToList());
        public Task DeleteIfExists(Subscriber subscriber) { Subscribers.Remove(subscriber.TelegramId); return Task.CompletedTask; }
    }

    private sealed class DummyConnectionProvider : IAzureDevOpsConnectionProvider
    {
        public VssConnection GetConnection(string url, string token) => null!;
    }

    private sealed class DummyReportingService : IReportingService
    {
        public Task CreateWorkHoursReport(Subscriber subscriber, string url, string token, DateTime startDate, ILogger log, DateTime? endDate = null) => Task.CompletedTask;
        public Task<ActiveTasksInfo> ActiveTasksReport(Subscriber subscriber, string url, string token, DateTime startDate, ILogger log) => Task.FromResult(new ActiveTasksInfo());
        public Task<ActivePullRequestsInfo> ActivePullRequestsReport(Subscriber subscriber, string url, string token, ILogger log) => Task.FromResult(new ActivePullRequestsInfo());
        public Task<ActivePullRequestsInfo> ActivePullRequestsApprovalRequestReport(Subscriber subscriber, string url, string token, ILogger log) => Task.FromResult(new ActivePullRequestsInfo());
        public Task CreateHealthCheckReport(Subscriber subscriber, string url, string token, DateTime startDate, double threshold, ILogger log) => Task.CompletedTask;
        public Task CreateStandupReport(Subscriber subscriber, string url, string token, ILogger log) => Task.CompletedTask;
        public Task StoryInfoReport(Subscriber subscriber, string url, string token, int storyId, ILogger log) => Task.CompletedTask;
    }

    private sealed class FakeWorkItemActionService : IWorkItemActionService
    {
        public List<WorkItemSummary> ActiveTasks { get; set; } = [];
        public double TodayCompletedHours { get; set; }
        public bool ConnectionValid { get; set; } = true;
        public int? LastClosedTaskId { get; private set; }
        public double LastClosedHours { get; private set; }

        public Task<WorkItemSummary?> GetWorkItemSummaryAsync(VssConnection connection, string azureDevOpsAddress, int workItemId, CancellationToken ct = default) =>
            Task.FromResult<WorkItemSummary?>(ActiveTasks.FirstOrDefault(t => t.Id == workItemId));

        public Task<WorkItemSummary> AssignWorkItemAsync(VssConnection connection, string azureDevOpsAddress, int workItemId, string userEmail, CancellationToken ct = default) =>
            Task.FromResult(new WorkItemSummary { Id = workItemId, AssignedToEmail = userEmail });

        public Task<WorkItemSummary> CreateChildTaskAsync(VssConnection connection, string azureDevOpsAddress, CreateChildTaskRequest request, CancellationToken ct = default) =>
            Task.FromResult(new WorkItemSummary { Id = 700001, Title = request.Title, State = request.ActivateTask ? "Active" : "New" });

        public Task<WorkItemSummary> ActivateWorkItemAsync(VssConnection connection, string azureDevOpsAddress, int workItemId, bool alsoActivateParent = true, CancellationToken ct = default) =>
            Task.FromResult(new WorkItemSummary { Id = workItemId, State = "Active", Title = "Activated" });

        public Task<WorkItemSummary> CloseTaskAsync(VssConnection connection, string azureDevOpsAddress, int workItemId, double completedWorkHours, CancellationToken ct = default)
        {
            LastClosedTaskId = workItemId;
            LastClosedHours = completedWorkHours;
            TodayCompletedHours += completedWorkHours;
            return Task.FromResult(new WorkItemSummary { Id = workItemId, Title = "Closed task", State = "Closed", CompletedWork = completedWorkHours });
        }

        public Task<List<WorkItemSummary>> GetActiveTasksOrderedByOldestAsync(VssConnection connection, string azureDevOpsAddress, string userEmail, ILogger log, CancellationToken ct = default) =>
            Task.FromResult(ActiveTasks);

        public Task<List<WorkItemSummary>> GetNewTasksForUserAsync(VssConnection connection, string azureDevOpsAddress, string userEmail, ILogger log, CancellationToken ct = default) =>
            Task.FromResult(new List<WorkItemSummary>());

        public Task<List<WorkItemSummary>> GetUserBoardItemsAsync(VssConnection connection, string azureDevOpsAddress, string userEmail, IEnumerable<string>? projects, ILogger log, CancellationToken ct = default) =>
            Task.FromResult(new List<WorkItemSummary>());

        public Task<List<WorkItemSummary>> GetSharedQueryItemsAsync(VssConnection connection, string azureDevOpsAddress, string project, string queryPath, ILogger log, CancellationToken ct = default) =>
            Task.FromResult(new List<WorkItemSummary>());

        public Task<BoardColumnMoveResult> MoveToBoardColumnAsync(VssConnection connection, string project, string team, int workItemId, string targetColumn, ILogger log, CancellationToken ct = default) =>
            Task.FromResult(new BoardColumnMoveResult { Success = true, WorkItemId = workItemId, TargetColumn = targetColumn });

        public Task<double> GetTodayCompletedHoursAsync(VssConnection connection, string userEmail, DateTime localDate, ILogger log, CancellationToken ct = default) =>
            Task.FromResult(TodayCompletedHours);

        public Task<List<PrDetailedInfo>> GetDetailedPullRequestsAsync(VssConnection connection, string azureDevOpsAddress, string userEmail, IEnumerable<string> projectNames, bool includeReviewing, ILogger log, CancellationToken ct = default) =>
            Task.FromResult(new List<PrDetailedInfo>());

        public Task<bool> ValidateConnectionAsync(VssConnection connection, CancellationToken ct = default) =>
            Task.FromResult(ConnectionValid);
    }

    private sealed class StubNotifier : INotifier
    {
        public List<string> Responses { get; } = [];
        public List<string> HtmlMessages { get; } = [];
        public InlineKeyboardMarkup? LastMarkup { get; private set; }
        public List<int> DeletedMessageIds { get; } = [];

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
        public Task Respond(long chatId, string message) { Responses.Add(message); return Task.CompletedTask; }
        public Task SendHtmlMessage(long chatId, string html, InlineKeyboardMarkup replyMarkup = null!) { HtmlMessages.Add(html); LastMarkup = replyMarkup; return Task.CompletedTask; }
        public Task DeleteMessageSafe(long chatId, int messageId) { DeletedMessageIds.Add(messageId); return Task.CompletedTask; }
        public Task AccountInfo(Subscriber subscriber) => Task.CompletedTask;
    }
}
