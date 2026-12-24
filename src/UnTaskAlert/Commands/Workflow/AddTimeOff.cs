using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot.Types.ReplyMarkups;
using UnTaskAlert.Common;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class AddTimeOff : CommandWorkflow
{
    private static readonly string[] ValidFormats = DateUtils.AcceptedDateInputFormats;

    private TimeProvider _timeProvider = TimeProvider.System;

    protected override void InjectDependencies(IServiceProvider serviceProvider)
    {
        _timeProvider = serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
    }

    protected override bool DoesAccept(string input) => MatchesCommand(input, "/addtimeoff");

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        var trimmed = input.Trim();
        var today = _timeProvider.GetLocalNow().Date;

        // Step 1: waiting for a custom date reply
        if (CurrentStep == 1 && !trimmed.StartsWith('/'))
        {
            if (!TryParseDate(trimmed, out var manualDate))
            {
                await Notifier.Respond(chatId, "Please enter a valid date (e.g. 2026-12-30 or 30/12/2026), or send /cancel.");
                return WorkflowResult.Continue;
            }

            return await ShowHoursSelectionAsync(subscriber, chatId, manualDate);
        }

        // Step 2: waiting for manual hours reply for the date stored in Data
        if (CurrentStep == 2 && !trimmed.StartsWith('/') && TryParseDate(Data, out var pendingDate))
        {
            if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var manualHours) || manualHours == 0)
            {
                await Notifier.Respond(chatId, "Please enter a non-zero integer number of hours (e.g. 8, 4, or -4 to remove), or send /cancel.");
                return WorkflowResult.Continue;
            }

            await ApplyTimeOffAsync(subscriber, chatId, pendingDate, manualHours);
            return WorkflowResult.Finished;
        }

        var inputParts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // No arguments -> start interactive workflow (step 1: pick a day)
        if (inputParts.Length <= 1)
        {
            return await ShowDaySelectionAsync(subscriber, chatId, today);
        }

        // Single argument: either a date (go to step 2: pick hours) or hours (apply to today)
        if (inputParts.Length == 2)
        {
            var singleArg = inputParts[1];
            if (TryParseDate(singleArg, out var selectedDate))
            {
                return await ShowHoursSelectionAsync(subscriber, chatId, selectedDate);
            }

            if (int.TryParse(singleArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hoursForToday))
            {
                await ApplyTimeOffAsync(subscriber, chatId, today, hoursForToday);
                return WorkflowResult.Finished;
            }

            await Notifier.Respond(chatId, BuildUsageMessage());
            return WorkflowResult.Finished;
        }

        // Two arguments: <date> <hours> or <hours> <date>
        if (inputParts.Length == 3)
        {
            if (TryParseDate(inputParts[1], out var firstDate)
                && int.TryParse(inputParts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var secondHours))
            {
                await ApplyTimeOffAsync(subscriber, chatId, firstDate, secondHours);
                return WorkflowResult.Finished;
            }

            if (int.TryParse(inputParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var firstHours)
                && TryParseDate(inputParts[2], out var secondDate))
            {
                await ApplyTimeOffAsync(subscriber, chatId, secondDate, firstHours);
                return WorkflowResult.Finished;
            }
        }

        await Notifier.Respond(chatId, BuildUsageMessage());
        return WorkflowResult.Finished;
    }

    private async Task<WorkflowResult> ShowDaySelectionAsync(Subscriber subscriber, long chatId, DateTime today)
    {
        var days = GetUpcomingWorkdays(today, count: 8);
        var rows = new List<InlineKeyboardButton[]>();

        for (var i = 0; i < days.Count; i += 2)
        {
            var row = new List<InlineKeyboardButton>();
            for (var j = i; j < Math.Min(i + 2, days.Count); j++)
            {
                var day = days[j];
                var existing = GetExistingHours(subscriber, day);
                var label = FormatDayButtonLabel(day, today, existing);
                row.Add(InlineKeyboardButton.WithCallbackData(label, $"/addtimeoff {day:yyyy-MM-dd}"));
            }
            rows.Add(row.ToArray());
        }

        Data = null;
        CurrentStep = 1;

        var html =
            "🏖️ <b>Add Time Off</b>\n\n" +
            "Select a day from the upcoming workweek below, or reply with a custom date (e.g. <code>2026-12-30</code> or <code>30/12/2026</code>).\n" +
            "<i>Send /cancel to abort.</i>";

        await Notifier.SendHtmlMessage(chatId, html, new InlineKeyboardMarkup(rows));
        return WorkflowResult.Continue;
    }

    private async Task<WorkflowResult> ShowHoursSelectionAsync(Subscriber subscriber, long chatId, DateTime date)
    {
        var fullDay = subscriber.HoursPerDay > 0 ? subscriber.HoursPerDay : UnTaskAlert.ReportingService.HoursPerDay;
        var halfDay = Math.Max(1, fullDay / 2);
        var existing = GetExistingHours(subscriber, date);
        var dateKey = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var rows = new List<InlineKeyboardButton[]>
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData($"🏖️ Full day ({fullDay}h)", $"/addtimeoff {dateKey} {fullDay}"),
                InlineKeyboardButton.WithCallbackData($"🌤️ Half day ({halfDay}h)", $"/addtimeoff {dateKey} {halfDay}"),
            },
            new[]
            {
                InlineKeyboardButton.WithCallbackData("+1h", $"/addtimeoff {dateKey} 1"),
                InlineKeyboardButton.WithCallbackData("+2h", $"/addtimeoff {dateKey} 2"),
                InlineKeyboardButton.WithCallbackData("+3h", $"/addtimeoff {dateKey} 3"),
                InlineKeyboardButton.WithCallbackData("+6h", $"/addtimeoff {dateKey} 6"),
            },
        };

        if (existing > 0)
        {
            rows.Add(
            [
                InlineKeyboardButton.WithCallbackData($"🗑️ Remove all (-{existing}h)", $"/addtimeoff {dateKey} -{existing}"),
            ]);
        }

        Data = dateKey;
        CurrentStep = 2;

        var sb = new StringBuilder();
        sb.AppendLine($"🏖️ <b>Time Off — {date.ToString("ddd dd/MM/yyyy", CultureInfo.InvariantCulture)}</b>");
        if (existing > 0)
        {
            sb.AppendLine($"<i>Current time off on this day: <code>{existing}h</code></i>");
        }
        sb.AppendLine();
        sb.AppendLine($"How many hours? Pick an option below or reply with a number (e.g. <code>{fullDay}</code>, <code>{halfDay}</code>, or <code>-4</code> to remove).");
        sb.AppendLine($"<i>A full day (≥ {fullDay}h) automatically mutes alerts for that day.</i>");

        await Notifier.SendHtmlMessage(chatId, sb.ToString(), new InlineKeyboardMarkup(rows));
        return WorkflowResult.Continue;
    }

    private async Task ApplyTimeOffAsync(Subscriber subscriber, long chatId, DateTime date, int timeOffInHours)
    {
        subscriber.TimeOff ??= [];
        var fullDay = subscriber.HoursPerDay > 0 ? subscriber.HoursPerDay : UnTaskAlert.ReportingService.HoursPerDay;
        var dateLabel = date.ToString("ddd dd/MM/yyyy", CultureInfo.InvariantCulture);

        var targetDay = subscriber.TimeOff.FirstOrDefault(x => x.Date.Date.Equals(date.Date));
        if (targetDay == null)
        {
            if (timeOffInHours >= 0)
            {
                subscriber.TimeOff.Add(new TimeOff
                {
                    Date = date.Date,
                    HoursOff = timeOffInHours,
                });

                var muteNote = timeOffInHours >= fullDay
                    ? " Alerts will be muted for that day."
                    : string.Empty;
                await Notifier.Respond(chatId, $"{timeOffInHours}h added as time off on {dateLabel}.{muteNote}");
            }
            else
            {
                await Notifier.Respond(chatId, $"No time off found for {dateLabel}. Nothing to do.");
            }
        }
        else
        {
            if (timeOffInHours >= 0)
            {
                targetDay.HoursOff += timeOffInHours;
                var muteNote = targetDay.HoursOff >= fullDay
                    ? " Alerts will be muted for that day."
                    : string.Empty;
                await Notifier.Respond(chatId, $"{timeOffInHours}h added as time off on {dateLabel} (total: {targetDay.HoursOff}h).{muteNote}");
            }
            else
            {
                if (targetDay.HoursOff <= Math.Abs(timeOffInHours))
                {
                    subscriber.TimeOff.Remove(targetDay);
                    await Notifier.Respond(chatId, $"Time off removed from {dateLabel}.");
                }
                else
                {
                    targetDay.HoursOff += timeOffInHours;
                    await Notifier.Respond(chatId, $"Time off updated on {dateLabel} (remaining: {targetDay.HoursOff}h).");
                }
            }
        }
    }

    public static List<DateTime> GetUpcomingWorkdays(DateTime startDate, int count = 8)
    {
        var days = new List<DateTime>(count);
        var cursor = startDate.Date;
        while (days.Count < count)
        {
            if (cursor.IsWeekDay())
            {
                days.Add(cursor);
            }
            cursor = cursor.AddDays(1);
        }

        return days;
    }

    private static string FormatDayButtonLabel(DateTime day, DateTime today, int existingHours)
    {
        var inv = CultureInfo.InvariantCulture;
        string baseLabel;
        if (day.Date == today.Date)
        {
            baseLabel = $"Today ({day.ToString("ddd dd/MM", inv)})";
        }
        else if (day.Date == today.Date.AddDays(1))
        {
            baseLabel = $"Tomorrow ({day.ToString("ddd dd/MM", inv)})";
        }
        else
        {
            baseLabel = day.ToString("ddd dd/MM", inv);
        }

        return existingHours > 0 ? $"📅 {baseLabel} [{existingHours}h]" : $"📅 {baseLabel}";
    }

    private static int GetExistingHours(Subscriber subscriber, DateTime date)
    {
        if (subscriber.TimeOff == null)
        {
            return 0;
        }

        return subscriber.TimeOff
            .Where(x => x.Date.Date == date.Date)
            .Sum(x => x.HoursOff);
    }

    private static bool TryParseDate(string input, out DateTime date)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            date = default;
            return false;
        }

        return DateTime.TryParseExact(
            input.Trim(),
            ValidFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    private static string BuildUsageMessage()
    {
        var formats = string.Join(Environment.NewLine, ValidFormats.Select(x => $"- {x}"));
        return "Use /addtimeoff for the interactive picker, or '/addtimeoff <hours> [date]' / '/addtimeoff <date> <hours>'.\n"
             + "Examples: /addtimeoff, /addtimeoff 8, /addtimeoff 8 2026-03-20, /addtimeoff 2026-03-20 8\n"
             + "Accepted date formats:\n"
             + formats;
    }
}
