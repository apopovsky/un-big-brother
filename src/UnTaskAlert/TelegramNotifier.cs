using System.Net;
using System.Text;
using Flurl;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using UnTaskAlert.Common;
using UnTaskAlert.Core.Models;
using UnTaskAlert.Models;
using UnTaskAlert.Reports;
using Task = System.Threading.Tasks.Task;

namespace UnTaskAlert;

public interface ITelegramBotProvider
{
    ITelegramBotClient Client { get; }
}

public class TelegramBotProvider(ITelegramBotClient client) : ITelegramBotProvider
{
    public ITelegramBotClient Client { get; } = Arg.NotNull(client, nameof(client));
}

public class TelegramNotifier : INotifier
{
    private const int MaxTelegramMessageLength = 3800;
    private readonly ILogger<TelegramNotifier> _logger;
    private readonly ITelegramBotClient _bot;
    private readonly string _devOpsAddress;

    private const string RequestEmailMessage = "👋 I'm here to help you track your time.\nFirst, please send me your work email address.";

    public TelegramNotifier(IOptions<Config> options, ITelegramBotProvider botProvider, ILogger<TelegramNotifier> logger)
    {
        _logger = logger;
        Arg.NotNull(options, nameof(options));

        _devOpsAddress = options.Value.AzureDevOpsAddress;
        _bot = botProvider.Client;
    }

    public async Task Instruction(Subscriber subscriber)
    {
        var text =
            "<b>🤖 UN Task Alert — Commands</b>\n\n" +
            "<b>⚡ Live Tracking &amp; Actions</b>\n" +
            "• /active — Active tasks &amp; elapsed time\n" +
            "• /close <code>[hours]</code> — Close active task (auto 0.25h suggestions or manual)\n" +
            "• /starttask <code>[id]</code> — Activate a pending New task (+ parent US)\n" +
            "• /newtask <code>[storyId]</code> — Create child task under a US/Bug\n" +
            "• /standup — Tasks since previous workday\n" +
            "• /snooze <code>[duration]</code> — Pause alerts (e.g. 30, 8h 30m, 3d; default 30m, 0 to resume)\n\n" +
            "<b>📊 Reports</b>\n" +
            "• /day <code>[from] [to]</code> — Today's summary &amp; detail\n" +
            "• /week <code>[from] [to]</code> — Current week stats\n" +
            "• /month <code>[month|from]</code> — Current month stats\n" +
            "• /year <code>[from] [to]</code> — Year stats\n" +
            "• /healthcheck <code>[threshold]</code> — Tasks with high Active vs Completed gap\n" +
            "• /storyinfo <code>&lt;id&gt;</code> — Active time for a User Story\n\n" +
            "<b>🔀 Pull Requests</b>\n" +
            "• /pr — Your open pull requests\n" +
            "• /prapproval — Copy-ready approval links\n\n" +
            "<b>⚙️ Account &amp; Settings</b>\n" +
            "• /info — View current settings &amp; time off\n" +
            "• /setsettings — Configure Workhours, HoursPerDay, Projects\n" +
            "• /setpat — Configure personal Azure DevOps PAT (read/write)\n" +
            "• /addtimeoff <code>[hours] [date]</code> — Add/remove time off (interactive or direct)\n" +
            "• /email — Update or verify work email\n" +
            "• /delete — Delete your account\n" +
            "• /abort — Cancel active multi-step command";

        await _bot.SendMessage(
            subscriber.TelegramId,
            text,
            parseMode: ParseMode.Html,
            replyMarkup: BuildQuickNavKeyboard());
    }

    public async Task NoActiveTasksDuringWorkingHours(Subscriber subscriber)
    {
        const string alertMessage =
            "⚠️ <b>No active tasks during working hours</b>\n\n" +
            "You don't have any task in <code>Active</code> state right now.\n" +
            "<i>Activate a task in Azure DevOps or snooze alerts below.</i>";

        await _bot.SendMessage(
            subscriber.TelegramId,
            alertMessage,
            parseMode: ParseMode.Html,
            replyMarkup: BuildNoActiveTaskKeyboard());
    }

