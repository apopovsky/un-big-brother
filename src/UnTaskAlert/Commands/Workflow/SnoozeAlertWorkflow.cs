using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class SnoozeAlertWorkflow : CommandWorkflow
{
    public static readonly TimeSpan DefaultSnoozeDuration = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MaxSnoozeDuration = TimeSpan.FromDays(365);

    private static readonly Regex PlainNumberRegex = new(
        @"^\d+(?:[.,]\d+)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DurationWithUnitsRegex = new(
        @"^\s*(?:(?<val>\d+(?:[.,]\d+)?)\s*(?<unit>[a-zA-ZáéíóúÁÉÍÓÚ]+)\s*)+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private TimeProvider _timeProvider = TimeProvider.System;

    protected override void InjectDependencies(IServiceProvider serviceProvider)
    {
        _timeProvider = serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
    }

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        var inputParts = input.Split((char[])null, 2, StringSplitOptions.RemoveEmptyEntries);
        TimeSpan duration;

        if (inputParts.Length > 1)
        {
            if (!TryParseDuration(inputParts[1], out duration))
            {
                await Notifier.Respond(chatId, "Please provide a valid duration to snooze alerts (e.g. 30, 8h 30m, 3d, 1w, or 0 to resume).");
                return WorkflowResult.Finished;
            }
        }
        else
        {
            duration = DefaultSnoozeDuration;
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var untilUtc = nowUtc.Add(duration);
        subscriber.SnoozeAlertsUntil = untilUtc;

        await Notifier.Respond(chatId, duration == TimeSpan.Zero
            ? "Alerts are no longer snoozed."
            : $"You won't receive any alerts until {untilUtc.ToString("dddd dd MMMM yyyy HH:mm", CultureInfo.InvariantCulture)} (GMT).");

        return WorkflowResult.Finished;
    }

    public static bool TryParseDuration(string rawArgs, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(rawArgs))
        {
            return false;
        }

        var trimmed = rawArgs.Trim();

        if (PlainNumberRegex.IsMatch(trimmed))
        {
            if (!TryParseNonNegativeDouble(trimmed, out var minutes))
            {
                return false;
            }

            var totalSeconds = minutes * 60d;
            if (double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds) || totalSeconds > MaxSnoozeDuration.TotalSeconds)
            {
                return false;
            }

            duration = TimeSpan.FromSeconds(Math.Round(totalSeconds));
            return true;
        }

        var match = DurationWithUnitsRegex.Match(trimmed);
        if (!match.Success)
        {
            return false;
        }

        var values = match.Groups["val"].Captures;
        var units = match.Groups["unit"].Captures;
        if (values.Count == 0 || values.Count != units.Count)
        {
            return false;
        }

        var accumulatedSeconds = 0d;
        for (var i = 0; i < values.Count; i++)
        {
            if (!TryParseNonNegativeDouble(values[i].Value, out var amount))
            {
                return false;
            }

            if (!TryGetUnitSeconds(units[i].Value, out var unitSeconds))
            {
                return false;
            }

            accumulatedSeconds += amount * unitSeconds;
            if (double.IsNaN(accumulatedSeconds) || double.IsInfinity(accumulatedSeconds) || accumulatedSeconds > MaxSnoozeDuration.TotalSeconds)
            {
                return false;
            }
        }

        duration = TimeSpan.FromSeconds(Math.Round(accumulatedSeconds));
        return true;
    }

    private static bool TryParseNonNegativeDouble(string value, out double parsed)
    {
        var normalized = value.Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out parsed)
            && !double.IsNaN(parsed)
            && !double.IsInfinity(parsed)
            && parsed >= 0;
    }

    private static bool TryGetUnitSeconds(string unit, out double seconds)
    {
        switch (unit.ToLowerInvariant())
        {
            case "s":
            case "sec":
            case "secs":
            case "second":
            case "seconds":
            case "seg":
            case "segs":
            case "segundo":
            case "segundos":
                seconds = 1d;
                return true;
            case "m":
            case "min":
            case "mins":
            case "minute":
            case "minutes":
            case "minuto":
            case "minutos":
                seconds = 60d;
                return true;
            case "h":
            case "hr":
            case "hrs":
            case "hour":
            case "hours":
            case "hora":
            case "horas":
                seconds = 3600d;
                return true;
            case "d":
            case "day":
            case "days":
            case "dia":
            case "dias":
            case "día":
            case "días":
                seconds = 86400d;
                return true;
            case "w":
            case "wk":
            case "wks":
            case "week":
            case "weeks":
            case "sem":
            case "semana":
            case "semanas":
                seconds = 86400d * 7d;
                return true;
            default:
                seconds = 0d;
                return false;
        }
    }

    protected override bool DoesAccept(string input) => MatchesCommand(input, "/snooze");
}
