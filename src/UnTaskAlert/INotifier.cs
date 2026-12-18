using Telegram.Bot.Types.ReplyMarkups;
using UnTaskAlert.Core.Models;
using UnTaskAlert.Models;

namespace UnTaskAlert;

public interface INotifier
{
    Task Instruction(Subscriber subscriber);
    Task NoActiveTasksDuringWorkingHours(Subscriber subscriber);
    Task ActiveTaskOutsideOfWorkingHours(Subscriber subscriber, ActiveTasksInfo activeTasksInfo);
    Task MoreThanSingleTaskIsActive(Subscriber subscriber, ActiveTasksInfo activeTasksInfo);
    Task Ping(Subscriber subscriber);
    Task SendTimeReport(Subscriber subscriber, TimeReport timeReport);
    Task SendDetailedTimeReport(Subscriber subscriber, TimeReport timeReport, double offsetThreshold, bool includeSummary = true);
    Task Progress(Subscriber subscriber);
    Task ActiveTasks(Subscriber subscriber, ActiveTasksInfo activeTasksInfo);
    Task ActivePullRequests(Subscriber subscriber, ActivePullRequestsInfo activePullRequestsInfo);
    Task DetailedPullRequests(Subscriber subscriber, IReadOnlyList<PrDetailedInfo> pullRequests);
    Task ActivePullRequestsReminder(Subscriber subscriber, ActivePullRequestsInfo activePullRequestsInfo);
    Task ActivePullRequestsApprovalRequest(Subscriber subscriber, ActivePullRequestsInfo activePullRequestsInfo);
    Task IncorrectEmail(long chatId);
    Task EmailUpdated(Subscriber subscriber);
    Task NoEmail(long chatId);
    Task AccountVerified(Subscriber subscriber);
    Task CouldNotVerifyAccount(Subscriber subscriber);
    Task Typing(long chatId, CancellationToken cancellationToken);
    Task AnswerCallbackQuery(string callbackQueryId, string text = null, CancellationToken cancellationToken = default);
    Task RequestEmail(long chatId);
    Task Respond(long chatId, string message);
    Task SendHtmlMessage(long chatId, string html, InlineKeyboardMarkup replyMarkup = null);
    Task DeleteMessageSafe(long chatId, int messageId);
    Task AccountInfo(Subscriber subscriber);
}