    public async Task ActiveTaskOutsideOfWorkingHours(Subscriber subscriber, ActiveTasksInfo activeTasksInfo)
    {
        var sb = new StringBuilder();
        sb.AppendLine("🕒 <b>Active task outside working hours</b>");
        sb.AppendLine("<i>Doing some overtime, or forgot to pause?</i>");
        sb.AppendLine();

        foreach (var taskInfo in activeTasksInfo.TasksInfo)
        {
            sb.AppendLine(FormatSingleTaskHtml(taskInfo));
        }

        await _bot.SendMessage(
            subscriber.TelegramId,
            sb.ToString(),
            parseMode: ParseMode.Html,
            linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true },
            replyMarkup: BuildAlertActionsKeyboard());
    }

    public async Task MoreThanSingleTaskIsActive(Subscriber subscriber, ActiveTasksInfo activeTasksInfo)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"🚨 <b>{activeTasksInfo.ActiveTaskCount} tasks active at the same time</b>");
        sb.AppendLine("<i>Pause the ones you aren't currently working on to keep tracking accurate.</i>");
        sb.AppendLine();

        foreach (var taskInfo in activeTasksInfo.TasksInfo)
        {
            sb.AppendLine(FormatSingleTaskHtml(taskInfo));
        }

        await _bot.SendMessage(
            subscriber.TelegramId,
            sb.ToString(),
            parseMode: ParseMode.Html,
            linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true },
            replyMarkup: BuildAlertActionsKeyboard());
    }

    public async Task Ping(Subscriber subscriber)
    {
        await _bot.SendMessage(subscriber.TelegramId, "I'm alive ✅");
    }

    public async Task SendTimeReport(Subscriber subscriber, TimeReport timeReport)
    {
        var expectedNet = Math.Max(0, timeReport.Expected - timeReport.HoursOff);
        var delta = timeReport.TotalCompleted - expectedNet;
        var deltaSign = delta >= 0 ? "+" : string.Empty;
        var progressBar = BuildProgressBar(timeReport.TotalCompleted, expectedNet);
        var period = WebUtility.HtmlEncode(GetStatsPeriod(timeReport));

        var sb = new StringBuilder();
        sb.AppendLine($"📊 <b>Time Report — {period}</b>");
        sb.AppendLine();
        sb.AppendLine($"<code>{progressBar}</code>");
        sb.AppendLine();
        sb.AppendLine($"• <b>Completed:</b> <code>{timeReport.TotalCompleted:0.##}h</code> / <code>{expectedNet:0.##}h</code> ({deltaSign}{delta:0.##}h)");
        sb.AppendLine($"• <b>Active:</b> <code>{timeReport.TotalActive:0.##}h</code>  |  <b>Estimated:</b> <code>{timeReport.TotalEstimated:0.##}h</code>");
        if (timeReport.HoursOff > 0)
        {
            sb.AppendLine($"• <b>Hours off:</b> <code>{timeReport.HoursOff:0.##}h</code>");
        }

        var expectedHoursPerDay = subscriber.HoursPerDay == 0 ? 8 : subscriber.HoursPerDay;
        if (timeReport.StartDate.Date != timeReport.EndDate.Date && timeReport.WorkItemTimes.Any())
        {
            var dailySummary = GetDailyBreakdown(timeReport);
            if (dailySummary.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"<b>📅 Breakdown by Day (target {expectedHoursPerDay}h):</b>");
                sb.Append("<blockquote expandable>");
                foreach (var day in dailySummary)
                {
                    var icon = Math.Abs(day.Completed - expectedHoursPerDay) <= 0.01
                        ? "✅"
                        : (day.Completed < expectedHoursPerDay ? "🔻" : "🔺");
                    sb.AppendLine($"{icon} <code>{day.Date:ddd dd/MM}</code>: <b>{day.Completed:0.##}h</b> comp | <code>{day.Active:0.##}h</code> act <i>({day.Count})</i>");
                }
                sb.AppendLine("</blockquote>");
            }
        }

        await _bot.SendMessage(
            subscriber.TelegramId,
            sb.ToString(),
            parseMode: ParseMode.Html,
            replyMarkup: BuildQuickNavKeyboard());

        var content = new StpdReportGenerator(_devOpsAddress).GenerateReport(timeReport);
        var byteArray = Encoding.UTF8.GetBytes(content);
        using var contentStream = new MemoryStream(byteArray);
        var fileName = $"report_{timeReport.StartDate:yyyyMMdd}_{timeReport.EndDate:yyyyMMdd}.html";
        var file = new InputFileStream(contentStream, fileName);

        await _bot.SendDocument(subscriber.TelegramId, file, caption: $"📄 Detailed HTML report ({GetStatsPeriod(timeReport)})");
    }

    private static List<(DateTime Date, double Completed, double Active, int Count)> GetDailyBreakdown(TimeReport timeReport)
    {
        return timeReport.WorkItemTimes
            .GroupBy(w => w.Date.Date)
            .OrderBy(g => g.Key)
            .Select(g => (g.Key, g.Sum(w => w.Completed), g.Sum(w => w.Active), g.Count()))
            .ToList();
    }

    private static string GetStatsPeriod(TimeReport timeReport)
    {
        if (timeReport.StartDate.Date == timeReport.EndDate.Date)
        {
            return timeReport.StartDate.ToString("dd/MM/yyyy");
        }

        if (timeReport.StartDate.Day == 1 && timeReport.EndDate.Day == DateTime.DaysInMonth(timeReport.EndDate.Year, timeReport.EndDate.Month))
        {
            return timeReport.StartDate.ToString("MMMM yyyy");
        }

        return $"{timeReport.StartDate:dd/MM/yyyy} - {timeReport.EndDate:dd/MM/yyyy}";
    }

    public async Task SendDetailedTimeReport(Subscriber subscriber, TimeReport timeReport, double offsetThreshold, bool includeSummary = true)
    {
        var items = timeReport.WorkItemTimes
            .Where(x => offsetThreshold <= 0 || x.Offset >= offsetThreshold)
            .OrderBy(x => x.Date)
            .ThenBy(x => x.Id)
            .ToList();

        var period = WebUtility.HtmlEncode(GetStatsPeriod(timeReport));
        var header = offsetThreshold > 0
            ? $"🩺 <b>Healthcheck — {period}</b> (offset ≥ {offsetThreshold:P0})"
            : $"📋 <b>Tasks — {period}</b>";

        if (items.Count == 0)
        {
            await _bot.SendMessage(
                subscriber.TelegramId,
                $"{header}\n\n<i>No matching tasks found for this period.</i>",
                parseMode: ParseMode.Html);
            return;
        }

        var baseUrl = new Url(_devOpsAddress).AppendPathSegment("/_workitems/edit/");
        var lines = new List<string> { header, string.Empty };

        foreach (var dayGroup in items.GroupBy(x => x.Date.Date))
        {
            var dayActive = dayGroup.Sum(x => x.Active);
            var dayCompleted = dayGroup.Sum(x => x.Completed);
            var countLabel = dayGroup.Count() == 1 ? "1 task" : $"{dayGroup.Count()} tasks";
            lines.Add($"<b>📅 {dayGroup.Key:ddd dd/MM}</b> — <code>C: {dayCompleted:0.##}h | A: {dayActive:0.##}h</code> <i>({countLabel})</i>");
            foreach (var item in dayGroup)
            {
                var statusEmoji = GetOffsetEmoji(item.Offset);
                var encodedTitle = WebUtility.HtmlEncode(item.Title ?? string.Empty);
                var link = $"{baseUrl}{item.Id}";
                lines.Add($"{statusEmoji} <a href=\"{link}\">#{item.Id}</a> {encodedTitle}\n    <code>A: {item.Active:0.##}h | C: {item.Completed:0.##}h</code>");
            }
            lines.Add(string.Empty);
        }

        if (includeSummary)
        {
            var expectedNet = Math.Max(0, timeReport.Expected - timeReport.HoursOff);
            lines.Add("<b>Summary</b>");
            lines.Add($"<code>Est: {timeReport.TotalEstimated:0.##}h | Comp: {timeReport.TotalCompleted:0.##}h | Act: {timeReport.TotalActive:0.##}h | Exp: {expectedNet:0.##}h</code>");
        }

        await SendChunkedHtmlMessagesAsync(subscriber.TelegramId, lines);
    }

    public async Task Progress(Subscriber subscriber)
    {
        await _bot.SendMessage(subscriber.TelegramId, "⏳ Processing your request...");
    }

    public async Task ActiveTasks(Subscriber subscriber, ActiveTasksInfo activeTasksInfo)
    {
        var sb = new StringBuilder();
        if (!activeTasksInfo.HasActiveTasks)
        {
            sb.AppendLine("ℹ️ You have <b>0</b> active tasks right now.");
        }
        else
        {
            var plural = activeTasksInfo.ActiveTaskCount > 1 ? "s" : string.Empty;
            var icon = activeTasksInfo.ActiveTaskCount > 1 ? "🚨" : "🟢";
            sb.AppendLine($"{icon} You have <b>{activeTasksInfo.ActiveTaskCount}</b> active task{plural}:");
            sb.AppendLine();

            foreach (var taskInfo in activeTasksInfo.TasksInfo)
            {
                sb.AppendLine(FormatSingleTaskHtml(taskInfo));
            }
        }

        _logger.LogInformation("Sending active tasks response. Count={ActiveTaskCount}", activeTasksInfo.ActiveTaskCount);
        await _bot.SendMessage(
            subscriber.TelegramId,
            sb.ToString(),
            parseMode: ParseMode.Html,
            linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true },
            replyMarkup: activeTasksInfo.HasActiveTasks ? BuildActiveTasksKeyboard() : BuildNoActiveTaskKeyboard());
    }

    public async Task ActivePullRequests(Subscriber subscriber, ActivePullRequestsInfo activePullRequestsInfo)
    {
        var sb = new StringBuilder();
        if (!activePullRequestsInfo.HasActivePullRequests)
        {
            sb.AppendLine("ℹ️ You have <b>0</b> active pull requests.");
        }
        else
        {
            var plural = activePullRequestsInfo.ActivePullRequestCount > 1 ? "s" : string.Empty;
            sb.AppendLine($"🔀 You have <b>{activePullRequestsInfo.ActivePullRequestCount}</b> active pull request{plural}:");
            sb.AppendLine();

            foreach (var pr in activePullRequestsInfo.PullRequests)
            {
                sb.AppendLine(FormatSinglePullRequestHtml(pr));
            }
        }

        _logger.LogInformation("Sending active PRs response. Count={ActivePrCount}", activePullRequestsInfo.ActivePullRequestCount);
        await _bot.SendMessage(
            subscriber.TelegramId,
            sb.ToString(),
            parseMode: ParseMode.Html,
            linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true },
            replyMarkup: activePullRequestsInfo.HasActivePullRequests ? BuildPrActionsKeyboard() : BuildQuickNavKeyboard());
    }

    public async Task DetailedPullRequests(Subscriber subscriber, IReadOnlyList<PrDetailedInfo> pullRequests)
    {
        var sb = new StringBuilder();
        if (pullRequests == null || pullRequests.Count == 0)
        {
            sb.AppendLine("ℹ️ You have <b>0</b> active pull requests.");
        }
        else
        {
            var approved = pullRequests.Where(p => p.ApprovalStatus == PrApprovalStatus.Approved).ToList();
            var pending = pullRequests.Where(p => p.ApprovalStatus != PrApprovalStatus.Approved).ToList();
            var plural = pullRequests.Count > 1 ? "s" : string.Empty;
            sb.AppendLine($"🔀 You have <b>{pullRequests.Count}</b> active pull request{plural}:");

            if (approved.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"<b>🟢 Approved — Ready to merge ({approved.Count})</b>");
                foreach (var pr in approved)
                {
                    sb.AppendLine(FormatDetailedPullRequestHtml(pr));
                }
            }

            if (pending.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"<b>🟡 Pending approval ({pending.Count})</b>");
                foreach (var pr in pending)
                {
                    sb.AppendLine(FormatDetailedPullRequestHtml(pr));
                }
            }
        }

        _logger.LogInformation("Sending detailed PRs response. Count={ActivePrCount}", pullRequests?.Count ?? 0);
        await _bot.SendMessage(
            subscriber.TelegramId,
            sb.ToString(),
            parseMode: ParseMode.Html,
            linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true },
            replyMarkup: pullRequests is { Count: > 0 } ? BuildPrActionsKeyboard() : BuildQuickNavKeyboard());
    }

    public async Task ActivePullRequestsReminder(Subscriber subscriber, ActivePullRequestsInfo activePullRequestsInfo)
    {
        if (!activePullRequestsInfo.HasActivePullRequests)
        {
            return;
        }

        var plural = activePullRequestsInfo.ActivePullRequestCount > 1 ? "s" : string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("🔔 <b>PR Reminder</b>");
        sb.AppendLine($"You have <b>{activePullRequestsInfo.ActivePullRequestCount}</b> open pull request{plural}:");
        sb.AppendLine();

        foreach (var pr in activePullRequestsInfo.PullRequests)
        {
            sb.AppendLine(FormatSinglePullRequestHtml(pr));
        }

        _logger.LogInformation("Sending PR reminder. Count={ActivePrCount}", activePullRequestsInfo.ActivePullRequestCount);
        await _bot.SendMessage(
            subscriber.TelegramId,
            sb.ToString(),
            parseMode: ParseMode.Html,
            linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true },
            replyMarkup: BuildPrActionsKeyboard());
    }

    public async Task ActivePullRequestsApprovalRequest(Subscriber subscriber, ActivePullRequestsInfo activePullRequestsInfo)
    {
        if (activePullRequestsInfo.PullRequests == null || activePullRequestsInfo.PullRequests.Count == 0)
        {
            await _bot.SendMessage(subscriber.TelegramId, "No active pull requests found.");
            return;
        }

        const int maxItems = 20;
        var prs = activePullRequestsInfo.PullRequests.Take(maxItems).ToList();
        var remaining = activePullRequestsInfo.PullRequests.Count - prs.Count;

        var sb = new StringBuilder();
        foreach (var pr in prs)
        {
            var text = $"Pull request {pr.Id}: {pr.Title ?? string.Empty}";
            var encodedText = WebUtility.HtmlEncode(text);

            if (!string.IsNullOrWhiteSpace(pr.WebUrl))
            {
                sb.AppendLine($"for approval, please: <a href=\"{WebUtility.HtmlEncode(pr.WebUrl)}\">{encodedText}</a>");
            }
            else
            {
                sb.AppendLine($"for approval, please: {encodedText}");
            }
        }

        if (remaining > 0)
        {
            sb.AppendLine($"...and {remaining} more");
        }

        _logger.LogInformation("Sending PR approval list. Count={Count}", prs.Count);
        await _bot.SendMessage(
            subscriber.TelegramId,
            sb.ToString(),
            parseMode: ParseMode.Html,
            linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true });
    }

    public async Task IncorrectEmail(long chatId)
    {
        await _bot.SendMessage(chatId, "❌ Incorrect email address. Please enter your corporate work email.");
    }

    public async Task EmailUpdated(Subscriber subscriber)
    {
        var encodedEmail = WebUtility.HtmlEncode(subscriber.Email ?? string.Empty);
        var text = $"📧 Email set to <b>{encodedEmail}</b> (pending verification).\nPlease check your inbox and reply with the PIN.";
        await _bot.SendMessage(subscriber.TelegramId, text, parseMode: ParseMode.Html);
    }

    public async Task NoEmail(long chatId)
    {
        await _bot.SendMessage(chatId, "Your email is not set. Use /email to configure it.");
    }

    public async Task AccountVerified(Subscriber subscriber)
    {
        await _bot.SendMessage(
            subscriber.TelegramId,
            "✅ Your account is verified! You can now request reports and receive alerts.\nUse /setsettings to set your working hours.",
            replyMarkup: BuildQuickNavKeyboard());
    }

    public async Task CouldNotVerifyAccount(Subscriber subscriber)
    {
        await _bot.SendMessage(subscriber.TelegramId, "❌ Could not verify your account. Please double-check the PIN and try again.");
    }

    public async Task Typing(long chatId, CancellationToken cancellationToken)
    {
        await _bot.SendChatAction(chatId, ChatAction.Typing, cancellationToken: cancellationToken);
    }

    public async Task AnswerCallbackQuery(string callbackQueryId, string text = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(callbackQueryId))
        {
            return;
        }

        try
        {
            await _bot.AnswerCallbackQuery(callbackQueryId, text: text, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to answer callback query {CallbackQueryId}.", callbackQueryId);
        }
    }

    public async Task RequestEmail(long chatId)
    {
        await _bot.SendMessage(chatId, RequestEmailMessage);
    }

    public async Task Respond(long chatId, string message)
    {
        await _bot.SendMessage(chatId, message);
    }

    public async Task SendHtmlMessage(long chatId, string html, InlineKeyboardMarkup replyMarkup = null)
    {
        await _bot.SendMessage(
            chatId,
            html,
            parseMode: ParseMode.Html,
            linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true },
            replyMarkup: replyMarkup);
    }

    public async Task DeleteMessageSafe(long chatId, int messageId)
    {
        try
        {
            await _bot.DeleteMessage(chatId, messageId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not delete message {MessageId} in chat {ChatId}.", messageId, chatId);
        }
    }

    public async Task AccountInfo(Subscriber subscriber)
    {
        var projects = subscriber.AzureDevOpsProjects == null || subscriber.AzureDevOpsProjects.Count == 0
            ? "(all)"
            : string.Join(", ", subscriber.AzureDevOpsProjects);

        var workHours = subscriber.StartWorkingHoursUtc == TimeSpan.Zero && subscriber.EndWorkingHoursUtc == TimeSpan.Zero
            ? "<i>not configured</i>"
            : $"<code>{subscriber.StartWorkingHoursUtc:hh\\:mm} - {subscriber.EndWorkingHoursUtc:hh\\:mm} UTC</code>";

        var snoozeText = subscriber.SnoozeAlertsUntil.HasValue && subscriber.SnoozeAlertsUntil.Value > DateTime.UtcNow
            ? $"💤 Snoozed until <code>{subscriber.SnoozeAlertsUntil.Value:dd/MM HH:mm} UTC</code>"
            : MonitoringService.HasFullDayTimeOff(subscriber, DateTime.UtcNow)
                ? "🏖️ Muted today (full-day time off)"
                : "🔔 Active";

        var sb = new StringBuilder();
        sb.AppendLine("<b>⚙️ Account Settings</b>");
        sb.AppendLine();
        sb.AppendLine($"• <b>Email:</b> <code>{WebUtility.HtmlEncode(subscriber.Email ?? "n/a")}</code> ({(subscriber.IsVerified ? "✅ Verified" : "⏳ Pending")})");
        sb.AppendLine($"• <b>Working hours:</b> {workHours}");
        sb.AppendLine($"• <b>Hours/day:</b> <code>{subscriber.HoursPerDay}h</code>");
        var patStatus = !string.IsNullOrWhiteSpace(subscriber.EncryptedPersonalAccessToken)
            ? "🔐 Personal PAT configured"
            : "🔑 Shared PAT (use /setpat for personal)";
        sb.AppendLine($"• <b>Projects:</b> <code>{WebUtility.HtmlEncode(projects)}</code>");
        sb.AppendLine($"• <b>Azure DevOps PAT:</b> {patStatus}");
        sb.AppendLine($"• <b>Alerts:</b> {snoozeText}");

        var timeOff = subscriber.TimeOff?.OrderBy(off => off.Date).ToList();
        if (timeOff != null && timeOff.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("<b>🏖️ Time Off</b>");
            sb.Append("<blockquote expandable>");
            foreach (var entry in timeOff)
            {
                sb.AppendLine($"• <code>{entry.Date:dd/MM/yyyy}</code> — <b>{entry.HoursOff}h</b>");
            }
            sb.AppendLine("</blockquote>");
        }

        await _bot.SendMessage(
            subscriber.TelegramId,
            sb.ToString(),
            parseMode: ParseMode.Html,
            replyMarkup: BuildQuickNavKeyboard());
    }

    private string FormatSingleTaskHtml(TaskInfo taskInfo)
    {
        var encodedTitle = WebUtility.HtmlEncode(taskInfo.Title ?? string.Empty);
        var link = GetSingleTaskLinkHtml(taskInfo);
        var line = $"• {link}: {encodedTitle} <code>({taskInfo.ActiveTime:0.##}h)</code>";

        if (taskInfo.Parent != null)
        {
            var parentTitle = string.IsNullOrWhiteSpace(taskInfo.Parent.Title)
                ? string.Empty
                : $" — {WebUtility.HtmlEncode(taskInfo.Parent.Title)}";
            line += $"\n  ↳ <i>Story {GetSingleTaskLinkHtml(taskInfo.Parent)}{parentTitle}</i>";
        }

        return line;
    }

    private static string FormatSinglePullRequestHtml(PullRequestInfo pr)
    {
        var title = WebUtility.HtmlEncode(pr.Title ?? string.Empty);
        var repo = WebUtility.HtmlEncode(pr.Repository ?? string.Empty);
        var project = WebUtility.HtmlEncode(pr.Project ?? string.Empty);

        var link = string.IsNullOrWhiteSpace(pr.WebUrl)
            ? $"<b>PR #{pr.Id}</b>"
            : $"<a href=\"{WebUtility.HtmlEncode(pr.WebUrl)}\">PR #{pr.Id}</a>";

        var where = string.IsNullOrWhiteSpace(project) && string.IsNullOrWhiteSpace(repo)
            ? string.Empty
            : $"\n  <code>{project}/{repo}</code>";

        return $"• {link}: {title}{where}";
    }

    private string GetSingleTaskLinkHtml(TaskInfo taskInfo)
    {
        var baseUrl = new Url(_devOpsAddress).AppendPathSegment("/_workitems/edit/");
        var taskUrl = baseUrl.AppendPathSegment(taskInfo.Id).ToString();
        return $"<a href=\"{WebUtility.HtmlEncode(taskUrl)}\">#{taskInfo.Id}</a>";
    }

    private async Task SendChunkedHtmlMessagesAsync(string chatId, IEnumerable<string> lines)
    {
        var current = new StringBuilder();
        foreach (var line in lines)
        {
            if (current.Length + line.Length + 2 > MaxTelegramMessageLength && current.Length > 0)
            {
                await _bot.SendMessage(
                    chatId,
                    current.ToString(),
                    parseMode: ParseMode.Html,
                    linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true });
                current.Clear();
            }

            current.AppendLine(line);
        }

        if (current.Length > 0)
        {
            await _bot.SendMessage(
                chatId,
                current.ToString(),
                parseMode: ParseMode.Html,
                linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true });
        }
    }

    private static string GetOffsetEmoji(double offset) => offset switch
    {
        > 0.75 => "🔴",
        > 0.25 => "🟡",
        _ => "🟢",
    };

    private static string BuildProgressBar(double completed, double expected, int width = 12)
    {
        var ratio = expected <= 0 ? (completed > 0 ? 1.0 : 0.0) : Math.Clamp(completed / expected, 0.0, 1.0);
        var filled = (int)Math.Round(ratio * width);
        var pct = expected <= 0 ? 0 : (int)Math.Round((completed / expected) * 100);
        return $"{new string('█', filled)}{new string('░', width - filled)} {pct}%";
    }

    private static string FormatDetailedPullRequestHtml(PrDetailedInfo pr)
    {
        var title = WebUtility.HtmlEncode(pr.Title ?? string.Empty);
        var repo = WebUtility.HtmlEncode(pr.Repository ?? string.Empty);
        var project = WebUtility.HtmlEncode(pr.Project ?? string.Empty);

        var link = string.IsNullOrWhiteSpace(pr.WebUrl)
            ? $"<b>PR #{pr.Id}</b>"
            : $"<a href=\"{WebUtility.HtmlEncode(pr.WebUrl)}\">PR #{pr.Id}</a>";

        var badges = new List<string>();
        if (pr.IsDraft) badges.Add("📝 Draft");
        if (pr.HasMergeConflicts) badges.Add("⚠️ Conflicts");
        if (pr.ApprovalStatus == PrApprovalStatus.Rejected) badges.Add("❌ Rejected");
        else if (pr.ApprovalStatus == PrApprovalStatus.WaitingForAuthor) badges.Add("🟠 Waiting for author");
        else if (pr.ApprovalStatus == PrApprovalStatus.Approved) badges.Add($"✅ {pr.ApprovedCount}/{Math.Max(1, pr.ReviewerCount)}");
        else if (pr.ReviewerCount > 0) badges.Add($"⏳ {pr.ApprovedCount}/{pr.ReviewerCount}");

        if (pr.SonarCommentsCount > 0) badges.Add($"🔍 Sonar: {pr.SonarCommentsCount}");
        if (pr.CopilotCommentsCount > 0) badges.Add($"🤖 Copilot: {pr.CopilotCommentsCount}");
        if (pr.HumanCommentsCount > 0) badges.Add($"💬 Comments: {pr.HumanCommentsCount}");

        var badgeLine = badges.Count > 0 ? $"\n  {string.Join(" · ", badges)}" : string.Empty;
        var where = string.IsNullOrWhiteSpace(project) && string.IsNullOrWhiteSpace(repo)
            ? string.Empty
            : $"\n  <code>{project}/{repo}</code>";

        return $"• {link}: {title}{badgeLine}{where}";
    }

    private static InlineKeyboardMarkup BuildAlertActionsKeyboard() => new(
    [
        [
            InlineKeyboardButton.WithCallbackData("✅ Close Task", "/close"),
            InlineKeyboardButton.WithCallbackData("📋 Active", "/active"),
        ],
        [
            InlineKeyboardButton.WithCallbackData("💤 Snooze 30m", "/snooze 30"),
            InlineKeyboardButton.WithCallbackData("💤 Snooze 1h", "/snooze 60"),
        ],
    ]);

    private static InlineKeyboardMarkup BuildNoActiveTaskKeyboard() => new(
    [
        [
            InlineKeyboardButton.WithCallbackData("▶️ Start Task", "/starttask"),
            InlineKeyboardButton.WithCallbackData("➕ New Task", "/newtask"),
        ],
        [
            InlineKeyboardButton.WithCallbackData("💤 Snooze 30m", "/snooze 30"),
            InlineKeyboardButton.WithCallbackData("💤 Snooze 1h", "/snooze 60"),
        ],
    ]);

    private static InlineKeyboardMarkup BuildActiveTasksKeyboard() => new(
    [
        [
            InlineKeyboardButton.WithCallbackData("✅ Close Task", "/close"),
            InlineKeyboardButton.WithCallbackData("▶️ Start Task", "/starttask"),
        ],
        [
            InlineKeyboardButton.WithCallbackData("📅 Day", "/day"),
            InlineKeyboardButton.WithCallbackData("🔀 PRs", "/pr"),
        ],
    ]);

    private static InlineKeyboardMarkup BuildPrActionsKeyboard() => new(
    [
        [
            InlineKeyboardButton.WithCallbackData("📋 Approval list", "/prapproval"),
            InlineKeyboardButton.WithCallbackData("💤 Snooze 1h", "/snooze 60"),
        ],
    ]);

    private static InlineKeyboardMarkup BuildQuickNavKeyboard() => new(
    [
        [
            InlineKeyboardButton.WithCallbackData("📋 Active", "/active"),
            InlineKeyboardButton.WithCallbackData("📅 Day", "/day"),
            InlineKeyboardButton.WithCallbackData("📊 Week", "/week"),
            InlineKeyboardButton.WithCallbackData("🔀 PRs", "/pr"),
        ],
    ]);
}
