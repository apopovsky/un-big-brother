using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot.Types.ReplyMarkups;
using UnTaskAlert.Core.Services;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class StartTaskWorkflow : CommandWorkflow
{
    private IWorkItemActionService _workItemActionService;
    private IAzureDevOpsConnectionProvider _connectionProvider;
    private ISubscriberTokenResolver _tokenResolver;

    protected override void InjectDependencies(IServiceProvider serviceProvider)
    {
        _workItemActionService = serviceProvider.GetRequiredService<IWorkItemActionService>();
        _connectionProvider = serviceProvider.GetRequiredService<IAzureDevOpsConnectionProvider>();
        _tokenResolver = serviceProvider.GetRequiredService<ISubscriberTokenResolver>();
    }

    protected override bool DoesAccept(string input) => MatchesCommand(input, "/starttask");

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        var token = _tokenResolver.ResolveToken(subscriber);
        var connection = _connectionProvider.GetConnection(Config.AzureDevOpsAddress, token);

        var parts = input.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && int.TryParse(parts[1], out var taskId))
        {
            var activated = await _workItemActionService.ActivateWorkItemAsync(
                connection,
                Config.AzureDevOpsAddress,
                taskId,
                alsoActivateParent: true);

            var link = string.IsNullOrWhiteSpace(activated.WebUrl)
                ? $"<b>#{activated.Id}</b>"
                : $"<a href=\"{WebUtility.HtmlEncode(activated.WebUrl)}\">#{activated.Id}</a>";

            var parentNote = activated.ParentId.HasValue
                ? $"\n↳ <i>Parent #{activated.ParentId} ensured Active</i>"
                : string.Empty;

            var html = $"▶️ <b>Activated {link}</b>\n{WebUtility.HtmlEncode(activated.Title)}{parentNote}";
            var keyboard = new InlineKeyboardMarkup(
            [
                [
                    InlineKeyboardButton.WithCallbackData("✅ Close Task", $"/close {activated.Id}"),
                    InlineKeyboardButton.WithCallbackData("📋 Active", "/active"),
                ]
            ]);

            await Notifier.SendHtmlMessage(chatId, html, keyboard);
            return WorkflowResult.Finished;
        }

        var newTasks = await _workItemActionService.GetNewTasksForUserAsync(
            connection,
            Config.AzureDevOpsAddress,
            subscriber.Email,
            Logger);

        if (newTasks.Count == 0)
        {
            await Notifier.SendHtmlMessage(
                chatId,
                "ℹ️ You don't have any <code>New</code> tasks assigned to you.\nUse /newtask to create one under a User Story or Bug.",
                new InlineKeyboardMarkup([[InlineKeyboardButton.WithCallbackData("➕ New Task", "/newtask")]]));
            return WorkflowResult.Finished;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"▶️ <b>Your pending New tasks ({newTasks.Count})</b>");
        sb.AppendLine("<i>Tap one to activate it (and its parent User Story if New):</i>");
        sb.AppendLine();

        var rows = new List<InlineKeyboardButton[]>();
        foreach (var task in newTasks.Take(10))
        {
            var est = task.OriginalEstimate.HasValue ? $" ({task.OriginalEstimate.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}h)" : string.Empty;
            var shortTitle = task.Title.Length > 45 ? task.Title[..45] + "…" : task.Title;
            sb.AppendLine($"• <b>#{task.Id}</b>: {WebUtility.HtmlEncode(task.Title)}<code>{est}</code>");
            rows.Add([InlineKeyboardButton.WithCallbackData($"▶️ #{task.Id} {shortTitle}", $"/starttask {task.Id}")]);
        }

        await Notifier.SendHtmlMessage(chatId, sb.ToString(), new InlineKeyboardMarkup(rows));
        return WorkflowResult.Finished;
    }
}
