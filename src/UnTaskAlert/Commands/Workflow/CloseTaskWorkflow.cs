using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Telegram.Bot.Types.ReplyMarkups;
using UnTaskAlert.Common;
using UnTaskAlert.Core.Models;
using UnTaskAlert.Core.Services;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class CloseTaskWorkflow : CommandWorkflow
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

    protected override bool DoesAccept(string input) => MatchesCommand(input, "/close");

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        var token = _tokenResolver.ResolveToken(subscriber);
        var connection = _connectionProvider.GetConnection(Config.AzureDevOpsAddress, token);

        // Step 1: waiting for manual hours input for a specific taskId stored in Data
        if (CurrentStep == 1 && !input.TrimStart().StartsWith('/') && int.TryParse(Data, out var pendingTaskId))
        {
            if (!HoursHelper.TryParseHours(input, out var manualHours))
            {
                await Notifier.Respond(chatId, "Please enter a valid number of hours (e.g. 2.25 or 3.5), or send /cancel.");
                return WorkflowResult.Continue;
            }

            await CloseAndConfirmAsync(connection, subscriber, chatId, pendingTaskId, manualHours);
            return WorkflowResult.Finished;
        }

        var parts = input.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // Pattern: /close <taskId> <hours>
        if (parts.Length >= 3
            && int.TryParse(parts[1], out var explicitTaskId)
            && HoursHelper.TryParseHours(parts[2], out var explicitHours))
        {
            await CloseAndConfirmAsync(connection, subscriber, chatId, explicitTaskId, explicitHours);
            return WorkflowResult.Finished;
        }

        // Pattern: /close <singleArg> -> either hours (<= 24) or taskId (> 24)
        double? requestedHours = null;
        int? requestedTaskId = null;
        if (parts.Length == 2)
        {
            if (int.TryParse(parts[1], out var intArg) && intArg > 24)
            {
                requestedTaskId = intArg;
            }
            else if (HoursHelper.TryParseHours(parts[1], out var parsedHours))
            {
                requestedHours = parsedHours;
            }
            else
            {
                await Notifier.Respond(chatId, "Invalid argument. Usage: /close, /close 2.25, or /close <taskId> <hours>.");
                return WorkflowResult.Finished;
            }
        }

        var activeTasks = await _workItemActionService.GetActiveTasksOrderedByOldestAsync(
            connection,
            Config.AzureDevOpsAddress,
            subscriber.Email,
            Logger);

        if (requestedTaskId.HasValue)
        {
            var matched = activeTasks.FirstOrDefault(t => t.Id == requestedTaskId.Value)
                          ?? await _workItemActionService.GetWorkItemSummaryAsync(connection, Config.AzureDevOpsAddress, requestedTaskId.Value);

            if (matched == null)
            {
                await Notifier.Respond(chatId, $"Work item #{requestedTaskId.Value} was not found.");
                return WorkflowResult.Finished;
            }

            return await ShowHoursSelectionAsync(connection, subscriber, chatId, matched);
        }

        if (activeTasks.Count == 0)
        {
            await Notifier.Respond(chatId, "ℹ️ You have 0 active tasks right now.");
            return WorkflowResult.Finished;
        }

        // Multiple active tasks -> ask which one to close, oldest first
        if (activeTasks.Count > 1)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"🚨 You have <b>{activeTasks.Count} active tasks</b>. Which one do you want to close?");
            sb.AppendLine("<i>Ordered from oldest activated first (likely the one left open):</i>");
            sb.AppendLine();

            var rows = new List<InlineKeyboardButton[]>();
            for (var i = 0; i < activeTasks.Count; i++)
            {
                var task = activeTasks[i];
                var oldestTag = i == 0 ? " ⏳ <b>(oldest)</b>" : string.Empty;
                var encodedTitle = WebUtility.HtmlEncode(task.Title);
                var link = string.IsNullOrWhiteSpace(task.WebUrl)
                    ? $"<b>#{task.Id}</b>"
                    : $"<a href=\"{WebUtility.HtmlEncode(task.WebUrl)}\">#{task.Id}</a>";

                var inv = CultureInfo.InvariantCulture;
                sb.AppendLine($"• {link}: {encodedTitle} <code>({task.ActiveHours.ToString("0.##", inv)}h)</code>{oldestTag}");

                var callbackData = requestedHours.HasValue
                    ? $"/close {task.Id} {requestedHours.Value.ToString("0.##", inv)}"
                    : $"/close {task.Id}";

                var btnSuffix = i == 0 ? " (oldest)" : string.Empty;
                var btnLabel = requestedHours.HasValue
                    ? $"✅ #{task.Id} → {requestedHours.Value.ToString("0.##", inv)}h{btnSuffix}"
                    : $"✅ Close #{task.Id} ({task.ActiveHours.ToString("0.##", inv)}h){btnSuffix}";

                rows.Add([InlineKeyboardButton.WithCallbackData(btnLabel, callbackData)]);
            }

            await Notifier.SendHtmlMessage(chatId, sb.ToString(), new InlineKeyboardMarkup(rows));
            return WorkflowResult.Finished;
        }

        // Single active task
        var singleTask = activeTasks[0];
        if (requestedHours.HasValue)
        {
            await CloseAndConfirmAsync(connection, subscriber, chatId, singleTask.Id, requestedHours.Value);
            return WorkflowResult.Finished;
        }

        return await ShowHoursSelectionAsync(connection, subscriber, chatId, singleTask);
    }

    private async Task<WorkflowResult> ShowHoursSelectionAsync(
        Microsoft.VisualStudio.Services.WebApi.VssConnection connection,
        Subscriber subscriber,
        long chatId,
        WorkItemSummary task)
    {
        var todayCompleted = await _workItemActionService.GetTodayCompletedHoursAsync(connection, subscriber.Email, DateTime.Today, Logger);
        var todayTimeOff = GetTodayTimeOffHours(subscriber, DateTime.Today);
        var target = subscriber.HoursPerDay > 0 ? subscriber.HoursPerDay : UnTaskAlert.ReportingService.HoursPerDay;
        var suggestions = HoursHelper.BuildCloseSuggestions(task.ActiveHours, todayCompleted, target, todayTimeOff);

        var sb = new StringBuilder();
        var link = string.IsNullOrWhiteSpace(task.WebUrl)
            ? $"<b>#{task.Id}</b>"
            : $"<a href=\"{WebUtility.HtmlEncode(task.WebUrl)}\">#{task.Id}</a>";

        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine($"✅ <b>Close Task {link}</b>");
        sb.AppendLine(WebUtility.HtmlEncode(task.Title));
        sb.AppendLine();
        sb.AppendLine($"• <b>Active time:</b> <code>{task.ActiveHours.ToString("0.##", inv)}h</code>");
        sb.AppendLine($"• <b>Today completed:</b> <code>{suggestions.DailyProgress.CompletedHours.ToString("0.##", inv)}h</code> / <code>{suggestions.DailyProgress.EffectiveTargetHours.ToString("0.##", inv)}h</code> (remaining: <code>{suggestions.DailyProgress.RemainingHours.ToString("0.##", inv)}h</code>)");
        sb.AppendLine();
        sb.AppendLine("<i>Pick a 0.25h option below or reply with any number of hours (e.g. <code>2.75</code>):</i>");

        var firstRow = new List<InlineKeyboardButton>
        {
            InlineKeyboardButton.WithCallbackData(
                $"⬇ {suggestions.RoundDownQuarter.ToString("0.##", inv)}h",
                $"/close {task.Id} {suggestions.RoundDownQuarter.ToString("0.##", inv)}"),
            InlineKeyboardButton.WithCallbackData(
                $"⬆ {suggestions.RoundUpQuarter.ToString("0.##", inv)}h",
                $"/close {task.Id} {suggestions.RoundUpQuarter.ToString("0.##", inv)}")
        };

        var rows = new List<InlineKeyboardButton[]> { firstRow.ToArray() };

        if (suggestions.RemainingToTargetQuarter.HasValue
            && Math.Abs(suggestions.RemainingToTargetQuarter.Value - suggestions.RoundDownQuarter) > 0.01
            && Math.Abs(suggestions.RemainingToTargetQuarter.Value - suggestions.RoundUpQuarter) > 0.01)
        {
            var rem = suggestions.RemainingToTargetQuarter.Value;
            rows.Add(
            [
                InlineKeyboardButton.WithCallbackData(
                    $"🎯 {rem.ToString("0.##", inv)}h (hits {suggestions.DailyProgress.EffectiveTargetHours.ToString("0.##", inv)}h target)",
                    $"/close {task.Id} {rem.ToString("0.##", inv)}")
            ]);
        }

        Data = task.Id.ToString(CultureInfo.InvariantCulture);
        CurrentStep = 1;

        await Notifier.SendHtmlMessage(chatId, sb.ToString(), new InlineKeyboardMarkup(rows));
        return WorkflowResult.Continue;
    }

    private async Task CloseAndConfirmAsync(
        Microsoft.VisualStudio.Services.WebApi.VssConnection connection,
        Subscriber subscriber,
        long chatId,
        int taskId,
        double hours)
    {
        var closed = await _workItemActionService.CloseTaskAsync(connection, Config.AzureDevOpsAddress, taskId, hours);
        var todayCompleted = await _workItemActionService.GetTodayCompletedHoursAsync(connection, subscriber.Email, DateTime.Today, Logger);
        var todayTimeOff = GetTodayTimeOffHours(subscriber, DateTime.Today);
        var effectiveTarget = Math.Max(0, (subscriber.HoursPerDay > 0 ? subscriber.HoursPerDay : UnTaskAlert.ReportingService.HoursPerDay) - todayTimeOff);
        var remaining = Math.Max(0, effectiveTarget - todayCompleted);

        var link = string.IsNullOrWhiteSpace(closed.WebUrl)
            ? $"<b>#{closed.Id}</b>"
            : $"<a href=\"{WebUtility.HtmlEncode(closed.WebUrl)}\">#{closed.Id}</a>";

        var inv = CultureInfo.InvariantCulture;
        var statusLine = remaining <= 0.01
            ? $"🎉 Daily target reached! (<code>{todayCompleted.ToString("0.##", inv)}h / {effectiveTarget.ToString("0.##", inv)}h</code>)"
            : $"📊 Today: <code>{todayCompleted.ToString("0.##", inv)}h / {effectiveTarget.ToString("0.##", inv)}h</code> (remaining: <code>{remaining.ToString("0.##", inv)}h</code>)";

        var html =
            $"✅ <b>Closed {link}</b> with <code>{hours.ToString("0.##", inv)}h</code>\n" +
            $"{WebUtility.HtmlEncode(closed.Title)}\n\n" +
            statusLine;

        var keyboard = new InlineKeyboardMarkup(
        [
            [
                InlineKeyboardButton.WithCallbackData("▶️ Start next task", "/starttask"),
                InlineKeyboardButton.WithCallbackData("📅 Day report", "/day"),
            ]
        ]);

        await Notifier.SendHtmlMessage(chatId, html, keyboard);
    }

    private static double GetTodayTimeOffHours(Subscriber subscriber, DateTime localDate)
    {
        if (subscriber.TimeOff == null) return 0;
        return subscriber.TimeOff
            .Where(t => t.Date.Date == localDate.Date)
            .Sum(t => t.HoursOff);
    }
}
