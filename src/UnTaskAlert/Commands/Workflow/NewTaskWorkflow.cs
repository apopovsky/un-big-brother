using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot.Types.ReplyMarkups;
using UnTaskAlert.Core.Models;
using UnTaskAlert.Core.Services;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class NewTaskWorkflow : CommandWorkflow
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

    protected override bool DoesAccept(string input) => MatchesCommand(input, "/newtask");

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        var token = _tokenResolver.ResolveToken(subscriber);
        var connection = _connectionProvider.GetConnection(Config.AzureDevOpsAddress, token);

        // Step 1: user replied with "<hours> [optional custom title]" for parentId stored in Data
        if (CurrentStep == 1 && !input.TrimStart().StartsWith('/') && int.TryParse(Data, out var stepParentId))
        {
            var replyParts = input.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (!HoursHelper.TryParseHours(replyParts[0], out var hours))
            {
                await Notifier.Respond(chatId, "Please enter estimate hours first (e.g. '2' or '2.5 Fix login'), or /cancel.");
                return WorkflowResult.Continue;
            }

            var customTitle = replyParts.Length > 1 ? replyParts[1] : null;
            await CreateAndConfirmAsync(connection, subscriber, chatId, stepParentId, hours, customTitle, activate: false);
            return WorkflowResult.Finished;
        }

        var parts = input.Trim().Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);

        // Direct callback or command: /newtask <parentId> <hours> [new|active|custom title]
        if (parts.Length >= 3
            && int.TryParse(parts[1], out var directParentId)
            && HoursHelper.TryParseHours(parts[2], out var directHours))
        {
            var activate = false;
            string customTitle = null;

            if (parts.Length >= 4)
            {
                if (parts[3].Equals("active", StringComparison.OrdinalIgnoreCase))
                {
                    activate = true;
                }
                else if (!parts[3].Equals("new", StringComparison.OrdinalIgnoreCase))
                {
                    customTitle = parts[3];
                }
            }

            await CreateAndConfirmAsync(connection, subscriber, chatId, directParentId, directHours, customTitle, activate);
            return WorkflowResult.Finished;
        }

        // /newtask <parentId> -> show auto-generated title and quick estimate + New/Active buttons
        if (parts.Length == 2 && int.TryParse(parts[1], out var parentId))
        {
            var parent = await _workItemActionService.GetWorkItemSummaryAsync(connection, Config.AzureDevOpsAddress, parentId);
            if (parent == null)
            {
                await Notifier.Respond(chatId, $"Work item #{parentId} was not found.");
                return WorkflowResult.Finished;
            }

            var suggestedTitle = HoursHelper.BuildChildTaskTitle(parent.Id, parent.WorkItemType, parent.AreaPath, parent.Title);

            var sb = new StringBuilder();
            sb.AppendLine($"➕ <b>New Child Task for {WebUtility.HtmlEncode(parent.WorkItemType)} #{parent.Id}</b>");
            sb.AppendLine($"• <b>Title:</b> <code>{WebUtility.HtmlEncode(suggestedTitle)}</code>");
            sb.AppendLine("• <b>Activity:</b> <code>Development</code>");
            sb.AppendLine();
            sb.AppendLine("<i>Pick an estimate below or reply with <code>&lt;hours&gt; [custom title]</code>:</i>");

            var keyboard = new InlineKeyboardMarkup(
            [
                [
                    InlineKeyboardButton.WithCallbackData("1h (New)", $"/newtask {parent.Id} 1 new"),
                    InlineKeyboardButton.WithCallbackData("2h (New)", $"/newtask {parent.Id} 2 new"),
                    InlineKeyboardButton.WithCallbackData("4h (New)", $"/newtask {parent.Id} 4 new"),
                ],
                [
                    InlineKeyboardButton.WithCallbackData("▶️ 1h + Activate", $"/newtask {parent.Id} 1 active"),
                    InlineKeyboardButton.WithCallbackData("▶️ 2h + Activate", $"/newtask {parent.Id} 2 active"),
                    InlineKeyboardButton.WithCallbackData("▶️ 4h + Activate", $"/newtask {parent.Id} 4 active"),
                ]
            ]);

            Data = parent.Id.ToString(CultureInfo.InvariantCulture);
            CurrentStep = 1;

            await Notifier.SendHtmlMessage(chatId, sb.ToString(), keyboard);
            return WorkflowResult.Continue;
        }

        // /newtask (no args) -> list user's open User Stories & Bugs as quick buttons
        var myItems = await _workItemActionService.GetUserBoardItemsAsync(
            connection,
            Config.AzureDevOpsAddress,
            subscriber.Email,
            subscriber.AzureDevOpsProjects,
            Logger);

        if (myItems.Count == 0)
        {
            await Notifier.Respond(chatId, "No open User Stories or Bugs assigned to you. Run /newtask <storyId> directly.");
            return WorkflowResult.Finished;
        }

        var listSb = new StringBuilder();
        listSb.AppendLine("➕ <b>Select a User Story / Bug to add a child Task</b>");
        listSb.AppendLine("<i>Or send <code>/newtask &lt;id&gt;</code> for any work item:</i>");
        listSb.AppendLine();

        var rows = new List<InlineKeyboardButton[]>();
        foreach (var item in myItems.Take(8))
        {
            var icon = item.WorkItemType.Equals("Bug", StringComparison.OrdinalIgnoreCase) ? "🐞" : "📘";
            var shortTitle = item.Title.Length > 42 ? item.Title[..42] + "…" : item.Title;
            listSb.AppendLine($"• {icon} <b>#{item.Id}</b> [{WebUtility.HtmlEncode(item.State)}]: {WebUtility.HtmlEncode(item.Title)}");
            rows.Add([InlineKeyboardButton.WithCallbackData($"{icon} #{item.Id} {shortTitle}", $"/newtask {item.Id}")]);
        }

        await Notifier.SendHtmlMessage(chatId, listSb.ToString(), new InlineKeyboardMarkup(rows));
        return WorkflowResult.Finished;
    }

    private async Task CreateAndConfirmAsync(
        Microsoft.VisualStudio.Services.WebApi.VssConnection connection,
        Subscriber subscriber,
        long chatId,
        int parentId,
        double estimateHours,
        string customShortTitle,
        bool activate)
    {
        var parent = await _workItemActionService.GetWorkItemSummaryAsync(connection, Config.AzureDevOpsAddress, parentId);
        if (parent == null)
        {
            await Notifier.Respond(chatId, $"Parent work item #{parentId} was not found.");
            return;
        }

        var title = HoursHelper.BuildChildTaskTitle(parent.Id, parent.WorkItemType, parent.AreaPath, parent.Title, customShortTitle);
        var created = await _workItemActionService.CreateChildTaskAsync(
            connection,
            Config.AzureDevOpsAddress,
            new CreateChildTaskRequest
            {
                ParentId = parent.Id,
                Title = title,
                AssignedTo = subscriber.Email,
                OriginalEstimate = estimateHours,
                Activity = "Development",
                ActivateTask = activate,
                ActivateParent = activate
            });

        var link = string.IsNullOrWhiteSpace(created.WebUrl)
            ? $"<b>#{created.Id}</b>"
            : $"<a href=\"{WebUtility.HtmlEncode(created.WebUrl)}\">#{created.Id}</a>";

        var stateText = activate ? "Active (and parent ensured Active)" : "New";
        var html =
            $"✅ <b>Created Task {link}</b> [{stateText}]\n" +
            $"{WebUtility.HtmlEncode(created.Title)}\n" +
            $"• <b>Estimate:</b> <code>{estimateHours.ToString("0.##", CultureInfo.InvariantCulture)}h</code> | <b>Activity:</b> <code>Development</code>";

        var buttons = activate
            ? new InlineKeyboardMarkup([[InlineKeyboardButton.WithCallbackData("✅ Close Task", $"/close {created.Id}")]])
            : new InlineKeyboardMarkup([[InlineKeyboardButton.WithCallbackData("▶️ Activate now (+ US)", $"/starttask {created.Id}")]]);

        await Notifier.SendHtmlMessage(chatId, html, buttons);
    }
}
